using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Memory;

namespace AgentMemory.Core.Services;

/// <summary>Period evidence uses explicit bindings only. Names never connect two facts.</summary>
internal static class PeriodEvidence
{
    internal const int PageSize = 1025;

    // Prefer a complete, explicitly named event to a substring. A free-standing noun,
    // a location or an ongoing/future period must not acquire a date by similarity.
    internal static string? EventName(string question)
    {
        if (question.Length is 0 or > 2048) return null;
        var text = question.Trim().TrimEnd('?', '.', '!').TrimEnd();
        var i = text.IndexOf(" at the ", StringComparison.OrdinalIgnoreCase);
        var length = 8;
        if (i < 0)
        {
            i = text.IndexOf(" during the ", StringComparison.OrdinalIgnoreCase);
            length = 12;
        }
        if (i <= 0) return null;
        var name = text[(i + length)..].Trim();
        if (name.Length is < 2 or > 120 || name.Any(ch => ch is '?' or ',' or ';' or '!')) return null;
        var prefix = " " + text[..i] + " ";
        if (new[] { "will", "next", "upcoming", "today", "tomorrow", "now", "is", "are", "not" }
            .Any(word => prefix.Contains($" {word} ", StringComparison.OrdinalIgnoreCase))) return null;
        return name;
    }

    internal static TimeWindow? Anchor(
        string name, IReadOnlyList<PeriodIdentityFact> rows, DateTimeOffset reference)
    {
        if (rows.Count >= PageSize) return null;
        var matches = rows.Where(r => Is(r.Kind, "EVENT") && r.Names.Any(n => Is(n, name))).ToArray();
        if (matches.Length == 0 || matches.Any(r => r.Pending || r.EntityId != matches[0].EntityId)) return null;

        var evidence = rows.Where(r => r.EntityId == matches[0].EntityId && Is(r.Kind, "EVENT")).ToArray();
        if (evidence.Any(r => r.Pending)) return null;
        var dated = evidence.Where(r => r.Fact.OccurredOn.HasValue).ToArray();
        if (dated.Length == 0 || dated.Any(r => r.Fact.OccurredOn >= reference)) return null;
        var first = dated.Where(r => r.Names.Any(n => Is(n, name)))
            .OrderBy(r => r.Fact.FactId, StringComparer.Ordinal).FirstOrDefault()?.Fact;
        if (first is null) return null;
        if (EventSpan(first) is not { } span || span.End >= reference
            || dated.Any(r => EventSpan(r.Fact) != span)) return null;
        return new TimeWindow
        {
            StartUtc = span.Start.ToUniversalTime(), EndUtc = span.End.ToUniversalTime(),
            Anchor = name, AnchorFactId = first.FactId
        };
    }

    // An event used as a named time denotes its calendar day unless recorded more coarsely.
    private static (DateTimeOffset Start, DateTimeOffset End)? EventSpan(Fact fact)
    {
        try
        {
            return MemoryContextAssembler.Span(fact.OccurredOn!.Value, fact.OccurredOnPrecision);
        }
        catch (ArgumentOutOfRangeException)
        {
            // The first or last calendar unit may have no representable boundary in its offset.
            return null;
        }
    }

