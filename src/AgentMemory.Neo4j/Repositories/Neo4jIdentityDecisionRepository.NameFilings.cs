using AgentMemory.Abstractions.Domain;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jIdentityDecisionRepository
{
    // AREAS-P1-FILE: a turn files at most a few hundred facts; a bound far above it refuses a runaway caller.
    private const int MaxNameFilingsPerCall = 4096;

    public async Task<int> SaveNameFilingsAsync(IReadOnlyList<IdentityNameFiling> filings, string? ownerId,
        CancellationToken cancellationToken = default)
    {
        Check(cancellationToken);
        ArgumentNullException.ThrowIfNull(filings);
        if (filings.Count == 0) return 0;
        if (filings.Count > MaxNameFilingsPerCall) throw new ArgumentException("Too many name filings for one turn.", nameof(filings));
        foreach (var filing in filings) { Text(filing.FactId); Text(filing.DecisionId); }
        var rows = filings.Select(filing => (object)new Dictionary<string, object?>
        {
            ["factId"] = filing.FactId,
            ["decisionId"] = filing.DecisionId,
        }).ToArray();
        return await tx.WriteAsync(async runner =>
        {
            var cursor = await runner.RunAsync(NameFilingQueries.Save,
                new Dictionary<string, object?> { ["rows"] = rows, ["ownerId"] = ownerId }).ConfigureAwait(false);
            var written = (await cursor.SingleAsync().ConfigureAwait(false))["written"].As<long>();
            cancellationToken.ThrowIfCancellationRequested();
            return (int)written;
        }, cancellationToken).ConfigureAwait(false);
    }
}
