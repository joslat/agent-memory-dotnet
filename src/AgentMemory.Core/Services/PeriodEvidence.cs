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

    internal static IReadOnlyList<Fact> Expand(
        string question, TimeWindow period, IReadOnlyList<Fact> seeds, IReadOnlyList<PeriodIdentityFact> rows,
        int peopleLimit, int eventLimit, int identityLimit)
    {
        if (rows.Count is 0 or >= PageSize || question.Length > 2048) return seeds;
        var result = seeds.ToList();
        var seen = seeds.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
        var veto = rows.Where(r => r.Pending).Select(r => r.EntityId).ToHashSet(StringComparer.Ordinal);
        var eligible = rows.Where(r => !veto.Contains(r.EntityId)).ToArray();
        var seedIds = seeds.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);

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

        if (peopleLimit > 0)
        {
            var persons = rows.Where(r => Is(r.Kind, "PERSON")).GroupBy(r => r.EntityId, StringComparer.Ordinal)
                .Select(g => new PersonMentions.Person(g.Key,
                    g.SelectMany(r => r.Names).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())).ToArray();
            var named = PersonMentions.Candidates(question, persons).Where(id => !veto.Contains(id)).Take(3)
                .ToHashSet(StringComparer.Ordinal);
            var people = eligible.Where(r => Is(r.Kind, "PERSON")).ToArray();
            var subjects = people.Where(r => r.Role == IdentityFactRole.Subject && named.Contains(r.EntityId))
                .Select(r => r.Fact.FactId).ToHashSet(StringComparer.Ordinal);

            // A role is asserted by the predicate of a fact with a bound object.
            // A named source needs its own binding to the subject of that very fact.
            var links = people.Where(r => r.Role == IdentityFactRole.Object &&
                (subjects.Contains(r.Fact.FactId) && NamesRole(question, r.Fact.Subject, r.Fact.Predicate)
                    || IsOwner(r.Fact.Subject) && NamesRole(question, null, r.Fact.Predicate))).ToArray();
            var before = result.Count;
            Add(links, peopleLimit);
            var targets = links.Select(r => r.EntityId).Distinct(StringComparer.Ordinal).Take(2).ToArray();
            if (targets.Length == 1)
            {
                var details = people.Where(r => r.EntityId == targets[0] && r.Role == IdentityFactRole.Subject
                    && links.Any(link => Coexisted(link.Fact, r.Fact, period)));
                Add(details, peopleLimit - (result.Count - before));
            }
            Add(people.Where(r => named.Contains(r.EntityId)), peopleLimit - (result.Count - before));
        }

        if (identityLimit > 0)
        {
            var ids = eligible.Where(r => seedIds.Contains(r.Fact.FactId)).Select(r => r.EntityId)
                .ToHashSet(StringComparer.Ordinal);
            Add(eligible.Where(r => ids.Contains(r.EntityId)), identityLimit);
        }
        return result;
    }

    internal static (IReadOnlyList<Fact> Facts, IReadOnlyList<RecalledRelationship> Links) Follow(
        string question, TimeWindow period, IReadOnlyList<Fact> facts, IReadOnlyList<PeriodIdentityFact> rows,
        IReadOnlyList<RecalledRelationship> edges, int detailLimit, int linkLimit,
        IReadOnlyList<PeriodIdentityFact>? history = null)
    {
        history ??= rows;
        if (edges.Count is 0 or >= PageSize || history.Count >= PageSize || question.Length > 2048) return (facts, []);
        var relevant = new List<RecalledRelationship>();
        var overlaps = new List<(DateTimeOffset? From, DateTimeOffset? Until)>();
        foreach (var edge in edges)
        {
            var link = edge.Relationship;
            if (link.ValidFrom > period.EndUtc || link.ValidUntil <= period.StartUtc ||
                !NamesRole(question, IsOwner(edge.SourceName) ? null : edge.SourceName, link.RelationshipType)) continue;
            if (history.Any(r => r.Pending && (r.EntityId == link.SourceEntityId || r.EntityId == link.TargetEntityId)))
                continue;

            // Prefer a dated assertion over a bare observation with no validity start.
            // Even a filing entirely outside this period can disprove an undated edge.
            var sourceFacts = history.Where(r => !r.Pending && r.Role == IdentityFactRole.Subject
                && r.EntityId == link.SourceEntityId && Is(r.Fact.Predicate, link.RelationshipType))
                .Select(r => r.Fact.FactId).ToHashSet(StringComparer.Ordinal);
            var holders = history.Where(r => r.Role == IdentityFactRole.Object && sourceFacts.Contains(r.Fact.FactId)).ToArray();
            var before = overlaps.Count;
            if (holders.Length == 0) overlaps.Add((link.ValidFrom, link.ValidUntil));
            foreach (var holder in holders.Where(r => !r.Pending && r.EntityId == link.TargetEntityId && rows.Contains(r)))
            {
                var start = link.ValidFrom is null || holder.Fact.ValidFrom > link.ValidFrom
                    ? holder.Fact.ValidFrom : link.ValidFrom;
                var end = link.ValidUntil is null || holder.Fact.ValidUntil < link.ValidUntil
                    ? holder.Fact.ValidUntil : link.ValidUntil;
                if (start >= end) continue;
                overlaps.Add((start, end));
            }
            if (overlaps.Count > before) relevant.Add(edge);
        }
        var shown = relevant.Take(linkLimit).ToArray();
        if (detailLimit <= 0 || relevant.Count == 0) return (facts, shown);
        var first = relevant[0].Relationship;
        if (relevant.Any(edge => edge.Relationship.SourceEntityId != first.SourceEntityId
            || edge.Relationship.TargetEntityId != first.TargetEntityId)) return (facts, shown);

        var result = facts.ToList();
        var seen = facts.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
        foreach (var row in rows.Where(r => !r.Pending && r.Role == IdentityFactRole.Subject
                     && r.EntityId == first.TargetEntityId).OrderByDescending(r => r.Fact.Confidence)
                     .ThenBy(r => r.Fact.FactId, StringComparer.Ordinal))
        {
            if (seen.Contains(row.Fact.FactId)) continue;
            if (!overlaps.Any(span => Coexisted(span.From, span.Until, row.Fact, period)))
                continue;
            seen.Add(row.Fact.FactId);
            result.Add(row.Fact);
            if (--detailLimit == 0) break;
        }
        return (result, shown);
    }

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

    private static bool Coexisted(Fact link, Fact detail, TimeWindow period) =>
        Coexisted(link.ValidFrom, link.ValidUntil, detail, period);

    private static bool Coexisted(DateTimeOffset? startAt, DateTimeOffset? endAt, Fact detail, TimeWindow period)
    {
        if (endAt <= period.StartUtc || startAt > period.EndUtc) return false;
        var start = startAt is { } from && from > period.StartUtc ? from : period.StartUtc;
        var end = endAt is { } until && until <= period.EndUtc ? until.AddTicks(-1) : period.EndUtc;
        return start <= end && MemoryContextAssembler.OverlapsPeriod(detail, period with { StartUtc = start, EndUtc = end });
    }
}
