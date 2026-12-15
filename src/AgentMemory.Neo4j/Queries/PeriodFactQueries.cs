using AgentMemory.Abstractions.Options;
using AgentMemory.Neo4j.Infrastructure;

namespace AgentMemory.Neo4j.Queries;

internal static class PeriodFactQueries
{
    // A partial event date denotes its calendar interval in the stored timezone. An exact
    // timestamp, including legacy data with no precision, denotes just that instant.
    private static string CalendarOverlap(string unit, string span) => $"""
        datetime.truncate('{unit}', f.occurred_on) <= datetime($end)
            AND datetime.truncate('{unit}', f.occurred_on) + duration('{span}') > datetime($start)
        """;

    // Keep both clocks and scope identical for the two sources of period evidence.
    internal static readonly string Visible = $"""
        ($ownerId IS NULL OR f.owner_id = $ownerId OR ($includeShared AND f.owner_id IS NULL))
        AND {TemporalQueries.FactBelievedAsOf("f", "$knownAt")}
        AND CASE
            WHEN f.occurred_on IS NULL THEN
                (coalesce(f.valid_from, f.valid_from_inferred) IS NULL
                    OR coalesce(f.valid_from, f.valid_from_inferred) <= datetime($end))
                AND (f.valid_until IS NULL OR f.valid_until > datetime($start)
                    OR f.valid_until_recorded_at > datetime($knownAt))
            WHEN f.occurred_on_precision = 'year' THEN {CalendarOverlap("year", "P1Y")}
            WHEN f.occurred_on_precision = 'month' THEN {CalendarOverlap("month", "P1M")}
            WHEN f.occurred_on_precision = 'day' THEN {CalendarOverlap("day", "P1D")}
            ELSE f.occurred_on >= datetime($start) AND f.occurred_on <= datetime($end)
        END
        """;

    private static string Filter(DerivedFactMode mode) => mode switch
    {
        DerivedFactMode.Include => Visible,
        DerivedFactMode.Exclude => Visible + " AND f.derivation_key IS NULL",
        DerivedFactMode.Only => Visible + " AND f.derivation_key IS NOT NULL",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    internal static string Search(int topK, bool exactScore, DerivedFactMode mode) =>
        new CypherBuilder()
            .WithVectorSearch("fact_embedding_idx", "$embedding", "node", topK)
            .WithExactScore("node", "$embedding", exactScore)
            .With("node AS f, score")
            .Where("score >= $minScore")
            .And(Filter(mode))
            .Return("f, score")
            .OrderBy("score DESC, f.id")
            .Limit("$limit")
            .Build();

    // Migration 0008 provides the single-property index even for shared and global reads.
    internal static string Expand(DerivedFactMode mode) => $"""
        MATCH (f:Fact)
        USING INDEX f:Fact(predicate_key)
        WHERE f.predicate_key IN $predicateKeys AND {Filter(mode)}
        RETURN f
        ORDER BY CASE WHEN f.predicate_key IN $priorityKeys THEN 0 ELSE 1 END,
            f.confidence DESC, toLower(f.subject), toLower(f.predicate), toLower(f.object), f.id
        LIMIT $limit
        """;
}
