using AgentMemory.Abstractions.Domain;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jIdentityDecisionRepository
{
    // R9-RECORD: a turn keeps at most eight records; a bound far above it refuses a runaway caller.
    private const int MaxUnresolvedMentionsPerCall = 64;

    public bool SupportsUnresolvedMentions => IsEnabled;

    // FACT-END-BIND: a turn asks once for at most this many entities.
    private const int MaxRefusedNameCandidates = 32;

    public async Task<IReadOnlyList<UnresolvedMention>?> ListRefusedNameRecordsAsync(IReadOnlyCollection<string> candidateIds,
        string ownerId, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Text(ownerId);
        ArgumentNullException.ThrowIfNull(candidateIds);
        if (!IsEnabled) return null;
        var ids = candidateIds.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).Take(MaxRefusedNameCandidates).ToArray();
        if (ids.Length == 0) return [];
        return await tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(UnresolvedMentionQueries.RefusedNames, new Dictionary<string, object?>
            {
                ["ownerId"] = ownerId, ["ids"] = ids, ["origin"] = UnresolvedMention.RefusedOrigin,
                ["codes"] = new[] { "gated_different", "gated_unsure" },
            }).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return (IReadOnlyList<UnresolvedMention>?)rows.Select(row => new UnresolvedMention
            {
                Id = row["id"].As<string>(), OwnerId = ownerId, Said = row["said"].As<string>() ?? "",
                SaidCanonical = row["saidCanonical"].As<string>() ?? "", Origin = row["origin"].As<string>(),
                RefusalCode = row["refusal"].As<string>(), CandidateIds = row["candidateIds"].As<List<string>>(),
            }).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> SaveUnresolvedMentionsAsync(IReadOnlyList<UnresolvedMention> mentions, string ownerId,
        CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Text(ownerId);
        ArgumentNullException.ThrowIfNull(mentions);
        if (mentions.Count == 0) return 0;
        if (mentions.Count > MaxUnresolvedMentionsPerCall) throw new ArgumentException("Too many unresolved-mention records for one turn.", nameof(mentions));
        foreach (var mention in mentions)
        {
            Text(mention.Id); Text(mention.Said);
            if (!string.Equals(mention.OwnerId, ownerId, StringComparison.Ordinal))
                throw new ArgumentException("An unresolved-mention record belongs to another owner.", nameof(mentions));
        }
        var rows = mentions.Select(mention => (object)new Dictionary<string, object?>
        {
            ["id"] = mention.Id,
            ["createdAt"] = mention.CreatedAtUtc.ToString("O"),
            ["saidAt"] = mention.SaidAtUtc?.ToString("O"),
            ["factIds"] = mention.FactIds.ToArray(),
            ["props"] = new Dictionary<string, object?>
            {
                ["said"] = mention.Said,
                ["said_canonical"] = mention.SaidCanonical,
                ["said_type"] = mention.SaidType,
                ["quote_start"] = mention.QuoteStart,
                ["quote_end"] = mention.QuoteEnd,
                ["identity_source_ids"] = mention.SourceMessageIds.ToArray(),
                ["identity_candidate_ids"] = mention.CandidateIds.ToArray(),
                ["identity_pointer_id"] = mention.PointerId,
                ["origin"] = mention.Origin,
                ["refusal_code"] = mention.RefusalCode,
            },
        }).ToArray();
        return await tx.WriteAsync(async runner =>
        {
            var cursor = await runner.RunAsync(UnresolvedMentionQueries.Save,
                new Dictionary<string, object?> { ["rows"] = rows, ["ownerId"] = ownerId }).ConfigureAwait(false);
            var written = (await cursor.SingleAsync().ConfigureAwait(false))["written"].As<long>();
            cancellationToken.ThrowIfCancellationRequested();
            return (int)written;
        }, cancellationToken).ConfigureAwait(false);
    }
}
