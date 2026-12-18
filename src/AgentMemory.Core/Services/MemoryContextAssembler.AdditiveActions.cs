using System.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services.Budgeting;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    // Null leaves singleton verification in charge. A verified group that
    // cannot fit must instead withhold its ranked copies, even on a full page.
    private async Task<(IReadOnlyList<Fact> Added, Fact[] Removed)?> ReadAdditiveActionsAsync(
        (string Subject, string Verb) ask, RelatedRequest? route, string question, IReadOnlyList<Fact> details,
        IReadOnlyDictionary<string, string> subjects, IReadOnlyList<PersonMentions.Person> names,
        IReadOnlyList<Fact> ranked, LookAheadResult lookAhead, ProspectiveDueResult due, MemoryScope scope,
        int space, RecallOptions options, RankedRoleCheck proof, Action<Fact, IReadOnlyList<Fact>>? capture,
        Stopwatch? budgetClock, CancellationToken cancellationToken)
    {
        bool broad = ask.Verb is "do" or "does";
        if (route is null)
        {
            if (broad || !subjects.TryGetValue(MemoryTripleCanonicalizer.CanonicalValue(ask.Subject), out var actor) ||
                details.Where(f => string.Equals(f.Object, ask.Subject, StringComparison.OrdinalIgnoreCase) &&
                    IdentityRelationCue.CanDescribeKnownPerson(f.Predicate)).Take(2).ToArray() is not [var link] ||
                details.Count(f => f.Subject == link.Object && PersonActionEvidence.MayAnswer(f.Predicate, ask.Verb)) != 2)
                return null;
            route = DirectProof(link, ask.Verb, actor, names,
                proof.ReviewCheck == ReviewedActionCheck.Single && _identity?.CheckFamilyDeclarations == true, false);
            question = ask.Subject;
        }
        var start = _clock.GetUtcNow();
        if (route?.ActionScope is not { } evidence || route.TargetId is null ||
            details.SingleOrDefault(f => f.FactId == route.FactId) is not { } role ||
            details.Any(f => !CurrentOwnedDetail(f, scope.OwnerId!, start) ||
                PersonActionEvidence.PossibleWithdrawal(f.Predicate))) return null;

        // A ranked action can arrive without its relationship. In that case
        // the usual ranked-role check has no link to start from. A unique
        // live answer can follow the existing path. Otherwise a matching hit
        // must pass the entire group check or be withheld.
        // A broad question has no verb to match. Two ranked claims with
        // the same predicate still need the group proof, even if neither
        // would have been added by expansion.
        Fact[] isolated = broad
            ? proof.HolderHits.GroupBy(f => f.Predicate, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Skip(1).Any()).SelectMany(g => g).ToArray()
            : !route.ForNamedActor && !ranked.Any(f => f.FactId == role.FactId)
            ? proof.HolderHits.Where(f => PersonActionEvidence.MayAnswer(f.Predicate, ask.Verb)).ToArray() : [];
        if (isolated is [var hit])
        {
            var one = await ReadRelatedAsync(route, [role], lookAhead, due, scope, question, 1, int.MaxValue, true,
                Remaining(options.LatencyBudget, budgetClock), cancellationToken).ConfigureAwait(false);
            if (one is [var only] && SameRankedEvidence(hit, only, scope.OwnerId!, _clock.GetUtcNow()) &&
                RelatedPersonRoute.SameAnswerEvidence(hit, only))
            {
                // An isolated proof cannot displace anything. Remember it only
                // in case the ordinary source check independently frees a slot.
                // Projected pages cannot carry the live group into the gate.
                if (options.CompleteRankedPersonPair && space > 0 && ranked.Count == options.MaxFacts &&
                    ranked.Count is >= 2 and <= IRelatedPersonRepository.MaxRankedPersonHits &&
                    proof.HolderHits.Count == ranked.Count && route.PossibleTargets is null &&
                    !_projector.Features.Any(feature => feature.IsEnabled(ResolveProjectionOptions(options.Projection))) &&
                    ranked.All(f => f.Subject == role.Object && PersonQualifier.Action(f.Predicate, f.Object) &&
                        !PersonActionEvidence.PossibleWithdrawal(f.Predicate) && CurrentOwnedDetail(f, scope.OwnerId!, start) &&
                        !evidence.SubjectKeys.Contains(MemoryTripleCanonicalizer.CanonicalValue(f.Object))) &&
                    ranked.Select(f => f.FactId).Distinct(StringComparer.Ordinal).Count() == ranked.Count)
                    proof.MissingRole = (role, hit, route with { ForRankedRole = true }, question);
                return null;
            }
        }
        bool declarations = _identity?.CheckFamilyDeclarations == true;
        var check = route with
        {
            ForRankedRole = !route.ForNamedActor,
            ActionScope = evidence with
            {
                CompleteActivities = true, RequireAdditivePair = true, AllowFamilyDeclaration = declarations
            }
        };
        var live = await ReadRelatedAsync(check, [role], lookAhead, due, scope, question, 3, int.MaxValue, false,
            Remaining(options.LatencyBudget, budgetClock), cancellationToken).ConfigureAwait(false);
        if ((live.Count != 3 && !(declarations && live.Count == 2)) ||
            live.GroupBy(f => f.Predicate).SingleOrDefault(g => g.Count() == 2) is not { } pair)
            return isolated.Length == 0 ? null : ([], isolated);
        var now = _clock.GetUtcNow();
        if (!broad && (FocusRelated(ask.Verb, role.Object, live, live, now) is not [var a, var b] ||
            a.Predicate != pair.Key || b.Predicate != pair.Key)) return null;
        var answers = broad ? live : pair.ToArray();
        Fact[] group = [role, .. answers];
        var copies = ranked.Where(f => group.Any(g => g.FactId == f.FactId)).ToArray();
        var missing = group.Where(g => !copies.Any(f => f.FactId == g.FactId)).ToArray();
        if (answers.Count > options.MaxRelatedPersonFacts || copies.Length + missing.Length != group.Length ||
            copies.Any(f => !group.Any(g => SameRankedEvidence(f, g, scope.OwnerId!, now) &&
                RelatedPersonRoute.SameAnswerEvidence(f, g))) ||
            ranked.Except(copies).Any(f => evidence.SubjectKeys.Contains(MemoryTripleCanonicalizer.CanonicalValue(f.Subject)) &&
                !live.Any(g => SameRankedEvidence(f, g, scope.OwnerId!, now) && RelatedPersonRoute.SameAnswerEvidence(f, g))))
            return ([], copies);
        if (missing.Length > options.MaxFacts - ranked.Count)
        {
            // With two verified members already ranked, the missing one
            // can be the link or either answer. Only a different verified
            // activity by the same person can give up its slot.
            if (!options.CompleteRankedPersonPair || broad || route.ForNamedActor || space <= 0 ||
                ResolveProjectionOptions(options.Projection).AnnotateMatchQuality ||
                options.MaxFacts != 3 || ranked.Count != 3 || copies.Length != 2 || missing is not [var member] ||
                proof.HolderHits.Count != (member.FactId == role.FactId ? 3 : 2) ||
                ranked.Except(copies).ToArray() is not [var other] || other.Subject != role.Object ||
                PersonActionEvidence.MayAnswer(other.Predicate, ask.Verb) ||
                !live.Any(f => SameRankedEvidence(other, f, scope.OwnerId!, now) &&
                    RelatedPersonRoute.SameAnswerEvidence(other, f)) ||
                ContextBudgetEstimator.EstimateChars(missing) > (long)space + ContextBudgetEstimator.EstimateItemChars(other))
                return ([], copies);
            proof.DisplacedActivity = other;
        }
        else if (ContextBudgetEstimator.EstimateChars(missing) > space) return ([], copies);
        proof.Additive = true;
        proof.VerifiedRoute = (check, question, live);
        proof.ReviewCheck = declarations && evidence.VerifyReviewedActions && live.Count == 2
            ? ReviewedActionCheck.AdditivePair : ReviewedActionCheck.GroupVerified;
        capture?.Invoke(role, answers);
        return (missing, []);
    }
}
