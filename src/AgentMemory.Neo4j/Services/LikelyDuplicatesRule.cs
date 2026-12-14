using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Resolution;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Services;

/// <summary>
/// RM-311, the duplicate entity counter, as an integrity warning: the owner's (or the store's) live entities read once,
/// paired by <see cref="LikelyDuplicates"/> per owner and type, leaving out the pairs an open identity proposal holds.
/// Pairs, not verdicts: a store with likely duplicates is not inconsistent, so it never fails the check.
/// </summary>
internal static class LikelyDuplicatesRule
{
    internal const string Id = "identity.likely-duplicates";

    internal const string Description =
        "Two live entities of one owner and type that are probably one thing (the same name once folded, an alias, a one-word "
        + "name that is a word of the other's, or nearly the same spelling), counted as pairs; pairs an open identity "
        + "proposal holds are left out (the review queue counts them)";

    /// <summary>Every live, named entity in scope: what the counter pairs.</summary>
    internal const string LiveEntityNames = @"
            MATCH (e:Entity)
            WHERE ($ownerId IS NULL OR e.owner_id = $ownerId) AND e.merged_into IS NULL AND e.invalidated_at IS NULL
              AND e.name IS NOT NULL
            RETURN e.id AS id, e.owner_id AS ownerId, coalesce(e.type, '') AS type, e.name AS name,
                   coalesce(e.aliases, []) AS aliases";

    /// <summary>The pairs an open proposal holds: a pending decision's own observation and each entity it proposes.</summary>
    internal const string HeldPairs = @"
            MATCH (d:IdentityDecision)-[:POSSIBLE_SAME_AS]->(t:Entity)
            WHERE ($ownerId IS NULL OR d.owner_id = $ownerId) AND d.identity_observation_key IS NOT NULL
            MATCH (o:Entity {identity_observation_key: d.identity_observation_key})
            WHERE coalesce(o.owner_id, '') = coalesce(d.owner_id, '')
            RETURN o.id AS a, t.id AS b";

    internal static async Task<MemoryIntegrityRule> CheckAsync(IAsyncQueryRunner runner, string? ownerId)
    {
        var parameters = new Dictionary<string, object?> { ["ownerId"] = ownerId };
        var rows = await (await runner.RunAsync(LiveEntityNames, parameters).ConfigureAwait(false)).ToListAsync().ConfigureAwait(false);
        var held = await (await runner.RunAsync(HeldPairs, parameters).ConfigureAwait(false)).ToListAsync().ConfigureAwait(false);
        var pairs = LikelyDuplicates.Find(
            rows.Select(r => new LikelyDuplicates.Row(r["id"].As<string>(), r["ownerId"].As<string?>(), r["type"].As<string>(),
                r["name"].As<string>(), r["aliases"].As<List<object>>().Select(a => a?.ToString() ?? "").ToList())),
            held.Select(r => (r["a"].As<string>(), r["b"].As<string>())));
        return new MemoryIntegrityRule
        {
            Id = Id,
            Description = Description,
            Severity = MemoryIntegrityRule.Warning,
            Violations = pairs.Count,
            Examples = [.. pairs.Take(5).Select(p => $"{p.FirstId} ~ {p.SecondId} ({p.Reason})")],
        };
    }
}
