using System.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Services.Budgeting;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    // Match a whole question. The name page and the stored role still have
    // to account for the entire subject between the question and its verb.
    private static (string Subject, string Verb)? PersonAction(string question)
    {
        if (string.IsNullOrWhiteSpace(question) || question.Length > 512) return null;
        var words = question.Trim().TrimEnd('?').Replace('’', '\'').ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words is [.., "these", "days"]) words = words[..^2];
        var start = words switch
        {
            ["what", "does", ..] => 2,
            ["do", "you", "know", "what", ..] => 4,
            ["can" or "could", "you", "tell", "me", "what", ..] => 5,
            _ => 0
        };
        if (start == 0 || words.Length < start + 2 || !words[^1].All(char.IsLetter)) return null;
        // Embedded questions do not have a present-tense auxiliary. Require a
        // third-person ending instead of accepting a past or progressive verb.
        if (start != 2 && !words[^1].EndsWith('s')) return null;
        var end = words[^2] == "currently" ? words.Length - 2 : words.Length - 1;
        if (end <= start) return null;
        return (string.Join(' ', words[start..end]), words[^1]);
    }

    private static bool CurrentOwnedDetail(Fact f, string owner, DateTimeOffset now) =>
        f.OwnerId == owner && f.InvalidatedAtUtc is null && f.CreatedAtUtc <= now &&
        (f.ValidFrom ?? f.OccurredOn ?? f.CreatedAtUtc) <= now && (f.ValidUntil is null || f.ValidUntil > now);

    // Either end may contain a separately filed retraction. No stemming
    // assumption about the old action can make that safe to ignore.
    private static bool PossibleWithdrawal(Fact fact) =>
        MemoryTripleCanonicalizer.Canonical(fact.Predicate).Split(' ').Any(word =>
            word is "not" or "no" or "never" or "stopped" or "stops" or "quit" or "ceased" or "former" or
                "formerly" or "previously" or "ended" or "replaced" or "was" or "were" or "t");

    // Check withdrawals, qualifications and competing answers before taking
    // a single item. A cap of one must never decide between two live answers.
    private static Fact? SinglePersonAction(string subject, string verb, IReadOnlyList<Fact> candidates,
        string owner, DateTimeOffset now)
    {
        if (candidates.Any(f => !CurrentOwnedDetail(f, owner, now) || PossibleWithdrawal(f) ||
            !string.Equals(f.Subject, subject, StringComparison.OrdinalIgnoreCase))) return null;
        if (FocusRelated(verb, subject, candidates, candidates, now) is not [var answer]) return null;
        var third = ThirdPerson(verb);
        foreach (var other in candidates)
        {
            if (other.FactId == answer.FactId) continue;
            if (MemoryTripleCanonicalizer.Canonical(other.Predicate).Split(' ')
                .Any(w => w == verb || w == third)) return null;
        }
        return answer;
    }

    // A ranked copy can save space only after the independent person read
    // finds the same current relationship. A matching name or ID alone
    // cannot justify following a changed assertion.
    internal static bool SameRankedRole(Fact hit, Fact role, string owner, DateTimeOffset now) =>
        CurrentOwnedDetail(hit, owner, now) && CurrentOwnedDetail(role, owner, now) &&
        hit.FactId == role.FactId && hit.Subject == role.Subject &&
        hit.Predicate == role.Predicate && hit.Object == role.Object &&
        hit.CreatedAtUtc == role.CreatedAtUtc && hit.ValidFrom == role.ValidFrom &&
        hit.ValidUntil == role.ValidUntil && hit.OccurredOn == role.OccurredOn &&
        hit.ValidFromPrecision == role.ValidFromPrecision && hit.ValidUntilPrecision == role.ValidUntilPrecision &&
        hit.OccurredOnPrecision == role.OccurredOnPrecision && hit.Confidence == role.Confidence &&
        hit.SourceMessageIds.Count > 0 && hit.SourceMessageIds.SequenceEqual(role.SourceMessageIds, StringComparer.Ordinal);

    // Ordinary search, namesake handling, reranking and budgeting go first.
    // Reuse the bounded person lookup without treating a search hit as proof.
    private async Task<IReadOnlyList<Fact>> ReadPersonActionAsync(string question, IReadOnlyList<Fact> original,
        LookAheadResult lookAhead, ProspectiveDueResult due, RecallOptions options, MemoryScope scope,
        int space, Stopwatch? budgetClock, CancellationToken cancellationToken = default)
    {
        if (space <= 0 || !scope.HasOwnerFilter || scope.IncludeShared || options.NamesakeFilter ||
            options.NamesakeLineJudge || lookAhead.Ids.Count != 0 || !due.IsEmpty ||
            PersonAction(question) is not { } ask) return [];
        var canonical = $"what does {ask.Subject} {ask.Verb}";
        var (details, subjects, _, route) = await ExpandPersonDetailsAsync([], lookAhead, due, canonical,
            options with { ResolveContestedNames = false }, false, scope, cancellationToken,
            Remaining(options.LatencyBudget, budgetClock)).ConfigureAwait(false);
        var now = _clock.GetUtcNow();
        var owner = scope.OwnerId!;
        if (details.Count == 0 || details.Count >= options.MaxPersonDetailFacts ||
            subjects.Values.Distinct(StringComparer.Ordinal).Count() != 1 ||
            details.Any(f => !CurrentOwnedDetail(f, owner, now) || PossibleWithdrawal(f))) return [];
        bool IsSource(Fact f) => subjects.ContainsKey(MemoryTripleCanonicalizer.CanonicalValue(f.Subject));
        if (route is null)
        {
            if (original.Any(IsSource) || !subjects.ContainsKey(MemoryTripleCanonicalizer.CanonicalValue(ask.Subject))) return [];
            var direct = SinglePersonAction(ask.Subject, ask.Verb, details.Where(IsSource).ToArray(), owner, now);
            return direct is not null && ContextBudgetEstimator.EstimateItemChars(direct) <= space &&
                original.All(f => f.FactId != direct.FactId) ? [direct] : [];
        }

        var role = details.Single(f => f.FactId == route.FactId);
        bool alreadyShown = original is [var hit] && options.MaxFacts >= 2 && SameRankedRole(hit, role, owner, now);
        if (!alreadyShown && original.Any(f => IsSource(f) || f.FactId == role.FactId ||
            string.Equals(f.Subject, role.Object, StringComparison.OrdinalIgnoreCase))) return [];
        int remaining = alreadyShown ? space : space - ContextBudgetEstimator.EstimateItemChars(role);
        var answer = await ReadRelatedAsync(route with { SingleAction = true }, details, lookAhead, due, scope,
            canonical, 1, remaining, true,
            Remaining(options.LatencyBudget, budgetClock), cancellationToken).ConfigureAwait(false);
        if (answer is not [var detail] || original.Any(f => f.FactId == detail.FactId)) return [];
        return alreadyShown ? [detail] : [role, detail];
    }
}
