using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Memory;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    /// <summary>Person details: the caller's explicit choice, else on where evidence-based identity runs.</summary>
    private bool PersonDetailsOn(RecallOptions options) => _identity?.PersonDetails(options.PersonDetails) ?? options.PersonDetails == true;

    /// <summary>
    /// ILC-33: the facts bound to the confirmed people the question names, by a unique name only. PEOPLE-READ-FEWER: two
    /// bounded reads. The owner's people with their names (none when there are 1,000 or more: a namesake may lie past the
    /// bound, so nobody is named); then, only when the question could name one of them, who of those candidates is
    /// confirmed and their facts, in one read. Also returns each named person's spellings, so the hand-over to current
    /// values treats them as one subject (REV2-5).
    /// </summary>
    private async Task<(IReadOnlyList<Fact> Facts, IReadOnlyDictionary<string, string> Subjects)> ExpandPersonDetailsAsync(
        IReadOnlyList<Fact> facts, LookAheadResult lookAhead, ProspectiveDueResult due, string question, RecallOptions options,
        MemoryScope scope, CancellationToken cancellationToken, TimeSpan? remaining)
    {
        var none = (facts, (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(StringComparer.Ordinal));
        if (!PersonDetailsOn(options) || options.MaxFacts <= 0 || options.MaxPersonDetailFacts == 0 || string.IsNullOrWhiteSpace(question))
            return none;
        if (options.MaxPersonDetailFacts is < 0 or > 64)
            throw new ArgumentOutOfRangeException(nameof(options), "Person detail cap must be between 0 and 64.");
        if (remaining is { } left && left <= TimeSpan.Zero) return none;
        var seen = facts.Concat(lookAhead.Window).Concat(lookAhead.Upcoming).Concat(lookAhead.Overlapping)
            .Concat(due.Due).Concat(due.Expiring).Select(fact => fact.FactId).ToHashSet(StringComparer.Ordinal);
        using var expiry = remaining is not null ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        if (expiry is not null) expiry.CancelAfter(remaining!.Value);
        var token = expiry?.Token ?? cancellationToken;
        IReadOnlyList<Fact> details;
        IReadOnlyList<PersonMentions.Person> known;
        IReadOnlyList<string> named;
        try
        {
            // PEOPLE-READ-FEWER: the people and their names, without who is confirmed. With the bound reached a namesake may
            // lie past it, and a person whose names were cut off may carry any name, so no name is known to be unique:
            // expand nobody (REV4-1, PR260-F2, N4).
            var page = await TimedAsync("memory.recall.person-names", () => _longTerm.GetPersonNamesPageAsync(
                PersonMentions.MaxPeopleRead, scope, token)).ConfigureAwait(false);
            if (page.BoundReached || page.People.Any(person => !person.Complete)) return none;
            known = page.People.Select(person => new PersonMentions.Person(person.EntityId, person.Surfaces)).ToArray();
            var candidates = PersonMentions.Candidates(question, known);
            if (candidates.Count == 0) return none;
            // The first three confirmed candidates are the people named; the store decides who is confirmed and reads
            // their facts in the same read.
            var read = await TimedAsync("memory.recall.person-details", () => _longTerm.GetNamedPersonDetailsAsync(
                candidates, seen.Take(512).ToArray(), options.MaxPersonDetailFacts, scope, token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            named = read.NamedIds;
            details = read.Facts;
            if (named.Count == 0) return none;
        }
        catch (OperationCanceledException) when (expiry is { IsCancellationRequested: true } && !cancellationToken.IsCancellationRequested)
        {
            return none;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var widened = new List<Fact>(facts);
        foreach (var detail in details.Take(options.MaxPersonDetailFacts))
            if (seen.Add(detail.FactId)) widened.Add(detail);
        // REV2-5: the spellings of a named person, so the hand-over to current values treats "Ana" and "Ana García" as one.
        // REV3-2: only spellings no other person has; a fact about a shared "Ana" stays its own subject.
        var subjects = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in named)
            foreach (var surface in PersonMentions.OwnSpellings(known, id))
                subjects.TryAdd(MemoryTripleCanonicalizer.CanonicalValue(surface), id);
        return (widened, subjects);
    }
}
