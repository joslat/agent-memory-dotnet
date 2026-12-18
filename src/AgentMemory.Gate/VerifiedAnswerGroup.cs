using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;

namespace AgentMemory.Gate;

// Keep the individual entries for positions, ranking, filtering and trace counts.
// Only the relevance question is shared. Never infer a dependency from words or IDs.
internal sealed class VerifiedAnswerGroup
{
    private readonly IReadOnlyList<Fact> _members;
    private readonly MemoryGateCandidate _question;
    internal int Count => _members.Count;
    internal bool HasIndependentActivities => _members is LivePersonAnswer { Independent.Count: > 0 };

    private VerifiedAnswerGroup(IReadOnlyList<Fact> members, MemoryGateCandidate question)
    {
        _members = members;
        _question = question;
    }

    internal static VerifiedAnswerGroup? Create(MemoryContext context, IReadOnlyList<GateCandidates.Entry> entries)
    {
        if (context.VerifiedPersonAnswer is not { Count: >= 2 and <= 9 } members ||
            context.Projection is not null || !Present(context, members)) return null;
        var first = entries.First(c => c.Candidate.MemoryType == "semantic" && members.Any(m => m.FactId == c.ItemId));
        var text = JsonSerializer.Serialize(new
        {
            relationship = GatePrompt.Describe(members[0]),
            activities = members.Skip(1).Select(a => GatePrompt.Describe(a))
        });
        return new(members, first.Candidate with { Text = text });
    }

    private static bool Present(MemoryContext context, IReadOnlyList<Fact> members) =>
        members.Select(m => m.FactId).Distinct(StringComparer.Ordinal).Count() == members.Count &&
        members.All(m => context.RelevantFacts.Items.Where(f => f.FactId == m.FactId).ToArray() is [var hit] &&
            ReferenceEquals(m, hit));

    internal GateCandidates.Entry[] ShareDecision(IReadOnlyList<GateCandidates.Entry> entries) =>
        [.. entries.Select(c => c.Candidate.MemoryType == "semantic" && _members.Any(m => m.FactId == c.ItemId)
            ? c with { Candidate = _question } : c)];

    internal MemoryContext WithoutAnswer(MemoryContext context) => context with
    {
        RelevantFacts = context.RelevantFacts with
        {
            Items = [.. context.RelevantFacts.Items.Where(f => !_members.Any(m => m.FactId == f.FactId))],
            RankedItems = [.. context.RelevantFacts.RankedItems.Where(r => !_members.Any(m => m.FactId == r.ItemId))]
        }
    };

    // A type-wide fallback uses a fresh recall. It must still prove the
    // entire answer, with the same role, activities and current evidence.
    internal bool MatchesFloor(MemoryContext floor) =>
        floor.Projection is null && floor.VerifiedPersonAnswer is { } current &&
        current.Count == _members.Count && Present(floor, current) &&
        RelatedPersonRoute.SameAnswerEvidence(_members[0], current[0]) &&
        _members.Skip(1).All(f => current.Skip(1).Any(now => RelatedPersonRoute.SameAnswerEvidence(f, now)));

    internal string QuestionKey => _question.Key;

    // The floor supplies IDs, but the gate renders the original page.
    // Never let a newly filed citation authorize an older copy.
    internal void CheckIndependentFloor(MemoryContext floor, HashSet<string> kept)
    {
        if (_members is not LivePersonAnswer live) return;
        foreach (var prior in live.Independent)
            if (kept.Contains(prior.FactId) &&
                (floor.RelevantFacts.Items.Where(f => f.FactId == prior.FactId).ToArray() is not [var current] ||
                    !RelatedPersonRoute.SameAnswerEvidence(prior, current)))
                kept.Remove(prior.FactId);
    }

