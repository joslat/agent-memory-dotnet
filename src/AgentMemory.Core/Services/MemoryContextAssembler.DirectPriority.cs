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
    // Failure of a group proof alone is never evidence against one member.
    // Keep an already ranked answer from the introduction only if a separate
    // source read rejects just the other claim and a focused traversal still
    // proves the answer. No new fact or slot can come from this check.
    private async Task<bool> VerifyRankedIntroductionAsync(RelatedRequest route, Fact role, Fact answer, Fact other,
        string question, RankedRoleCheck proof, MemoryScope scope, TimeSpan? budget, Stopwatch? clock,
        CancellationToken cancellationToken)
    {
        if (route is not { TargetId: not null, PossibleTargets: null,
                ActionScope: { VerifyReviewedActions: true, RequireAdditivePair: false } evidence } ||
            role.FactId != route.FactId || role.Object != answer.Subject || other.Subject != answer.Subject ||
            role.SourceMessageIds is not [var root] || answer.SourceMessageIds is not [var origin] || root != origin ||
            other.SourceMessageIds is not [var later] || later == root || !PersonQualifier.Action(other.Predicate, other.Object) ||
            PersonActionEvidence.PossibleWithdrawal(other.Predicate) ||
            PersonActionEvidence.MayAnswer(other.Predicate, route.Action) ||
            evidence.SubjectKeys.Contains(MemoryTripleCanonicalizer.CanonicalValue(other.Object))) return false;
        var owner = scope.OwnerId!;
        var check = new RankedRoleCheck(proof.Repository, true)
        {
            ReviewCheck = ReviewedActionCheck.Single, RankedRoles = [role], RankedActions = [answer, other],
            DirectAction = route.ForNamedActor ? (answer.FactId, route.Action) : null
        };
        var verified = await CheckSelectedSourcesAsync(check, [role, answer, other], ([], []), owner,
            Remaining(budget, clock), cancellationToken).ConfigureAwait(false);
        if (verified.Removed is not [var rejected] || rejected.FactId != other.FactId) return false;
        var focused = route with { RecheckNames = true, ActionScope = evidence with { CompleteActivities = false } };
        var live = await ReadRelatedAsync(focused, [role], LookAheadResult.None, ProspectiveDueResult.Empty, scope,
            question, 1, ContextBudgetEstimator.EstimateItemChars(answer), true,
            Remaining(budget, clock), cancellationToken).ConfigureAwait(false);
        if (live is not [var current] || !RelatedPersonRoute.SameAnswerEvidence(answer, current) ||
            !CurrentOwnedDetail(role, owner, _clock.GetUtcNow())) return false;
        if (!route.ForNamedActor) proof.VerifiedRoute = (focused, question, live);
        return true;
    }

    // A named detail page includes object bindings. It cannot establish
    // either actor, rule out unbound claims or verify the source messages.
    // Use the introduction only to locate a complete independent proof.
    private static RelatedRequest? DirectProof(Fact role, string verb, string actorId,
        IReadOnlyList<PersonMentions.Person> people, bool verifyReviewed, bool allowDeclaration)
    {
        if (Unique(role.Object) != actorId || Unique(role.Subject) is not { } sourceId || sourceId == actorId)
            return null;
        var scope = new PersonActionScope(verb, Keys(sourceId), Keys(actorId))
        {
            CompleteActivities = true, VerifyReviewedActions = verifyReviewed, AllowFamilyDeclaration = allowDeclaration
        };
        if (scope.SubjectKeys.Count > 64 || scope.SubjectKeys.Any(string.IsNullOrEmpty)) return null;
        return new RelatedRequest(role.FactId, sourceId, actorId, verb, ActionScope: scope) { ForNamedActor = true };

        string? Unique(string name) =>
            people.Where(p => p.Surfaces.Contains(name, StringComparer.OrdinalIgnoreCase)).Take(2).ToArray() is [var person] &&
            !person.Surfaces.Except(PersonMentions.OwnSpellings(people, person.Id)).Any() ? person.Id : null;

        string[] Keys(string id) => people.Where(p => p.Id == id).SelectMany(p => p.Surfaces)
            .Select(MemoryTripleCanonicalizer.CanonicalValue).Distinct(StringComparer.Ordinal).ToArray();
    }

    // A verified group can contain the answer and another activity.
    // A missing role may only replace an independently verified activity
    // by this same actor. Otherwise the introduction must already rank.
    // The full group is proof, never an additional prompt allowance.
    private async Task<(IReadOnlyList<Fact> Added, Fact[] Removed)> CheckRoleActivitiesAsync(
        RelatedRequest route, PersonActionScope evidence, string question, IReadOnlyList<Fact> details,
        IReadOnlyList<Fact> ranked, Fact? requestedHit, LookAheadResult lookAhead, ProspectiveDueResult due, MemoryScope scope,
        int space, TimeSpan? remaining, RankedRoleCheck? verification, Action<Fact, IReadOnlyList<Fact>>? capture, bool missingRole,
        CancellationToken cancellationToken)
    {
        var owner = scope.OwnerId!;
        var now = _clock.GetUtcNow();
        if (details.Where(f => f.FactId == route.FactId).ToArray() is not [var role] ||
            details.Any(f => !CurrentOwnedDetail(f, owner, now) ||
                PersonActionEvidence.PossibleWithdrawal(f.Predicate))) return ([], []);
        var links = ranked.Where(f => f.FactId == route.FactId).ToArray();
        if (missingRole ? links.Length != 0 : links is not [var link] || !Matches(link, role)) return ([], []);

        var actor = new List<Fact>();
        foreach (var hit in ranked)
        {
            if (hit.FactId == role.FactId) continue;
            if (!CurrentOwnedDetail(hit, owner, now) ||
                evidence.SubjectKeys.Contains(MemoryTripleCanonicalizer.CanonicalValue(hit.Object))) return ([], []);
            if (!evidence.SubjectKeys.Contains(MemoryTripleCanonicalizer.CanonicalValue(hit.Subject))) continue;
            if (hit.Subject != role.Object || !PersonQualifier.Action(hit.Predicate, hit.Object)) return ([], []);
            actor.Add(hit);
        }
        if (actor.Count is 0 or > 8 || actor.All(f => PersonActionEvidence.MayAnswer(f.Predicate, route.Action)) ||
            ranked.Select(f => f.FactId).Distinct(StringComparer.Ordinal).Count() != ranked.Count) return ([], []);
        if (missingRole && (actor.Count != 2 || actor.Count(f =>
            PersonActionEvidence.MayAnswer(f.Predicate, route.Action)) != 1)) return ([], []);

        var proof = route with { ForRankedRole = true, ActionScope = evidence with { CompleteActivities = true } };
        var live = await ReadRelatedAsync(proof, details, lookAhead, due, scope, question,
            8, int.MaxValue, false, remaining, cancellationToken).ConfigureAwait(false);
        now = _clock.GetUtcNow();
        if (!CurrentOwnedDetail(role, owner, now) ||
            SinglePersonAction(role.Object, route.Action, live, owner, now) is not { } answer ||
            requestedHit is not null && !Matches(requestedHit, answer) ||
            actor.Any(hit => !live.Any(f => Matches(hit, f))) ||
            ranked.Except(actor).Any(hit => live.Any(f => hit.FactId == f.FactId))) return ([], []);

        var removed = actor.Where(f => f.FactId != answer.FactId).ToArray();
        if (removed.Length == 0) return ([], []);
        if (verification is not null) verification.VerifiedRoute = (proof, question, live);
        if (missingRole)
        {
            if (removed.Length != 1 || (long)space + ContextBudgetEstimator.EstimateChars(removed) <
                ContextBudgetEstimator.EstimateItemChars(role)) return ([], []);
            capture?.Invoke(role, [answer]);
            return ([role], removed);
        }
        capture?.Invoke(role, [answer]);
        if (removed.Length != actor.Count) return ([], removed);
        if ((long)space + ContextBudgetEstimator.EstimateChars(removed) <
            ContextBudgetEstimator.EstimateItemChars(answer)) return ([], []);
        return ([answer], removed);

        bool Matches(Fact a, Fact b) => SameRankedEvidence(a, b, owner, now) &&
            SourceQuoteMetadata.SameWholeQuote(a.Metadata, b.Metadata);
    }

    private async Task<(IReadOnlyList<Fact> Added, Fact[] Removed)> PreferDirectAsync(
        (string Subject, string Verb) ask, IReadOnlyList<Fact> ranked, IReadOnlyList<Fact> details,
        IReadOnlyDictionary<string, string> subjects, IReadOnlyList<PersonMentions.Person> names,
        LookAheadResult lookAhead, ProspectiveDueResult due, MemoryScope scope, int space,
        bool verifyReviewed, bool allowDeclaration, TimeSpan? remaining, CancellationToken cancellationToken)
    {
        var owner = scope.OwnerId!;
        var now = _clock.GetUtcNow();
        if (!subjects.TryGetValue(MemoryTripleCanonicalizer.CanonicalValue(ask.Subject), out var actorId) ||
            subjects.Values.Any(id => id != actorId) ||
            details.Where(f => string.Equals(f.Object, ask.Subject, StringComparison.OrdinalIgnoreCase) &&
                IdentityRelationCue.CanDescribeKnownPerson(f.Predicate)).Take(2).ToArray() is not [var role] ||
            !CurrentOwnedDetail(role, owner, now)) return ([], []);

        var actions = details.Where(f => subjects.ContainsKey(MemoryTripleCanonicalizer.CanonicalValue(f.Subject))).ToArray();
        if (actions.Length is < 2 or > 8 || actions.Any(f => !PersonQualifier.Action(f.Predicate, f.Object)) ||
            SinglePersonAction(ask.Subject, ask.Verb, actions, owner, now) is not { } answer) return ([], []);
        var samePerson = ranked.Where(f => subjects.ContainsKey(MemoryTripleCanonicalizer.CanonicalValue(f.Subject))).ToArray();
        if (samePerson.Select(f => f.FactId).Distinct(StringComparer.Ordinal).Count() != samePerson.Length ||
            samePerson.Any(hit => !actions.Any(f => Matches(hit, f))) ||
            ranked.Except(samePerson).Any(hit => actions.Any(f => f.FactId == hit.FactId))) return ([], []);

        var removed = samePerson.Where(f => f.FactId != answer.FactId).ToArray();
        bool add = removed.Length == samePerson.Length;
        if (removed.Length == 0 || add && (long)space + ContextBudgetEstimator.EstimateChars(removed) <
                ContextBudgetEstimator.EstimateItemChars(answer) ||
            DirectProof(role, ask.Verb, actorId, names, verifyReviewed, allowDeclaration) is not { } proof) return ([], []);

        // The entire set is evidence only. Charge only the requested item
        // against the final prompt, with credit for the verified removals.
        var live = await ReadRelatedAsync(proof, [role], lookAhead, due, scope, ask.Subject,
            actions.Length, ContextBudgetEstimator.EstimateChars(actions), false, remaining, cancellationToken)
            .ConfigureAwait(false);
        now = _clock.GetUtcNow();
        // A live subject binding cannot override a failed group proof. Keep
        // unrelated hits, but withhold the requested hit if it was ranked.
        if (live.Count != actions.Length || actions.Any(f => !live.Any(other => Matches(f, other))))
            return ([], samePerson.Where(f => f.FactId == answer.FactId).ToArray());
        return (add ? [answer] : [], removed);

        bool Matches(Fact a, Fact b) => SameRankedEvidence(a, b, owner, now) &&
            SourceQuoteMetadata.SameWholeQuote(a.Metadata, b.Metadata);
    }
}
