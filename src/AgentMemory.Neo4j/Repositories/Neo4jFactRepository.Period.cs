using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jFactRepository : IPeriodFactRepository
{
    public async Task<IReadOnlyList<(Fact Fact, double Score)>> SearchPeriodAsync(
        float[] embedding, DateTimeOffset start, DateTimeOffset end, DateTimeOffset knownAt,
        int limit, double minScore, MemoryScope? scope, CancellationToken cancellationToken = default,
        DerivedFactMode derivedMode = DerivedFactMode.Include)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (embedding is not { Length: > 0 } || limit == 0) return [];

        var parameters = PeriodParameters(start, end, knownAt, limit, scope);
        parameters["embedding"] = embedding.ToList();
        parameters["minScore"] = minScore;
        Task<List<(Fact, double)>> QueryAsync(int topK, CancellationToken token) => _tx.ReadSingleAsync(async runner =>
        {
            var query = PeriodFactQueries.Search(topK, _exactVectorScores, derivedMode);
            var cursor = await runner.RunAsync(query, parameters).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return rows.Select(row => (MapPeriodFact(row["f"].As<INode>(), knownAt), row["score"].As<double>())).ToList();
        }, token);

        // Even global searches filter dates after the index chooses its neighbours.
        // Widen once on a short page, keeping the best hits from both bounded probes.
        var initial = Math.Min(OwnerVectorOverFetch.MaxTopK, OwnerVectorOverFetch.InitialTopK(limit, hasOwner: true));
        var hits = await QueryAsync(initial, cancellationToken).ConfigureAwait(false);
        var wider = OwnerVectorOverFetch.EscalatedTopK(initial);
        if (hits.Count >= limit || wider <= initial) return hits;
        var additional = await QueryAsync(wider, cancellationToken).ConfigureAwait(false);
        return MergeByScore(hits, additional, limit);
    }

    public async Task<IReadOnlyList<Fact>> ExpandPeriodAsync(
        IReadOnlyList<string> predicates, IReadOnlyList<string> priority,
        DateTimeOffset start, DateTimeOffset end, DateTimeOffset knownAt, int limit,
        MemoryScope? scope, CancellationToken cancellationToken = default,
        DerivedFactMode derivedMode = DerivedFactMode.Include)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (predicates.Count == 0 || limit == 0) return [];

        var parameters = PeriodParameters(start, end, knownAt, limit, scope);
        parameters["predicateKeys"] = predicates.ToArray();
        parameters["priorityKeys"] = priority.ToArray();

        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(PeriodFactQueries.Expand(derivedMode), parameters).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return rows.Select(row => MapPeriodFact(row["f"].As<INode>(), knownAt)).ToArray();
        }, cancellationToken).ConfigureAwait(false);
    }

    private static Dictionary<string, object?> PeriodParameters(
        DateTimeOffset start, DateTimeOffset end, DateTimeOffset knownAt, int limit, MemoryScope? scope)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(end, start);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        return new()
        {
            ["start"] = start.UtcDateTime.ToString("O"),
            ["end"] = end.UtcDateTime.ToString("O"),
            ["knownAt"] = knownAt.UtcDateTime.ToString("O"),
            ["limit"] = limit,
            ["ownerId"] = scope?.OwnerId,
            ["includeShared"] = scope?.IncludeShared ?? true
        };
    }

    // A closure learned later must also stay out of any dates shown to the caller.
    private static Fact MapPeriodFact(INode node, DateTimeOffset knownAt)
    {
        var fact = MapToFact(node, ReadEmbedding(node));
        if (fact.ValidFrom is null && node.Properties.TryGetValue("valid_from_inferred", out var inferred))
            fact = fact with { ValidFrom = Neo4jDateTimeHelper.ReadNullableDateTimeOffset(inferred) };
        if (node.Properties.TryGetValue("valid_until_recorded_at", out var recorded)
            && Neo4jDateTimeHelper.ReadNullableDateTimeOffset(recorded) > knownAt)
            fact = fact with { ValidUntil = null, ValidUntilPrecision = DatePrecision.Unspecified };
        if (fact.InvalidatedAtUtc > knownAt)
            fact = fact with { InvalidatedAtUtc = null, InvalidatedReason = null };
        return fact;
    }
}
