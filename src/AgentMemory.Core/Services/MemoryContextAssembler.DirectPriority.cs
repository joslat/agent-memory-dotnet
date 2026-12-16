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
    // A named detail page includes object bindings. It cannot establish
    // either actor, rule out unbound claims or verify the source messages.
    // Use the introduction only to locate a complete independent proof.
    private static RelatedRequest? DirectProof(Fact role, string verb, string actorId,
        IReadOnlyList<PersonMentions.Person> people)
    {
        if (Unique(role.Object) != actorId || Unique(role.Subject) is not { } sourceId || sourceId == actorId)
            return null;
        var scope = new PersonActionScope(verb, Keys(sourceId), Keys(actorId)) { CompleteActivities = true };
        if (scope.SubjectKeys.Count > 64 || scope.SubjectKeys.Any(string.IsNullOrEmpty)) return null;
        return new RelatedRequest(role.FactId, sourceId, actorId, verb, ActionScope: scope) { ForNamedActor = true };

        string? Unique(string name) =>
            people.Where(p => p.Surfaces.Contains(name, StringComparer.OrdinalIgnoreCase)).Take(2).ToArray() is [var person] &&
            !person.Surfaces.Except(PersonMentions.OwnSpellings(people, person.Id)).Any() ? person.Id : null;

        string[] Keys(string id) => people.Where(p => p.Id == id).SelectMany(p => p.Surfaces)
            .Select(MemoryTripleCanonicalizer.CanonicalValue).Distinct(StringComparer.Ordinal).ToArray();
    }

    private async Task<(IReadOnlyList<Fact> Added, Fact[] Removed)> PreferDirectAsync(
        (string Subject, string Verb) ask, IReadOnlyList<Fact> ranked, IReadOnlyList<Fact> details,
        IReadOnlyDictionary<string, string> subjects, IReadOnlyList<PersonMentions.Person> names,
        LookAheadResult lookAhead, ProspectiveDueResult due, MemoryScope scope, int space,
        TimeSpan? remaining, CancellationToken cancellationToken)
    {
        var owner = scope.OwnerId!;
        var now = _clock.GetUtcNow();
        if (!subjects.TryGetValue(MemoryTripleCanonicalizer.CanonicalValue(ask.Subject), out var actorId) ||
            subjects.Values.Any(id => id != actorId) ||
            details.Where(f => string.Equals(f.Object, ask.Subject, StringComparison.OrdinalIgnoreCase) &&
                IdentityRelationCue.IsPersonalRole(f.Predicate)).Take(2).ToArray() is not [var role] ||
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
            DirectProof(role, ask.Verb, actorId, names) is not { } proof) return ([], []);

        // The entire set is evidence only. Charge only the requested item
        // against the final prompt, with credit for the verified removals.
        var live = await ReadRelatedAsync(proof, [role], lookAhead, due, scope, ask.Subject,
            actions.Length, ContextBudgetEstimator.EstimateChars(actions), false, remaining, cancellationToken)
            .ConfigureAwait(false);
        now = _clock.GetUtcNow();
        if (live.Count != actions.Length || actions.Any(f => !live.Any(other => Matches(f, other)))) return ([], []);
        return (add ? [answer] : [], removed);

        bool Matches(Fact a, Fact b) => SameRankedEvidence(a, b, owner, now) &&
            SourceQuoteMetadata.SameWholeQuote(a.Metadata, b.Metadata);
    }
}