    // A vote can arrive after a withdrawal. Check separately selected
    // activities even when the judge declined the pair itself.
    internal async Task RecheckAsync(HashSet<string> kept, bool votedOnAnswer, CancellationToken deadline,
        CancellationToken cancellationToken = default)
    {
        if (_members is not LivePersonAnswer live) return;
        bool answer = votedOnAnswer && _members.All(f => kept.Contains(f.FactId));
        if (!answer && !live.Independent.Any(f => kept.Contains(f.FactId))) return;
        Fact[]? refused = null;
        try
        {
            if (!deadline.IsCancellationRequested)
                refused = await live.RefusedAsync(answer, deadline).WaitAsync(deadline).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Failed verification vetoes this group. Treating it as a
            // failed judge would discard other votes and rerun recall.
            cancellationToken.ThrowIfCancellationRequested();
        }
        cancellationToken.ThrowIfCancellationRequested();
        // A fresh floor may already have verified the answer. A failed
        // check of independent activities cannot overrule that decision.
        var checkedFacts = answer ? _members.Concat(live.Independent) : live.Independent;
        foreach (var fact in checkedFacts)
            if (refused is null || deadline.IsCancellationRequested || refused.Any(f => f.FactId == fact.FactId))
                kept.Remove(fact.FactId);
    }

    // Apply the semantic refusal only to literal copies of cited activities.
    // Inspect both original sections, even if an episodic score
    // discarded a conflicting copy. The judge and store see the full turns.
    internal MemoryContext ExcerptActivity(MemoryContext wide, MemoryContext selected, RecallRequest request,
        string owner, out int copies)
    {
        copies = 0;
        var role = _members[0];
        if (role.OwnerId != owner || request.UserId != owner || string.IsNullOrEmpty(request.SessionId) ||
            request.SessionId != wide.SessionId || Cited(_members[1]) is not { } source) return selected;

        if (_members is [_, var first, var second])
        {
            // Only a focused, proven additive answer can repeat a verb.
            // Ranking can present the two returns in either order. Establish
            // the complete pair before changing any copy of either message.
            if (first.Predicate != second.Predicate || first.Object == second.Object ||
                Cited(second) is not { } other || source.MessageId == other.MessageId ||
                source.ConversationId != other.ConversationId || source.TimestampUtc == other.TimestampUtc ||
                role.SourceMessageIds is not [var root] || root == source.MessageId || root == other.MessageId)
                return selected;
            bool earlier = source.TimestampUtc < other.TimestampUtc;
            if (AddedExcerpt(source.Content, role, first, !earlier) is not { } left ||
                AddedExcerpt(other.Content, role, second, earlier) is not { } right) return selected;
            var result = Shorten(selected, source.MessageId, left, out int a);
            result = Shorten(result, other.MessageId, right, out int b);
            copies = a + b;
            return result;
        }
        if (_members is LivePersonAnswer { Count: 2, Excerpt: { } excerpt } &&
            ReferenceEquals(source, excerpt.Source) && excerpt.SubjectEnd > 0 && excerpt.SubjectEnd < source.Content.Length)
            return Shorten(selected, source.MessageId, source.Content[..excerpt.SubjectEnd] + " […]", out copies);
        return _members is [_, var action] && Excerpt(source.Content, role, action) is { } text
            ? Shorten(selected, source.MessageId, text, out copies) : selected;

        Message? Cited(Fact claim)
        {
            if (role.Object != claim.Subject || claim.OwnerId != owner ||
                claim.SourceMessageIds is not [var id] || string.IsNullOrWhiteSpace(id)) return null;
            var recent = wide.RecentMessages.Items.Where(m => m.MessageId == id).Take(2).ToArray();
            var relevant = wide.RelevantMessages.Items.Where(m => m.MessageId == id).Take(2).ToArray();
            if (recent.Length > 1 || relevant.Length > 1 ||
                (recent.FirstOrDefault() ?? relevant.FirstOrDefault()) is not { } message ||
                message.Content.Length is 0 or > 4096 || string.IsNullOrWhiteSpace(message.ConversationId) ||
                !RelatedPersonRoute.QuotesWholeMessage(claim, message.Content.Length) ||
                request.Query.Contains(message.Content, StringComparison.Ordinal) ||
                request.Question?.Contains(message.Content, StringComparison.Ordinal) == true ||
                !recent.Concat(relevant).All(m => m.Role == "user" && m.InvalidatedAtUtc is null &&
                    m.ToolCallIds.Count == 0 && m.Content == message.Content && m.SessionId == request.SessionId &&
                    m.ConversationId == message.ConversationId && m.TimestampUtc == message.TimestampUtc)) return null;
            return message;
        }
    }