    internal static (IReadOnlyList<Fact> Facts, IReadOnlyList<RecalledRelationship> Links) Resolve(
        string question, TimeWindow period, IReadOnlyList<Fact> seeds, IReadOnlyList<PeriodIdentityFact> rows,
        int peopleLimit, int eventLimit, int identityLimit, IReadOnlyList<RecalledRelationship> edges,
        int detailLimit, int linkLimit, IReadOnlyList<PeriodIdentityFact> history)
    {
        if (question.Length > 2048 || history.Count >= PageSize || edges.Count >= PageSize)
            return (seeds, []);
        var result = seeds.ToList();
        var seen = seeds.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
        var seedIds = new HashSet<string>(seen, StringComparer.Ordinal);
        var veto = history.Where(r => r.Pending).Select(r => r.EntityId).ToHashSet(StringComparer.Ordinal);
        var eligible = rows.Where(r => !veto.Contains(r.EntityId)).ToArray();

        void Add(IEnumerable<PeriodIdentityFact> from, int limit)
        {
            if (limit <= 0) return;
            foreach (var row in from.OrderByDescending(r => r.Fact.Confidence)
                         .ThenBy(r => r.Fact.FactId, StringComparer.Ordinal))
            {
                if (!seen.Add(row.Fact.FactId)) continue;
                result.Add(row.Fact);
                if (--limit == 0) break;
            }
        }

        if (eventLimit > 0)
        {
            var events = eligible.Where(r => Is(r.Kind, "EVENT")).ToArray();
            var anchors = events.Where(r => period.AnchorFactId is null ? seedIds.Contains(r.Fact.FactId)
                : r.Fact.FactId == period.AnchorFactId && r.Names.Any(n => Is(n, period.Anchor!)))
                .Select(r => r.EntityId).ToHashSet(StringComparer.Ordinal);
            Add(events.Where(r => anchors.Contains(r.EntityId)), eventLimit);
        }
        if (peopleLimit <= 0 && identityLimit <= 0 && edges.Count == 0) return (result, []);

        // Resolve once, across all requested sources and before any response cap.
        // Include both ends in the namesake check. An edge alone cannot add
        // a new directly named person to ordinary detail expansion.
        var surfaces = rows.Where(r => Is(r.Kind, "PERSON")).SelectMany(r => r.Names.Select(n => (r.EntityId, Name: n)));
        var names = surfaces.Concat(edges.Select(e => (EntityId: e.Relationship.SourceEntityId, Name: e.SourceName)))
            .Concat(edges.Select(e => (EntityId: e.Relationship.TargetEntityId, Name: e.TargetName)));
        var persons = People(names);
        var named = PersonMentions.Candidates(question, persons).Where(id => !veto.Contains(id))
            .ToHashSet(StringComparer.Ordinal);
        var roles = MatchRoles(question, period, rows, history, edges, persons, named, veto);
        var people = eligible.Where(r => Is(r.Kind, "PERSON")).ToArray();

        bool Detail(PeriodIdentityFact row, IReadOnlySet<TimeWindow> windows) =>
            row.Role == IdentityFactRole.Subject && row.EntityId == roles.UniqueHolder
            && !roles.VetoedFacts.Contains(row.Fact.FactId)
            && windows.Any(window => MemoryContextAssembler.OverlapsPeriod(row.Fact, window));

        var peopleAdded = 0;
        if (peopleLimit > 0)
        {
            var before = result.Count;
            var windows = roles.Support.Where(s => s.FactId != null).Select(s => s.Window).ToHashSet();
            Add(roles.Assertions, peopleLimit);
            Add(people.Where(r => Detail(r, windows)), peopleLimit - (result.Count - before));
            var direct = PersonMentions.Candidates(question, edges.Count == 0 ? persons : People(surfaces))
                .Where(named.Contains).Take(PersonMentions.MaxNamed).ToHashSet(StringComparer.Ordinal);
            Add(people.Where(r => direct.Contains(r.EntityId) && !roles.VetoedFacts.Contains(r.Fact.FactId)),
                peopleLimit - (result.Count - before));
            peopleAdded = result.Count - before;
        }

        if (identityLimit > 0)
        {
            // A retrieved role is evidence of that role, not an independent mention
            // of its object. Other seed facts still authorize ordinary expansion.
            var ids = eligible.Where(r => seedIds.Contains(r.Fact.FactId) && !roles.RoleObjects.Contains(r))
                .Select(r => r.EntityId).ToHashSet(StringComparer.Ordinal);
            var windows = roles.Support.Where(s => s.FactId != null && seedIds.Contains(s.FactId))
                .Select(s => s.Window).ToHashSet();
            Add(eligible.Where(r => !roles.VetoedFacts.Contains(r.Fact.FactId)
                && (ids.Contains(r.EntityId) || Detail(r, windows))), identityLimit);
        }

        if (roles.Links.Count > 0)
        {
            var windows = roles.Support.Where(s => s.ViaEdge).Select(s => s.Window).ToHashSet();
            Add(eligible.Where(r => Detail(r, windows)), Math.Max(detailLimit, peopleLimit - peopleAdded));
        }
        return (result, roles.Links.Take(linkLimit).ToArray());
    }

