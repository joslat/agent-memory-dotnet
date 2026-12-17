using System.Diagnostics;
using AgentMemory.Abstractions.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services.Budgeting;
using Microsoft.Extensions.Logging;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    // Record a bounded outcome on this library's recall span only. No subject,
    // source identifier, question, predicate or exception text belongs here.
    private static void RelatedOutcome(string code)
    {
        if (Activity.Current is { IsAllDataRequested: true, OperationName: "memory.recall.total" } span &&
            span.Source == AgentMemoryDiagnostics.Source)
            span.SetTag("memory.recall.related_person.outcome", code);
    }

    // Keep the requested action local. Single-action reads also check the evidence behind the role.
    internal sealed record RelatedRequest(string FactId, string SourceId, string? TargetId, string Action,
        IReadOnlyList<string>? PossibleTargets = null, PersonActionScope? ActionScope = null)
    {
        internal bool ForNamedActor { get; init; }
        internal bool RecheckNames { get; init; }
        internal bool ForRankedRole { get; init; }

        internal bool SameActivityRoute(RelatedRequest? check, Fact role, IReadOnlyList<PersonMentions.Person> people) =>
            check?.TargetId == TargetId && check?.FactId == FactId &&
            (!ForRankedRole || TargetId is not null && check?.SourceId == SourceId &&
                SameDirectProof(DirectProof(role, Action, TargetId, people,
                    ActionScope?.VerifyReviewedActions == true, ActionScope?.AllowFamilyDeclaration == true)));

        internal bool SameDirectProof(RelatedRequest? check) =>
            check?.TargetId == TargetId && check?.FactId == FactId && check?.SourceId == SourceId &&
            check?.ActionScope is { } current && ActionScope is { } original &&
            current.VerifyReviewedActions == original.VerifyReviewedActions &&
            current.AllowFamilyDeclaration == original.AllowFamilyDeclaration &&
            current.SourceKeys.ToHashSet(StringComparer.Ordinal).SetEquals(original.SourceKeys) &&
            current.HolderKeys.ToHashSet(StringComparer.Ordinal).SetEquals(original.HolderKeys);
    }

    // The complete person page used to name the source also guards the target.
    // Names narrow the search. Only the stored bindings can authorize the hop.
    internal static RelatedRequest? FindRelatedPerson(string question, string sourceId,
        IReadOnlyList<PersonMentions.Person> people, IReadOnlyList<Fact> facts, bool resolveByBinding = false,
        bool allowOf = false)
    {
        // Accept a single possessive subject between the auxiliary and a final
        // verb. A matching prefix ("mentor program") or a negated aside is unsafe.
        var words = question.Trim().TrimEnd('?').Replace('’', '\'').ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 5 || words[0] is not ("what" or "where" or "when" or "how" or "why" or "who") ||
            words[1] is not ("does" or "can") || !words[^1].All(char.IsLetter))
        {
            RelatedOutcome("unsupported_question");
            return null;
        }
        var phrase = string.Join(' ', words[2..^1]);
        var sourceNames = PersonMentions.OwnSpellings(people, sourceId);
        var links = facts.Where(f => sourceNames.Contains(f.Subject, StringComparer.OrdinalIgnoreCase) &&
            sourceNames.Any(name => string.Equals(phrase, name + "'s " + MemoryTripleCanonicalizer.Canonical(f.Predicate),
                StringComparison.OrdinalIgnoreCase) || allowOf &&
                string.Equals(phrase, "the " + MemoryTripleCanonicalizer.Canonical(f.Predicate) + " of " + name,
                    StringComparison.OrdinalIgnoreCase))).Take(2).ToArray();
        if (links.Length != 1)
        {
            RelatedOutcome("no_single_role");
            return null;
        }
        var link = links[0];
        if (resolveByBinding && PersonMentions.Key(link.Object) is { } key)
        {
            var possible = people.Where(p => p.Surfaces.Any(s => PersonMentions.Key(s) == key))
                .Take(QuestionNameResolver.MaxHolders + 1).ToArray();
            if (possible.Length is >= 2 and <= QuestionNameResolver.MaxHolders &&
                possible.All(p => p.Id != sourceId && p.Surfaces.Contains(link.Object, StringComparer.OrdinalIgnoreCase)))
                return new RelatedRequest(link.FactId, sourceId, null, words[^1], possible.Select(p => p.Id).ToArray());
        }
        var targets = people.Where(p => p.Surfaces.Contains(link.Object, StringComparer.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (targets.Length != 1 || targets[0].Id == sourceId ||
            !PersonMentions.OwnSpellings(people, targets[0].Id).Contains(link.Object, StringComparer.OrdinalIgnoreCase))
        {
            RelatedOutcome("no_single_target");
            return null;
        }
        return new RelatedRequest(link.FactId, sourceId, targets[0].Id, words[^1]);
    }

    private async Task<IReadOnlyList<Fact>> ReadRelatedAsync(RelatedRequest route,
        IReadOnlyList<Fact> direct, LookAheadResult lookAhead, ProspectiveDueResult due, MemoryScope scope, string question,
        int limit, int space, bool focus, TimeSpan? remaining, CancellationToken cancellationToken = default)
    {
        if (space <= 0 || remaining <= TimeSpan.Zero)
        {
            RelatedOutcome("no_budget");
            return [];
        }
        if (_longTerm is not LongTermMemoryService { RelatedPeople: { } repository })
        {
            RelatedOutcome("store_unavailable");
            return [];
        }
        // The extra line has the same surface as another person. Do not mix it with another claim
        // under that spelling or with dated evidence that could give it a different interpretation.
        if (route.PossibleTargets is not null &&
            (direct.Count != 1 || lookAhead.Ids.Count != 0 || !due.IsEmpty))
        {
            RelatedOutcome("mixed_context");
            return [];
        }
        using var timeout = remaining is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (remaining is { } time) timeout!.CancelAfter(time);
        var token = timeout?.Token ?? cancellationToken;
        var now = _clock.GetUtcNow();
        var role = direct.First(f => f.FactId == route.FactId);
        IReadOnlyList<Fact> found;
        try
        {
            found = await TimedAsync("memory.recall.related-person", () =>
                repository.ReadRelatedPersonAsync(new RelatedPersonRoute(route.FactId, route.SourceId, route.TargetId,
                    route.PossibleTargets, route.ActionScope is null ? null : role, route.ActionScope),
                    scope.OwnerId!, now, token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            bool broad = route.ActionScope?.CompleteActivities == true;
            bool verifyNames = broad || route.RecheckNames;
            if ((verifyNames || route.PossibleTargets is not null) && found.Count != 0)
            {
                // Ordinary entity writes can introduce a rival after the initial page, including for
                // the source. Check the visible names again before relying on the contested route.
                var page = await _longTerm.GetPersonNamesPageAsync(PersonMentions.MaxPeopleRead, scope, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (page.BoundReached || page.People.Any(p => !p.Complete)) return [];
                var people = page.People.Select(p => new PersonMentions.Person(p.EntityId, p.Surfaces)).ToArray();
                var check = route.ForNamedActor ? DirectProof(role, route.Action, route.TargetId!, people,
                    route.ActionScope?.VerifyReviewedActions == true, route.ActionScope?.AllowFamilyDeclaration == true) :
                    FindRelatedPerson(question, route.SourceId, people, direct, !verifyNames, allowOf: verifyNames);
                bool same = route.ForNamedActor ? route.SameDirectProof(check) :
                    verifyNames ? route.SameActivityRoute(check, role, people) :
                    check?.PossibleTargets is { } latest && route.PossibleTargets!.ToHashSet(StringComparer.Ordinal).SetEquals(latest);
                var named = route.ForNamedActor ? route.TargetId! : route.SourceId;
                if (!same || !PersonMentions.Candidates(question, people).SequenceEqual([named]))
                {
                    RelatedOutcome("changed_names");
                    return [];
                }
            }
        }
        catch (OperationCanceledException) when (timeout?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            RelatedOutcome("read_timeout");
            return [];
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            RelatedOutcome("read_error");
            _logger.LogWarning(error, "Reading a related person's details failed. Keeping direct results.");
            return [];
        }

        var dated = lookAhead.Upcoming.Concat(lookAhead.Overlapping).Concat(lookAhead.Window)
            .Concat(due.Expiring).Concat(due.Due);
        var target = role.Object;
        if (route.ActionScope is { CompleteActivities: true })
        {
            var finalNow = _clock.GetUtcNow();
            if (found.Count < (route.ActionScope.AllowFamilyDeclaration ? 1 : 2) ||
                found.Count > limit || !CurrentOwnedDetail(role, scope.OwnerId!, finalNow) ||
                found.Any(f => !CurrentOwnedDetail(f, scope.OwnerId!, finalNow) || f.Subject != target ||
                    PersonActionEvidence.PossibleWithdrawal(f.Predicate)) ||
                (!route.ActionScope.RequireAdditivePair &&
                    found.Select(f => f.Predicate).Distinct(StringComparer.OrdinalIgnoreCase).Count() != found.Count) ||
                ContextBudgetEstimator.EstimateChars(found) > space) return [];
            var group = SelectRelated(target, direct, dated, found, finalNow, limit, space);
            if (group.Count != found.Count) return [];
            return group;
        }
        if (route.ActionScope is not null && SinglePersonAction(target, route.Action, found, scope.OwnerId!, now) is null)
        {
            RelatedOutcome(found.Count == 0 ? "no_verified_details" : "none_selected");
            return [];
        }
        var selected = SelectRelated(target, direct, dated, found, now, limit, space,
            focus ? route.Action : null);
        RelatedOutcome(found.Count == 0 ? "no_verified_details" : selected.Count == 0 ? "none_selected" : "added");
        return selected;
    }

    internal static IReadOnlyList<Fact> SelectRelated(string targetName, IReadOnlyList<Fact> direct, IEnumerable<Fact> dated,
        IReadOnlyList<Fact> found, DateTimeOffset now, int limit, int space, string? action = null)
    {
        var existing = direct.Concat(dated).ToArray();
        var seen = existing.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
        // All returned subjects are bound to this one ID. Compare every spelling
        // before selecting what can be shown under the name in the direct fact.
        var competitors = found.Select(f => f with { Subject = targetName });
        var current = ValueHandOver.Current([.. existing, .. competitors], now);
        var live = current.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
        if (direct.Any(f => !live.Contains(f.FactId))) return [];
        if (action is not null)
            found = FocusRelated(action, targetName, found, current, now);
        var added = new List<Fact>();
        foreach (var fact in found)
        {
            if (!string.Equals(fact.Subject, targetName, StringComparison.OrdinalIgnoreCase) ||
                !live.Contains(fact.FactId) || !seen.Add(fact.FactId)) continue;
            var cost = ContextBudgetEstimator.EstimateItemChars(fact);
            if (cost > space) continue;
            space -= cost;
            added.Add(fact);
            if (added.Count == limit) break;
        }
        return added;
    }

    // Run after comparing all spellings, before spending any slots. Matching a verb
    // cannot establish a relationship or break a tie between current scalar values.
    private static IReadOnlyList<Fact> FocusRelated(string action, string target, IReadOnlyList<Fact> found,
        IReadOnlyList<Fact> current, DateTimeOffset now)
    {
        var targetKey = MemoryTripleCanonicalizer.CanonicalValue(target);
        var conflicts = current.Where(f => f.InvalidatedAtUtc is null && (f.ValidUntil is null || f.ValidUntil > now) &&
                f.CreatedAtUtc <= now && (f.ValidFrom ?? f.OccurredOn ?? f.CreatedAtUtc) <= now &&
                MemoryTripleCanonicalizer.CanonicalValue(f.Subject) == targetKey)
            .GroupBy(f => (f.OwnerId, Relation: MemoryRelationCardinality.Relation(f.Predicate)))
            .Where(g => g.Key.Relation is not null && g.Select(f => MemoryTripleCanonicalizer.CanonicalValue(f.Object))
                .Distinct(StringComparer.Ordinal).Skip(1).Any())
            .Select(g => g.Key).ToHashSet();
        var thirdPerson = PersonActionEvidence.ThirdPerson(action);
        var relation = MemoryRelationLexicon.Default.Resolve(action);
        return found.Where(f =>
        {
            var predicate = MemoryTripleCanonicalizer.Canonical(f.Predicate);
            var scalar = MemoryRelationCardinality.Relation(predicate);
            if (conflicts.Contains((f.OwnerId, scalar))) return false;
            if (predicate == action || predicate == thirdPerson) return true;
            // Only a declared present state can extend a verb to a phrase. In
            // particular, a later mention of a previous home is still history.
            if (scalar is null) return false;
            if (relation is not null) return relation == scalar;
            // Bare query stop forms cannot expand to synonyms. A literal present
            // predicate such as "works at" still names the requested action.
            return (predicate.StartsWith(action + " ", StringComparison.Ordinal) ||
                    predicate.StartsWith(thirdPerson + " ", StringComparison.Ordinal)) &&
                MemoryRelationLexicon.Default.ResolveStored(action) == scalar;
        }).ToArray();
    }
}
