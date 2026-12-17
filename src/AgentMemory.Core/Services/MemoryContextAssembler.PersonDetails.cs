using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using System.Diagnostics;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using Microsoft.Extensions.Logging;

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
    private async Task<(IReadOnlyList<Fact> Facts, IReadOnlyDictionary<string, string> Subjects,
        QuestionResolution? Resolved, RelatedRequest? Route, IReadOnlyList<PersonMentions.Person>? Names)> ExpandPersonDetailsAsync(
        IReadOnlyList<Fact> facts, LookAheadResult lookAhead, ProspectiveDueResult due, string question, RecallOptions options,
        bool resolveByBinding, MemoryScope scope, CancellationToken cancellationToken, TimeSpan? remaining,
        bool optionalRead = false)
    {
        var none = (facts, (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(StringComparer.Ordinal),
            (QuestionResolution?)null, (RelatedRequest?)null, (IReadOnlyList<PersonMentions.Person>?)null);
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
        QuestionResolution? resolved = null;
        try
        {
            // PEOPLE-READ-FEWER: the people and their names, without who is confirmed. With the bound reached a namesake may
            // lie past it, and a person whose names were cut off may carry any name, so no name is known to be unique:
            // expand nobody (REV4-1, PR260-F2, N4).
            var page = await TimedAsync("memory.recall.person-names", () => _longTerm.GetPersonNamesPageAsync(
                PersonMentions.MaxPeopleRead, scope, token)).ConfigureAwait(false);
            if (page.BoundReached || page.People.Any(person => !person.Complete)) return none;
            known = page.People.Select(person => new PersonMentions.Person(person.EntityId, person.Surfaces)).ToArray();
            // A complete directory can distinguish a non-person subject from
            // a known but ambiguous person even when no detail is eligible.
            none.Item5 = known;
            var candidates = PersonMentions.Candidates(question, known);
            // R9-QUESTION-RESOLVE: the names today's rule names nobody by; none unless the option is on.
            var contested = options.ResolveContestedNames ? PersonMentions.Contested(question, known) : [];
            if (candidates.Count == 0 && contested.Count == 0) return none;
            // The first three confirmed candidates are the people named; the store decides who is confirmed and reads
            // their facts in the same read.
            if (candidates.Count > 0)
            {
                var read = await TimedAsync("memory.recall.person-details", () => _longTerm.GetNamedPersonDetailsAsync(
                    candidates, seen.Take(512).ToArray(), options.MaxPersonDetailFacts, scope, token)).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                (named, details) = (read.NamedIds, read.Facts);
            }
            else (named, details) = ([], []);
            if (contested.Count > 0)
            {
                var excluded = seen.Concat(details.Select(fact => fact.FactId)).Distinct(StringComparer.Ordinal).Take(512).ToArray();
                (resolved, var added) = await ResolveContestedAsync(question, contested, named, excluded, options, scope, token).ConfigureAwait(false);
                details = [.. details, .. added];
            }
            if (named.Count == 0 && resolved?.Chosen.Count is null or 0) return (facts, none.Item2, resolved, null, known);
        }
        catch (OperationCanceledException) when (expiry is { IsCancellationRequested: true } && !cancellationToken.IsCancellationRequested)
        {
            return none;
        }
        catch (Exception error) when (optionalRead && error is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _logger.LogWarning(error, "Checking priority for a named activity failed. Keeping the ranked facts.");
            return none;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var widened = new List<Fact>(facts);
        // R9-QUESTION-RESOLVE: a resolved person's facts come after today's, with their own allowance, so today's people keep theirs.
        var resolvedFacts = resolved?.Added.Select(fact => fact.FactId).ToHashSet(StringComparer.Ordinal) ?? [];
        foreach (var detail in details.Where(fact => !resolvedFacts.Contains(fact.FactId)).Take(options.MaxPersonDetailFacts)
                     .Concat(details.Where(fact => resolvedFacts.Contains(fact.FactId)).Take(options.MaxPersonDetailFacts)))
            if (seen.Add(detail.FactId)) widened.Add(detail);
        // REV2-5: the spellings of a named person, so the hand-over to current values treats "Ana" and "Ana García" as one.
        // REV3-2: only spellings no other person has; a fact about a shared "Ana" stays its own subject.
        var subjects = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in named.Concat(resolved?.Chosen.Keys ?? []))
        {
            var spellings = PersonMentions.OwnSpellings(known, id);
            // A detail under a shared alias can contradict the requested action.
            // Never drop that spelling before deciding whether there is one answer.
            if (options.PersonActionOnly &&
                known.Where(p => p.Id == id).SelectMany(p => p.Surfaces).Except(spellings).Any()) return none;
            foreach (var surface in spellings)
                subjects.TryAdd(MemoryTripleCanonicalizer.CanonicalValue(surface), id);
        }
        var route = options.MaxRelatedPersonFacts > 0 && named.Count == 1 && resolved is null
            ? FindRelatedPerson(question, named[0], known, widened, resolveByBinding, options.PersonActionOnly) : null;
        if (options.PersonActionOnly && route?.TargetId is not null)
        {
            route = WithActionScope(route, subjects.Keys, known, options);
            if (route is null) return none;
        }
        return (widened, subjects, resolved, route, known);
    }

    // A retraction under any known spelling of either endpoint can
    // veto an action. No spelling can authorize the relationship.
    private static RelatedRequest? WithActionScope(RelatedRequest route, IEnumerable<string> sources,
        IReadOnlyList<PersonMentions.Person> known, RecallOptions options)
    {
        var holderKeys = known.Where(p => p.Id == route.TargetId).SelectMany(p => p.Surfaces)
            .Select(MemoryTripleCanonicalizer.CanonicalValue).Distinct(StringComparer.Ordinal).ToArray();
        var check = new PersonActionScope(route.Action, sources.ToArray(), holderKeys)
        {
            VerifyReviewedActions = options.VerifyReviewedPersonActions && options.VerifyPersonActionSources &&
                options.VerifyRankedPersonActions && options.ValidTime == ValidTimeMode.Current
        };
        if (check.SubjectKeys.Count > 64 || check.SubjectKeys.Any(key => key.Length == 0)) return null;
        return route with { ActionScope = check };
    }

    // Narrow only the extra, unscored subject facts. With an unsupported
    // question or no positive evidence, retain the original expansion.
    private static IReadOnlyList<Fact> FocusNamedDetails(string question, IReadOnlyList<Fact> facts,
        HashSet<string> added, IReadOnlyDictionary<string, string> subjects, string ownerId, DateTimeOffset now)
    {
        var words = question.Trim().TrimEnd('?').ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 4 || words[0] is not ("what" or "where") || words[1] != "does" ||
            !words[^1].All(char.IsLetter) || subjects.Values.Distinct(StringComparer.Ordinal).Skip(1).Any())
            return facts;
        var name = string.Join(' ', words[2..^1]);
        if (!subjects.ContainsKey(MemoryTripleCanonicalizer.CanonicalValue(name))) return facts;
        bool IsSubject(Fact f) => f.OwnerId == ownerId && string.Equals(f.Subject, name, StringComparison.OrdinalIgnoreCase);
        if (facts.Any(f => !IsSubject(f) && subjects.ContainsKey(MemoryTripleCanonicalizer.CanonicalValue(f.Subject))))
            return facts;
        var extras = facts.Where(f => added.Contains(f.FactId) && IsSubject(f)).ToArray();
        if (extras.Length < 2 || extras.Any(f => f.InvalidatedAtUtc is not null || f.CreatedAtUtc > now ||
            (f.ValidFrom ?? f.OccurredOn ?? f.CreatedAtUtc) > now || f.ValidUntil <= now)) return facts;
        var action = words[^1];
        var matched = FocusRelated(action, name, extras, facts, now);
        if (matched.Count == 0 || matched.Count == extras.Length) return facts;
        // A bare action says nothing about where it happened. Only the two
        // stored place relations are specific enough for a location question.
        if (words[0] == "where" && matched.Any(f =>
            MemoryRelationCardinality.Relation(f.Predicate) is not ("works at" or "lives in"))) return facts;
        var omit = extras.ExceptBy(matched.Select(f => f.FactId), f => f.FactId, StringComparer.Ordinal).ToArray();
        var thirdPerson = PersonActionEvidence.ThirdPerson(action);
        // A qualified predicate can supply the answer or withdraw it. Retain the
        // full context whenever we cannot separate it from the matched verb.
        if (omit.Any(f => MemoryTripleCanonicalizer.Canonical(f.Predicate).Split(' ')
            .Any(w => w == action || w == thirdPerson || w is "not" or "no" or "never"))) return facts;
        var ids = omit.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
        return facts.Where(f => !ids.Contains(f.FactId)).ToArray();
    }

    /// <summary>
    /// R9-QUESTION-RESOLVE: what the question means by each contested name it says, from one read of the holders; and the
    /// facts of a chosen person today's rule did not name, from one more read. A read that fails, or a store that cannot
    /// tell, resolves nobody (code <c>question_resolve_skipped</c>) and changes nothing else.
    /// </summary>
    private async Task<(QuestionResolution Resolved, IReadOnlyList<Fact> Added)> ResolveContestedAsync(string question,
        IReadOnlyList<PersonMentions.ContestedName> contested, IReadOnlyList<string> named, IReadOnlyCollection<string> excluded,
        RecallOptions options, MemoryScope scope, CancellationToken token)
    {
        try
        {
            var ids = contested.Where(name => name.HolderIds.Count <= QuestionNameResolver.MaxHolders)
                .SelectMany(name => name.HolderIds).Distinct(StringComparer.Ordinal).Take(12).ToList();
            IReadOnlyList<PersonHolder> read = ids.Count == 0 ? [] : await TimedAsync("memory.recall.question_resolve",
                () => _longTerm.GetPersonHoldersAsync(ids, scope, token)).ConfigureAwait(false);
            // A repeated id can carry competing descriptions. Treat it as unreadable for every name it holds.
            var holders = read.GroupBy(h => h.Entity.EntityId, StringComparer.Ordinal)
                .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
            var weighed = holders.ToDictionary(pair => pair.Key, pair => new QuestionNameResolver.Holder(pair.Value.Entity, pair.Value.Confirmed,
                IdentityRelationCue.Known(pair.Value.Entity, pair.Value.KnownAs), pair.Value.PairedWith), StringComparer.Ordinal);
            var names = contested.Select(name => QuestionNameResolver.Resolve(question, name, weighed)).ToList();
            var chosen = names.Where(r => r.Chosen is not null).Select(r => r.Chosen!).Distinct(StringComparer.Ordinal)
                .ToDictionary(id => id, id => holders[id], StringComparer.Ordinal);
            var picks = chosen.Keys.Where(id => !named.Contains(id, StringComparer.Ordinal)).Take(PersonMentions.MaxNamed).ToList();
            IReadOnlyList<Fact> added = [];
            if (picks.Count > 0)
            {
                var details = await TimedAsync("memory.recall.question_resolve.details", () => _longTerm.GetNamedPersonDetailsAsync(
                    picks, excluded, options.MaxPersonDetailFacts, scope, token)).ConfigureAwait(false);
                added = details.Facts;
            }
            var result = new QuestionResolution(names, chosen, added);
            Activity.Current?.SetTag("memory.recall.question_resolve.codes", string.Join(",", names.Select(r => r.Code)));
            Activity.Current?.SetTag("memory.recall.question_resolve.chosen", string.Join(",", names.Select(r => r.Chosen ?? "-")));
            Activity.Current?.SetTag("memory.recall.question_resolve.different", names.Sum(r => r.Different.Count));
            Activity.Current?.SetTag("memory.recall.question_resolve.facts_added", added.Count);
            return (result, added);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "Resolving the question's contested names failed; recall is as without the option.");
            Activity.Current?.SetTag("memory.recall.question_resolve.codes", QuestionNameResolver.Skipped);
            return (new QuestionResolution([], new Dictionary<string, PersonHolder>(StringComparer.Ordinal), []), []);
        }
    }
}

/// <summary>
/// R9-QUESTION-RESOLVE: what recall resolved for one question: each contested name's resolution, the chosen people (with
/// what they are known as, for the judge), and the facts added for them.
/// </summary>
internal sealed record QuestionResolution(
    IReadOnlyList<QuestionNameResolver.Resolution> Names, IReadOnlyDictionary<string, PersonHolder> Chosen, IReadOnlyList<Fact> Added)
{
    /// <summary>The holders the question's relation rules out, by id.</summary>
    public IReadOnlySet<string> Different { get; } =
        Names.SelectMany(r => r.Different).ToHashSet(StringComparer.Ordinal);
}