    private static PersonMentions.Person[] People(IEnumerable<(string EntityId, string Name)> surfaces) =>
        surfaces.GroupBy(r => r.EntityId, StringComparer.Ordinal).Select(g => new PersonMentions.Person(g.Key,
            g.Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())).ToArray();

    private sealed record Support(string? FactId, TimeWindow Window, bool ViaEdge);
    private sealed record RoleEvidence(
        IReadOnlySet<PeriodIdentityFact> RoleObjects, IReadOnlyList<PeriodIdentityFact> Assertions,
        IReadOnlySet<string> VetoedFacts, IReadOnlyList<RecalledRelationship> Links,
        IReadOnlySet<Support> Support, string? UniqueHolder);

    private static RoleEvidence MatchRoles(
        string question, TimeWindow period, IReadOnlyList<PeriodIdentityFact> rows,
        IReadOnlyList<PeriodIdentityFact> history, IReadOnlyList<RecalledRelationship> edges,
        IReadOnlyList<PersonMentions.Person> persons, IReadOnlySet<string> named, IReadOnlySet<string> veto)
    {
        var spellings = persons.ToDictionary(p => p.Id, p => p.Surfaces, StringComparer.Ordinal);
        bool Requested(string id, string predicate) =>
            spellings.TryGetValue(id, out var names) && names.Any(n => NamesRole(question, n, predicate));

        // A spelling may match a role only on its explicitly bound subject.
        // Reserve even ambiguous role objects so a seed cannot bypass that check.
        var subjects = rows.Where(r => r.Role == IdentityFactRole.Subject && Is(r.Kind, "PERSON")
            && Requested(r.EntityId, r.Fact.Predicate)).ToLookup(r => r.Fact.FactId, r => r.EntityId);
        var objects = rows.Where(r => r.Role == IdentityFactRole.Object && Is(r.Kind, "PERSON")
            && (subjects.Contains(r.Fact.FactId)
                || NamesRole(question, IsOwner(r.Fact.Subject) ? null : r.Fact.Subject, r.Fact.Predicate))).ToHashSet();
        var bound = objects.Where(r => IsOwner(r.Fact.Subject) || subjects[r.Fact.FactId].Any(named.Contains)).ToArray();
        var excluded = objects.Where(r => veto.Contains(r.EntityId)).Select(r => r.Fact.FactId)
            .ToHashSet(StringComparer.Ordinal);
        var assertions = bound.Where(r => !excluded.Contains(r.Fact.FactId)).ToArray();
        var ambiguous = bound.Length != assertions.Length;
        var targets = assertions.Select(r => r.EntityId).ToHashSet(StringComparer.Ordinal);
        var relevant = new List<RecalledRelationship>();
        var spans = new HashSet<Support>();
        var constrained = new HashSet<string>(StringComparer.Ordinal);
        var sources = new HashSet<string>(StringComparer.Ordinal);

        if (edges.Count > 0)
        {
            // An out-of-period filing can veto an undated observation. Match
            // the entire predicate using the same word boundaries as the question.
            var holders = history.Where(r => r.Role == IdentityFactRole.Object).ToLookup(r => r.Fact.FactId);
            var bySource = history.Where(r => r.Role == IdentityFactRole.Subject)
                .ToLookup(r => (r.EntityId, RoleKey(r.Fact.Predicate)), r => r.Fact.FactId);
            var byOwner = history.Where(r => r.Role == IdentityFactRole.Object && IsOwner(r.Fact.Subject))
                .ToLookup(r => RoleKey(r.Fact.Predicate));
            var current = rows.ToHashSet();
            foreach (var edge in edges)
            {
                var link = edge.Relationship;
                var owner = IsOwner(edge.SourceName);
                var matches = owner ? NamesRole(question, null, link.RelationshipType)
                    : Requested(link.SourceEntityId, link.RelationshipType);
                if (!matches || Narrow(period, link.ValidFrom, link.ValidUntil) is not { } edgeWindow) continue;
                if ((!owner && !named.Contains(link.SourceEntityId)) ||
                    veto.Contains(link.SourceEntityId) || veto.Contains(link.TargetEntityId))
                {
                    ambiguous = true;
                    continue;
                }

                var key = RoleKey(link.RelationshipType);
                var filings = bySource[(link.SourceEntityId, key)].Distinct().SelectMany(id => holders[id]);
                var candidates = (owner ? filings.Union(byOwner[key]) : filings).ToArray();
                var supported = candidates.Length == 0;
                if (supported) spans.Add(new(null, edgeWindow, true));
                foreach (var holder in candidates.Where(current.Contains))
                {
                    targets.Add(holder.EntityId);
                    if (holder.EntityId != link.TargetEntityId || veto.Contains(holder.EntityId)) continue;
                    constrained.Add(holder.Fact.FactId);
                    if (RoleWindow(edgeWindow, holder.Fact) is not { } overlap) continue;
                    spans.Add(new(holder.Fact.FactId, overlap, true));
                    supported = true;
                }
                if (!supported)
                {
                    // A conflicting second edge cannot select the first holder by elimination.
                    if (!candidates.Any(r => r.EntityId == link.TargetEntityId)) ambiguous = true;
                    continue;
                }
                relevant.Add(edge);
                sources.Add(link.SourceEntityId);
                targets.Add(link.TargetEntityId);
            }
        }
        // Never restore a wider fact-only window after intersecting an edge.
        foreach (var role in assertions)
            if (!constrained.Contains(role.Fact.FactId) && RoleWindow(period, role.Fact) is { } span)
                spans.Add(new(role.Fact.FactId, span, false));
        var unique = !ambiguous && sources.Count <= 1 && targets.Count == 1 ? targets.Single() : null;
        return new RoleEvidence(objects, assertions, excluded, relevant, spans, unique);
    }