    private static MemoryContext Shorten(MemoryContext selected, string id, string text, out int copies)
    {
        int changed = 0;
        MemoryContextSection<Message> Apply(MemoryContextSection<Message> section)
        {
            if (!section.Items.Any(m => m.MessageId == id)) return section;
            changed++;
            return section with
            {
                Items = [.. section.Items.Select(m => m.MessageId == id ? m with { Content = text, Embedding = null } : m)]
            };
        }
        var result = selected with { RecentMessages = Apply(selected.RecentMessages), RelevantMessages = Apply(selected.RelevantMessages) };
        copies = changed;
        return result;
    }

    private static bool Plain(string s) => s.Length is > 0 and <= 256 && s.Trim() == s &&
        s.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-');

    // In a relative clause the activity comes before the relationship.
    // Require the entire tail to identify the same role and owner.
    private static string? RelativeExcerpt(string text, Fact role, Fact action)
    {
        var start = $"{action.Subject}, who {action.Predicate} {action.Object},";
        if (!text.StartsWith(start, StringComparison.Ordinal)) return null;
        var tail = text[start.Length..];
        return tail == $" is the {role.Predicate} of {role.Subject}." ||
            tail == $" is {role.Subject}'s {role.Predicate}." || tail == $" is {role.Subject}’s {role.Predicate}."
            ? text[..action.Subject.Length] + " […]" + tail : null;
    }

    private static string? AddedExcerpt(string text, Fact role, Fact action, bool addition)
    {
        if (!Plain(role.Subject) || !Plain(role.Predicate) || !Plain(action.Subject) ||
            !Plain(action.Predicate) || !Plain(action.Object)) return null;
        if (!addition && text.StartsWith(action.Subject + ", who ", StringComparison.Ordinal))
            return RelativeExcerpt(text, role, action);
        var ending = (addition ? " also" : "") + $" {action.Predicate} {action.Object}.";
        if (!text.EndsWith(ending, StringComparison.Ordinal)) return null;
        var subject = text[..^ending.Length];
        var relation = $"{role.Subject}'s {role.Predicate}";
        return subject == action.Subject || subject == $"{action.Subject}, {relation}," || subject == $"{relation} {action.Subject}" ||
            subject == $"{action.Subject}, the {role.Predicate} of {role.Subject}," ? subject + " […]" : null;
    }

    private static string? Excerpt(string text, Fact role, Fact action)
    {
        // A whole-message range can still cover unrelated statements. Accept
        // only an exact single sentence. Copy the original prefix verbatim.
        if (!Plain(role.Subject) || !Plain(role.Predicate) || !Plain(action.Subject) ||
            !Plain(action.Predicate) || !Plain(action.Object)) return null;
        if (text.StartsWith(action.Subject + ", who ", StringComparison.Ordinal))
            return RelativeExcerpt(text, role, action);
        const string correction = "Correction: ";
        string statement = text.StartsWith(correction, StringComparison.Ordinal) ? text[correction.Length..] : text;
        string ending = $" {action.Predicate} {action.Object}.";
        if (!statement.EndsWith(ending, StringComparison.Ordinal)) return null;
        string subject = statement[..^ending.Length];
        string relation = $"{role.Subject}'s {role.Predicate}";
        return subject == action.Subject || subject == $"{action.Subject}, {relation}," ||
            subject == $"{relation} {action.Subject}" ? text[..^ending.Length] + " […]" : null;
    }

    internal bool Includes(GateCandidates.Entry candidate) => ReferenceEquals(candidate.Candidate, _question);
}
