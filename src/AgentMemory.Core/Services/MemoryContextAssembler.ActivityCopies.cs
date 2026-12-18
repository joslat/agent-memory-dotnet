using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Security;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    internal static async Task<(IReadOnlyList<Message> Recent, IReadOnlyList<Message> Relevant, bool Omitted, bool Visible)> OmitActivityCopiesAsync(
        RecallRequest request, string owner, IReadOnlyList<Fact> ranked, IReadOnlyList<Fact> removed,
        IReadOnlyList<Message> recent, IReadOnlyList<Message> relevant, IRelatedPersonRepository repository,
        IOwnedMessageReader reader, TimeProvider clock, TimeSpan? remaining, bool reportVisible, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var original = (recent, relevant, false, false);
        if (remaining <= TimeSpan.Zero || request.UserId != owner || string.IsNullOrWhiteSpace(request.SessionId) ||
            recent.Count > 32 || relevant.Count > 32 || recent.Count + relevant.Count < 2 || ranked.Count is < 3 or > 64 ||
            removed is not [var first, var second] || first.Subject != second.Subject ||
            first.Predicate != second.Predicate || first.Object == second.Object ||
            first.FactId == second.FactId || !PersonQualifier.FullName(first.Subject) ||
            first.SourceMessageIds is not [var left] || second.SourceMessageIds is not [var right] ||
            string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right) || left == right) return original;

        var question = request.Question ?? request.Query;
        var ask = LiteralObject.Read(question) is { Related: true } literal
            ? (literal.Subject, literal.Verb) : PersonAction(question, true, true, true);
        if (ask is not { } target || target.Verb is "do" or "does" ||
            !PersonActionEvidence.MayAnswer(first.Predicate, target.Verb)) return original;
        bool AskedRole(Fact candidate)
        {
            if (!PersonQualifier.FullName(candidate.Subject) || !IdentityRelationCue.IsFamilyRole(candidate.Predicate))
                return false;
            var subject = candidate.Subject.Replace('’', '\'').ToLowerInvariant();
            return target.Subject == subject + "'s " + candidate.Predicate ||
                target.Subject == "the " + candidate.Predicate + " of " + subject;
        }
        var now = clock.GetUtcNow();
        if (ranked.Where(AskedRole).ToArray() is not [var role] || role.Object != first.Subject ||
            !CurrentOwnedDetail(role, owner, now) ||
            ranked.Count(f => f.Subject == first.Subject && PersonActionEvidence.MayAnswer(f.Predicate, target.Verb)) != 2 ||
            !Eligible(first, left) || !Eligible(second, right)) return original;

        bool Eligible(Fact fact, string id) =>
            PersonQualifier.Action(fact.Predicate, fact.Object) &&
            !PersonQualifier.UncertainAction(fact.Predicate, fact.Object) && !PersonQualifier.IncludesModifier(fact.Object) &&
            CurrentOwnedDetail(fact, owner, now) && ranked.Count(f => ReferenceEquals(f, fact)) == 1 &&
            !ranked.Any(f => !ReferenceEquals(f, fact) && (f.FactId == fact.FactId || f.SourceMessageIds.Contains(id)));

        if (ActivityCopy(role, first, left, recent, relevant, request, now, reportVisible) is not { } a ||
            ActivityCopy(role, second, right, recent, relevant, request, now, reportVisible) is not { } b ||
            a.Source.ConversationId != b.Source.ConversationId || a.Source.TimestampUtc == b.Source.TimestampUtc)
            return original;
        // A tie on the ranked page is not evidence that either assertion is
        // unsupported. Verify all three independently, including the two
        // candidates which normal final selection deliberately does not read.
        using var expiry = remaining is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (expiry is not null) expiry.CancelAfter(remaining!.Value);
        var token = expiry?.Token ?? cancellationToken;
        try
        {
            var check = Observed(repository.ReadLivePersonHitsAsync([role.FactId], [first.FactId, second.FactId],
                owner, now, ReviewedActionCheck.Excerpt, cancellationToken: token));
            var live = await check.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (live is not [var verified] || !SameRankedEvidence(role, verified, owner, clock.GetUtcNow()) ||
                !RelatedPersonRoute.SameAnswerEvidence(role, verified)) return original;
            // Legacy session reads do not attest ownership. Check both raw
            // citations against the owner's current conversation even when
            // the two recalled sections contain identical copies.
            var read = Observed(reader.GetOwnedRecentAsync(owner, request.SessionId, 32, null, token));
            var owned = await read.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (owned.Count > 32 || !Matches(a.Source) || !Matches(b.Source)) return original;

            bool Matches(Message source) =>
                owned.Where(m => m.MessageId == source.MessageId).ToArray() is [var current] &&
                SameActivityTurn(current, source);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return original;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return original;
        }

        // Neither copy may be shortened unless both endings can be separated
        // from the surrounding testimony. Visibility alone says nothing about
        // the truth of the statements or which person they refer to.
        if (a.Content is null || b.Content is null) return (recent, relevant, false, true);
        Message Copy(Message source) => source.MessageId == left ? source with { Content = a.Content, Embedding = null } :
            source.MessageId == right ? source with { Content = b.Content, Embedding = null } : source;
        return (recent.Select(Copy).ToArray(), relevant.Select(Copy).ToArray(), true, false);
    }

    private static bool SameActivityTurn(Message copy, Message source) =>
        copy.MessageId == source.MessageId && copy.SessionId == source.SessionId &&
        copy.ConversationId == source.ConversationId && copy.TimestampUtc == source.TimestampUtc &&
        copy.Content == source.Content && copy.Role == "user" && copy.ToolCallIds.Count == 0 && copy.InvalidatedAtUtc is null;

    private static (Message Source, string? Content)? ActivityCopy(Fact role, Fact fact, string id, IReadOnlyList<Message> recent,
        IReadOnlyList<Message> relevant, RecallRequest request, DateTimeOffset now, bool reportVisible)
    {
        // The two sections have independent limits. Require this citation on
        // the combined page and reject duplicates within either section.
        var history = recent.Where(m => m.MessageId == id).ToArray();
        var hits = relevant.Where(m => m.MessageId == id).ToArray();
        if (history.Length > 1 || hits.Length > 1 || history.Length + hits.Length == 0) return null;
        var message = history.Length == 1 ? history[0] : hits[0];
        if (history.Length == 1 && hits.Length == 1 && !SameActivityTurn(hits[0], message)) return null;
        if (message.SessionId != request.SessionId || string.IsNullOrWhiteSpace(message.ConversationId) ||
            message.TimestampUtc > now || message.Role != "user" || message.ToolCallIds.Count != 0 ||
            message.InvalidatedAtUtc is not null ||
            message.Content.Length is 0 or > 2048 || !RelatedPersonRoute.QuotesWholeMessage(fact, message.Content.Length) ||
            request.Query.Contains(message.Content, StringComparison.Ordinal) ||
            request.Question?.Contains(message.Content, StringComparison.Ordinal) == true ||
            InstructionLikeContentDetector.IsMatch(message.Content)) return null;

        var ending = $" {fact.Predicate} {fact.Object}.";
        if (!message.Content.EndsWith(ending, StringComparison.Ordinal)) return null;
        var prefix = message.Content[..^ending.Length];
        // Keep the entire turn intact unless its final clause has one
        // complete literal subject. A name inside reported or denied
        // speech is not enough. This never supplies identity evidence.
        var body = prefix.Replace('’', '\'');
        int boundary = body.LastIndexOf(". ", StringComparison.Ordinal);
        string clause = boundary < 0 ? body : body[(boundary + 2)..];
        if (prefix.Contains(ending, StringComparison.Ordinal)) return null;
        var actor = fact.Subject.Replace('’', '\'');
        if (ActivitySubject(clause, role, actor)) return (message, prefix + " […]");
        if (!reportVisible) return null;

        // A whole name and the literal ending in one clause suffice to
        // report the text. The stronger subject check above owns clipping.
        int start = clause.IndexOf(actor, StringComparison.Ordinal);
        if (start < 0 || start != clause.LastIndexOf(actor, StringComparison.Ordinal) ||
            (start > 0 && clause[start - 1] is not (' ' or '(' or ',')) ||
            (start + actor.Length < clause.Length && clause[start + actor.Length] is not (' ' or ')' or ',')))
            return null;
        return (message, null);
    }

    private static bool ActivitySubject(string clause, Fact role, string actor)
    {
        if (clause.Length is 0 or > 512 || clause.IndexOf(actor, StringComparison.Ordinal) < 0 ||
            clause.IndexOf(actor, StringComparison.Ordinal) != clause.LastIndexOf(actor, StringComparison.Ordinal))
            return false;
        int split = clause.IndexOfAny([',', ':']);
        if (split > 0 && split + 1 < clause.Length && clause[split + 1] == ' ' &&
            clause[..split].ToLowerInvariant() is "a correction" or "a small correction" or "correction" or
                "one correction" or "small correction" or "to correct that" or "to clarify" or "to be clear")
            clause = clause[(split + 2)..];

        split = clause.IndexOfAny([',', ':']);
        if (split > 0 && split + 1 < clause.Length && clause[split + 1] == ' ')
        {
            string topic = clause[..split];
            int words = topic.ToLowerInvariant().Split(' ') switch
            {
                ["about" or "regarding" or "on", ..] => 1,
                ["back", "to", ..] or ["returning", "to", ..] or ["as", "for", ..] or ["speaking", "of", ..] => 2,
                ["going", "back", "to", ..] => 3,
                _ => 0
            };
            if (words > 0 && Description(string.Join(' ', topic.Split(' ').Skip(words))))
                clause = clause[(split + 2)..];
        }

        if (clause == actor || clause == "Another " + actor || clause == "A different " + actor) return true;
        if (clause.EndsWith(" " + actor, StringComparison.Ordinal)) return Description(clause[..^(actor.Length + 1)]);
        if (clause.EndsWith(", " + actor + ",", StringComparison.Ordinal)) return Description(clause[..^(actor.Length + 3)]);
        if (clause.EndsWith(" (" + actor + ")", StringComparison.Ordinal)) return Description(clause[..^(actor.Length + 3)]);
        if (clause.Length > actor.Length + 3 &&
            (clause.StartsWith(actor + ", ", StringComparison.Ordinal) && clause.EndsWith(',') ||
             clause.StartsWith(actor + " (", StringComparison.Ordinal) && clause.EndsWith(')')))
            return Description(clause[(actor.Length + 2)..^1]);
        return false;

        bool Description(string text)
        {
            string source = role.Subject.Replace('’', '\'');
            if (text == $"{source}'s {role.Predicate}" || text == $"the {role.Predicate} of {source}" ||
                text == $"The {role.Predicate} of {source}") return true;
            if (text.Split(' ') is not ["The" or "the" or "That" or "that" or "This" or "this", .. var description])
                return false;
            if (description is ["same", ..]) description = description[1..];
            if (description is not [var relation, .. var rest] || relation != role.Predicate) return false;
            if (rest.Length == 0) return true;
            if (rest is ["who" or "whom" or "that", ..]) rest = rest[1..];
            if (rest is [.., "earlier" or "before" or "above"]) rest = rest[..^1];
            if (rest is not ["I" or "we", .. var reference]) return false;
            if (reference is ["just", ..]) reference = reference[1..];
            return rest[0] == "we" ? reference is ["discussed"] or ["talked", "about"] :
                reference is ["mentioned"] or ["described"] or ["told", "you", "about"] or ["referred", "to"] or
                    ["was", "telling", "you", "about"];
        }
    }
}