    private static TimeWindow? RoleWindow(TimeWindow period, Fact role)
    {
        if (role.OccurredOn is not { } at) return Narrow(period, role.ValidFrom, role.ValidUntil);
        var span = role.OccurredOnPrecision is DatePrecision.Year or DatePrecision.Month or DatePrecision.Day
            ? EventSpan(role) : (Start: at, End: at);
        if (span is not { } dates || dates.End < period.StartUtc || dates.Start > period.EndUtc) return null;
        return period with
        {
            StartUtc = dates.Start > period.StartUtc ? dates.Start : period.StartUtc,
            EndUtc = dates.End < period.EndUtc ? dates.End : period.EndUtc
        };
    }

    private static TimeWindow? Narrow(TimeWindow period, DateTimeOffset? from, DateTimeOffset? until)
    {
        if (until <= period.StartUtc || from > period.EndUtc) return null;
        var start = from > period.StartUtc ? from.Value : period.StartUtc;
        var end = until <= period.EndUtc ? until.Value.AddTicks(-1) : period.EndUtc;
        return start <= end ? period with { StartUtc = start, EndUtc = end } : null;
    }

    private static string RoleKey(string predicate) => string.Join(' ', Tokens(predicate)).ToUpperInvariant();

    private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static bool IsOwner(string name) => Is(name, "user") || Is(name, "owner") || Is(name, "I") || Is(name, "me");

    private static string[] Tokens(string value) =>
        value.Split([' ', '\t', '\n', '?', '.', ',', '!', '_', '-'], StringSplitOptions.RemoveEmptyEntries);

    internal static bool NamesRole(string question, string? name, string predicate)
    {
        var words = Tokens(question.Replace('’', '\''));
        var role = Tokens(predicate);
        if (role.Length is 0 or > 6) return false;
        string[] sought = [.. Tokens(name is null ? "my" : name + "'s"), .. role];
        for (var i = 0; i + sought.Length <= words.Length; i++)
            if (words.AsSpan(i, sought.Length).SequenceEqual(sought, StringComparer.OrdinalIgnoreCase)) return true;
        return false;
    }
}
