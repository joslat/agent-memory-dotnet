using AgentMemory.Neo4j.Infrastructure;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

/// <summary>How an owner-scoped entity or preference vector search runs (G-14 extended).</summary>
internal enum OwnerFirstSearchPlan
{
    /// <summary>The global index, filtered afterwards (a large owner, or owner-first off).</summary>
    Index,

    /// <summary>An exact scan of the owner's rows (and the shared ones, when included): nothing to crowd.</summary>
    Scan,

    /// <summary>Shared included but large: the owner's rows scanned exactly, merged with the index (for shared).</summary>
    ScanOwnerPlusIndex,
}

/// <summary>
/// <c>MemoryOptions.OwnerFirstEntityAndPreferenceSearch</c>: the plan choice of <c>Neo4jFactRepository.PlanOwnerFirstAsync</c>
/// for another label. An owner holding at most the threshold of rows is scanned exactly; shared rows ride along in the
/// scan only while the shared corpus is small too, otherwise they come from the index and the two are merged. Counts are
/// capped at threshold + 1 and cached briefly (<see cref="OwnerRowCounts"/>), except with exact vector scores, which
/// follow a fresh count so two equal stores take the same path.
/// </summary>
internal sealed class OwnerFirstPlanner
{
    private readonly INeo4jTransactionRunner _tx;
    private readonly int _threshold;
    private readonly OwnerRowCounts? _counts;
    private readonly bool _exactVectorScores;
    private readonly string _label;
    private readonly string _ownerCountCypher;
    private readonly string _sharedCountCypher;

    public OwnerFirstPlanner(
        INeo4jTransactionRunner tx, string label, string ownerCountCypher, string sharedCountCypher,
        int threshold, OwnerRowCounts? counts, bool exactVectorScores)
    {
        _tx = tx;
        _label = label;
        _ownerCountCypher = ownerCountCypher;
        _sharedCountCypher = sharedCountCypher;
        _threshold = threshold;
        _counts = counts;
        _exactVectorScores = exactVectorScores;
    }

    /// <summary>The plan for <paramref name="ownerId"/>, counting through the store.</summary>
    public Task<OwnerFirstSearchPlan> PlanAsync(string ownerId, bool includeShared, CancellationToken cancellationToken) =>
        DecideAsync(
            ownerId, includeShared, _threshold,
            () => CountCappedAsync(_ownerCountCypher, $"{_label}|owner|{ownerId}", ownerId, cancellationToken),
            () => CountCappedAsync(_sharedCountCypher, $"{_label}|shared", null, cancellationToken));

    /// <summary>The decision itself, with the two counts supplied: testable without a database.</summary>
    internal static async Task<OwnerFirstSearchPlan> DecideAsync(
        string ownerId, bool includeShared, int threshold, Func<Task<int>> ownerCount, Func<Task<int>> sharedCount)
    {
        // An owner literally named like the shared key would read shared rows as its own on the scan path.
        if (threshold <= 0 || ownerId == Neo4jFactRepository.OwnerKeyShared) return OwnerFirstSearchPlan.Index;
        if (await ownerCount().ConfigureAwait(false) > threshold) return OwnerFirstSearchPlan.Index;
        if (!includeShared) return OwnerFirstSearchPlan.Scan;
        return await sharedCount().ConfigureAwait(false) <= threshold
            ? OwnerFirstSearchPlan.Scan
            : OwnerFirstSearchPlan.ScanOwnerPlusIndex;
    }

    private async Task<int> CountCappedAsync(string cypher, string key, string? ownerId, CancellationToken cancellationToken)
    {
        async Task<int> CountAsync() =>
            await _tx.ReadAsync(async runner =>
            {
                var cursor = await runner.RunAsync(cypher, new Dictionary<string, object?>
                {
                    ["ownerId"] = ownerId,
                    // Counted only up to one past the threshold; int.MaxValue must not wrap.
                    ["cap"] = (long)_threshold + 1,
                }).ConfigureAwait(false);
                var record = await cursor.SingleAsync().ConfigureAwait(false);
                return record["n"].As<int>();
            }, cancellationToken).ConfigureAwait(false);
        // As on the fact path (DRT-PAUSE, R9-EXACT-VECTOR-SCORES): a background refresh only outside a write unit, and a
        // fresh count, never the cached one, with exact scores.
        return _counts is null || _exactVectorScores
            ? await CountAsync().ConfigureAwait(false)
            : await _counts.GetAsync(key, CountAsync,
                refreshInBackground: _tx.InWriteUnit == false && !OwnerRowCounts.CountInLine).ConfigureAwait(false);
    }
}
