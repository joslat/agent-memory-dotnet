using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jIdentityDecisionRepository
{
    // Held-record pass: one run asks for the candidates of at most 40 records of five, so a bound well above it refuses a runaway caller.
    private const int MaxHeldRecordEntities = 512;

    public bool SupportsHeldRecordPass => IsEnabled;

    public async Task<IReadOnlyList<UnresolvedMention>> ListSessionUnresolvedMentionsAsync(string ownerId, string sessionId,
        CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Text(ownerId); Text(sessionId);
        if (!IsEnabled) return [];
        return await tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(UnresolvedMentionQueries.ListForSession,
                new Dictionary<string, object?> { ["ownerId"] = ownerId, ["sessionId"] = sessionId }).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return (IReadOnlyList<UnresolvedMention>)rows.Select(row => new UnresolvedMention
            {
                Id = row["id"].As<string>(), OwnerId = ownerId, Said = row["said"].As<string>() ?? "",
                SaidCanonical = row["saidCanonical"].As<string>() ?? "", SaidType = row["saidType"].As<string?>(),
                QuoteStart = (int)row["quoteStart"].As<long>(), QuoteEnd = (int)row["quoteEnd"].As<long>(),
                SaidAtUtc = Neo4jDateTimeHelper.ReadNullableDateTimeOffset(row["saidAt"]),
                CreatedAtUtc = Neo4jDateTimeHelper.ReadDateTimeOffset(row["createdAt"]),
                SourceMessageIds = row["sourceIds"].As<List<string>>(), CandidateIds = row["candidateIds"].As<List<string>>(),
                PointerId = row["pointerId"].As<string?>(), Origin = row["origin"].As<string>(), RefusalCode = row["refusal"].As<string?>(),
                FactIds = row["factIds"].As<List<string>>().Order(StringComparer.Ordinal).ToList(),
            }).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OwnerMessageText>> ListOwnerMessagesAsync(string ownerId, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Text(ownerId);
        if (!IsEnabled) return [];
        return await tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(UnresolvedMentionQueries.OwnerMessages, new Dictionary<string, object?> { ["ownerId"] = ownerId }).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return (IReadOnlyList<OwnerMessageText>)rows.Select(row => new OwnerMessageText(row["id"].As<string>(), row["sessionId"].As<string>(),
                row["text"].As<string>(), Neo4jDateTimeHelper.ReadDateTimeOffset(row["at"]))).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetEntityEvidenceMessageIdsAsync(
        IReadOnlyCollection<string> entityIds, string ownerId, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Text(ownerId);
        ArgumentNullException.ThrowIfNull(entityIds);
        var ids = entityIds.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToArray();
        if (!IsEnabled || ids.Length == 0) return new Dictionary<string, IReadOnlyList<string>>();
        if (ids.Length > MaxHeldRecordEntities) throw new ArgumentException("Too many entities for one evidence read.", nameof(entityIds));
        return await tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(UnresolvedMentionQueries.EntityEvidence,
                new Dictionary<string, object?> { ["ownerId"] = ownerId, ["ids"] = ids }).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            var found = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                var set = new HashSet<string>(StringComparer.Ordinal);
                set.UnionWith(row["linked"].As<List<string>>());
                set.UnionWith(row["own"].As<List<string>>());
                foreach (var list in row["bindingSources"].As<List<object>>()) if (list is IEnumerable<object> items) set.UnionWith(items.OfType<string>());
                foreach (var list in row["factSources"].As<List<object>>()) if (list is IEnumerable<object> items) set.UnionWith(items.OfType<string>());
                found[row["id"].As<string>()] = set;
            }
            if (found.Count > 0)
            {
                var decided = await runner.RunAsync(UnresolvedMentionQueries.DecisionsNaming,
                    new Dictionary<string, object?> { ["ownerScope"] = Scope(ownerId), ["ids"] = found.Keys.ToArray() }).ConfigureAwait(false);
                foreach (var record in await decided.ToListAsync().ConfigureAwait(false))
                {
                    var decision = IdentityDecisionPayload.Decode(record["recordJson"].As<string>());
                    if (decision.Status == IdentityDecisionKind.Confirmed && decision.ConfirmedEntityId is { } target &&
                        found.TryGetValue(target, out var messages) && decision.Observation.OwnerId == ownerId)
                        messages.UnionWith(decision.Observation.SourceMessageIds);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            return (IReadOnlyDictionary<string, IReadOnlyList<string>>)found.ToDictionary(pair => pair.Key,
                pair => (IReadOnlyList<string>)pair.Value.Order(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        }, cancellationToken).ConfigureAwait(false);
    }
}
