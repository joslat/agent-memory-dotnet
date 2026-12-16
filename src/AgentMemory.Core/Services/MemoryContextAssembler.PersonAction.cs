using System.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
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
        // A trailing time phrase qualifies the request. The existing
        // "currently ... these days" form remains valid.
        bool theseDays = words is [.., "these", "days"];
        var trailing = words switch
        {
            [.., "these", "days"] or [.., "at", "present"] => 2,
            [.., "currently" or "now" or "nowadays"] => 1,
            _ => 0
        };
        if (trailing != 0) words = words[..^trailing];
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
        if (trailing != 0 && !theseDays && words[^2] == "currently") return null;
        var end = words[^2] == "currently" ? words.Length - 2 : words.Length - 1;
        if (end <= start) return null;
        return (string.Join(' ', words[start..end]), words[^1]);
    }

    // Ordinary search may already have returned both a role and an
    // unverified fact whose subject just looks like the holder. Temporarily
    // set the action aside. Only the usual graph read may justify keeping it.
    private static Fact[] RankedRoleActions(string question, IReadOnlyList<Fact> ranked)
    {
        if (ranked.Count < 2 || PersonAction(question) is not { } ask) return [];
        var holders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in ranked)
        {
            var name = MemoryTripleCanonicalizer.CanonicalValue(role.Subject).Replace('’', '\'');
            var predicate = MemoryTripleCanonicalizer.Canonical(role.Predicate);
            if (name.Length == 0 || predicate.Length == 0 ||
                (ask.Subject != name + "'s " + predicate && ask.Subject != "the " + predicate + " of " + name))
                continue;
            var holder = MemoryTripleCanonicalizer.CanonicalValue(role.Object);
            if (holder.Length > 0 && holder != name) holders.Add(holder);
        }
        if (holders.Count == 0) return [];
        return [.. ranked.Where(f => holders.Contains(MemoryTripleCanonicalizer.CanonicalValue(f.Subject)) &&
            !PersonActionEvidence.PossibleWithdrawal(f.Predicate) && PersonActionEvidence.MayAnswer(f.Predicate, ask.Verb))];
    }

    private static bool CurrentOwnedDetail(Fact f, string owner, DateTimeOffset now) =>
        f.OwnerId == owner && f.InvalidatedAtUtc is null && f.CreatedAtUtc <= now &&
        (f.ValidFrom ?? f.OccurredOn ?? f.CreatedAtUtc) <= now && (f.ValidUntil is null || f.ValidUntil > now);

    // Check withdrawals, qualifications and competing answers before taking
    // a single item. A cap of one must never decide between two live answers.
    private static Fact? SinglePersonAction(string subject, string verb, IReadOnlyList<Fact> candidates,
        string owner, DateTimeOffset now)
    {
        if (candidates.Any(f => !CurrentOwnedDetail(f, owner, now) || PersonActionEvidence.PossibleWithdrawal(f.Predicate) ||
            !string.Equals(f.Subject, subject, StringComparison.OrdinalIgnoreCase))) return null;
        if (FocusRelated(verb, subject, candidates, candidates, now) is not [var answer]) return null;
        if (candidates.Any(other => other.FactId != answer.FactId &&
            PersonActionEvidence.MayAnswer(other.Predicate, verb))) return null;
        return answer;
    }

    // A ranked copy saves space only after an independent read verifies it.
    internal static bool SameRankedEvidence(Fact hit, Fact verified, string owner, DateTimeOffset now) =>
        CurrentOwnedDetail(hit, owner, now) && CurrentOwnedDetail(verified, owner, now) &&
        RelatedPersonRoute.SameEvidence(hit, verified);

    // At most one side of the pair may need completing. A possible action
    // reserves a slot for its role, but the graph must still verify the action.
    internal static int? RequiredActionSlots(IReadOnlyList<Fact> ranked, Fact role, IReadOnlyList<string> endpointKeys,
        string verb, string owner, DateTimeOffset now, out Fact? rankedAction)
    {
        bool seen = false;
        rankedAction = null;
        foreach (var hit in ranked)
        {
            if (!CurrentOwnedDetail(hit, owner, now)) return null;
            if (hit.FactId == role.FactId)
            {
                if (seen || !SameRankedEvidence(hit, role, owner, now)) return null;
                seen = true;
            }
            else if (endpointKeys.Contains(MemoryTripleCanonicalizer.CanonicalValue(hit.Object))) return null;
            else if (endpointKeys.Contains(MemoryTripleCanonicalizer.CanonicalValue(hit.Subject)))
            {
                if (rankedAction is not null || !string.Equals(hit.Subject, role.Object, StringComparison.OrdinalIgnoreCase) ||
                    PersonActionEvidence.PossibleWithdrawal(hit.Predicate) ||
                    !PersonActionEvidence.MayAnswer(hit.Predicate, verb)) return null;
                rankedAction = hit;
            }
        }
        if (rankedAction is { } candidate)
            return seen || ranked.Count(f => f.FactId == candidate.FactId) != 1 ? null : 1;
        return seen ? 1 : 2;
    }

    // Ordinary search, namesake handling, reranking and budgeting go first.
    // Reuse the bounded person lookup without treating a search hit as proof.
    private async Task<IReadOnlyList<Fact>> ReadPersonActionAsync(string question, IReadOnlyList<Fact> original,
        LookAheadResult lookAhead, ProspectiveDueResult due, RecallOptions options, MemoryScope scope,
        int space, Stopwatch? budgetClock, bool requireRankedRole, CancellationToken cancellationToken = default)
    {
        if (space <= 0 || original.Count >= options.MaxFacts || !scope.HasOwnerFilter || scope.IncludeShared || options.NamesakeFilter ||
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
            details.Any(f => !CurrentOwnedDetail(f, owner, now) || PersonActionEvidence.PossibleWithdrawal(f.Predicate))) return [];
        bool IsSource(Fact f) => subjects.ContainsKey(MemoryTripleCanonicalizer.CanonicalValue(f.Subject));
        if (route is null)
        {
            if (requireRankedRole || original.Any(IsSource) ||
                !subjects.ContainsKey(MemoryTripleCanonicalizer.CanonicalValue(ask.Subject))) return [];
            var direct = SinglePersonAction(ask.Subject, ask.Verb, details.Where(IsSource).ToArray(), owner, now);
            return direct is not null && ContextBudgetEstimator.EstimateItemChars(direct) <= space &&
                original.All(f => f.FactId != direct.FactId) ? [direct] : [];
        }

        var role = details.Single(f => f.FactId == route.FactId);
        if (route.ActionScope?.SubjectKeys is not { Count: > 0 } keys ||
            RequiredActionSlots(original, role, keys, route.Action, owner, now, out var rankedAction) is not { } slots ||
            slots > options.MaxFacts - original.Count) return [];
        bool roleShown = slots == 1 && rankedAction is null;
        if (requireRankedRole && !roleShown) return [];
        int remaining = roleShown ? space : space - ContextBudgetEstimator.EstimateItemChars(role);
        if (remaining < 0) return [];
        // The ranked action is already charged. Limit the verification read
        // to that item's cost. Only the missing role can be added in this case.
        if (rankedAction is not null) remaining = ContextBudgetEstimator.EstimateItemChars(rankedAction);
        var answer = await ReadRelatedAsync(route, details, lookAhead, due, scope,
            canonical, 1, remaining, true,
            Remaining(options.LatencyBudget, budgetClock), cancellationToken).ConfigureAwait(false);
        if (answer is not [var detail]) return [];
        var finalNow = _clock.GetUtcNow();
        if (!CurrentOwnedDetail(role, owner, finalNow) || !CurrentOwnedDetail(detail, owner, finalNow)) return [];
        if (rankedAction is not null)
            return SameRankedEvidence(rankedAction, detail, owner, finalNow) ? [role] : [];
        if (original.Any(f => f.FactId == detail.FactId)) return [];
        return roleShown ? [detail] : [role, detail];
    }
}
