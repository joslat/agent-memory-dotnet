using Microsoft.Extensions.Options;
using AgentMemory.Core.Stubs;
using AgentMemory.Abstractions.Services;
using Microsoft.Extensions.Logging;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;
using static AgentMemory.Neo4j.Repositories.Neo4jRecordMapper;

namespace AgentMemory.Neo4j.Repositories;

internal sealed class Neo4jRelationshipRepository : IRelationshipRepository, IBatchMemoryRepository<Relationship>
{
    /// <summary>
    /// G1 (40.45): every time this repository stamps or compares comes from here, so a host (or a replay) that sets the
    /// clock sets all of it. Without DI, the system clock.
    /// </summary>
    private readonly TimeProvider _clock;
    private readonly bool _identityRelationships;
    private readonly INeo4jTransactionRunner _tx;
    private readonly ILogger<Neo4jRelationshipRepository> _logger;

    public Neo4jRelationshipRepository(INeo4jTransactionRunner tx, ILogger<Neo4jRelationshipRepository> logger, TimeProvider? clock = null,
        IOptions<IdentityResolutionOptions>? identity = null, IOptions<Neo4jOptions>? neo4j = null,
        AgentMemory.Core.Resolution.IdentityActivation? activation = null)
    {
        _tx = tx;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
        // ILC-25: the host's one decision when there is one (DI); otherwise an explicit switch.
        _identityRelationships = activation?.Active ?? identity?.Value.Enabled == true;
        if (_identityRelationships && neo4j?.Value.Extensions.Contains("identity-evidence") != true)
            throw new InvalidOperationException("Identity relationship reads require the explicitly enabled identity-evidence schema.");
    }

    public async Task<Relationship> UpsertAsync(Relationship relationship, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Upserting relationship {Id} ({Source}→{Target})",
            relationship.RelationshipId, relationship.SourceEntityId, relationship.TargetEntityId);

        return await _tx.WriteAsync(async runner =>
        {
            var parameters = new Dictionary<string, object?>
            {
                ["id"] = relationship.RelationshipId,
                ["sourceEntityId"] = relationship.SourceEntityId,
                ["targetEntityId"] = relationship.TargetEntityId,
                ["relationType"] = relationship.RelationshipType,
                ["ownerId"] = (object?)relationship.OwnerId,
                ["confidence"] = relationship.Confidence,
                ["description"] = (object?)relationship.Description,
                ["validFrom"] = (object?)(relationship.ValidFrom?.ToString("O")),
                ["validUntil"] = (object?)(relationship.ValidUntil?.ToString("O")),
                ["attributes"] = SerializeMetadata(relationship.Attributes),
                ["sourceMessageIds"] = relationship.SourceMessageIds.ToList(),
                ["createdAt"] = relationship.CreatedAtUtc.ToString("O"),
                ["updatedAt"] = _clock.GetUtcNow().ToString("O"),
                ["metadata"] = SerializeMetadata(relationship.Metadata)
            };

            var cursor = await runner.RunAsync(RelationshipQueries.Upsert, parameters).ConfigureAwait(false);
            var record = await cursor.SingleAsync().ConfigureAwait(false);
            return MapToRelationship(record["r"].As<IRelationship>());
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Relationship>> UpsertBatchAsync(
        IReadOnlyList<Relationship> relationships,
        CancellationToken cancellationToken = default)
    {
        if (relationships.Count == 0) return Array.Empty<Relationship>();

        _logger.LogDebug("Batch upserting {Count} relationships", relationships.Count);
        var updatedAt = _clock.GetUtcNow().ToString("O");
        var items = relationships.Select(relationship => new Dictionary<string, object?>
        {
            ["id"] = relationship.RelationshipId,
            ["source_entity_id"] = relationship.SourceEntityId,
            ["target_entity_id"] = relationship.TargetEntityId,
            ["relation_type"] = relationship.RelationshipType,
            ["owner_id"] = relationship.OwnerId,
            ["confidence"] = relationship.Confidence,
            ["description"] = relationship.Description,
            ["valid_from"] = relationship.ValidFrom?.ToString("O"),
            ["valid_until"] = relationship.ValidUntil?.ToString("O"),
            ["attributes"] = SerializeMetadata(relationship.Attributes),
            ["source_message_ids"] = relationship.SourceMessageIds.ToList(),
            ["created_at"] = relationship.CreatedAtUtc.ToString("O"),
            ["updated_at"] = updatedAt,
            ["metadata"] = SerializeMetadata(relationship.Metadata)
        }).ToList();

        return await _tx.WriteAsync(async runner =>
        {
            var cursor = await runner.RunAsync(RelationshipQueries.UpsertBatch, new { items }).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return records.Select(record => MapToRelationship(record["r"].As<IRelationship>())).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }
    public async Task<Relationship?> GetByIdAsync(string relationshipId, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Getting relationship {Id}", relationshipId);

        return await _tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(_identityRelationships ? IdentityRelationshipReadQueries.GetById() : RelationshipQueries.GetById, new { id = relationshipId }).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            if (records.Count == 0) return null;
            if (_identityRelationships && records.Count != 1)
                throw new InvalidOperationException("The relationship ID is ambiguous across stored observations/ordinary edges.");
            return MapRelationshipValue(records[0]["r"]);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Relationship>> GetByEntityAsync(
        string entityId, MemoryScope? scope = null, CancellationToken cancellationToken = default)
    {
        bool hasOwner = scope?.HasOwnerFilter == true;
        bool includeShared = scope?.IncludeShared ?? true;
        _logger.LogDebug("Getting relationships for entity {EntityId}, owner={Owner}", entityId, scope?.OwnerId);

        var cypher = _identityRelationships ? IdentityRelationshipReadQueries.GetByEntity(hasOwner, includeShared) : RelationshipQueries.GetByEntity(hasOwner, includeShared);
        var parameters = new Dictionary<string, object?> { ["entityId"] = entityId };
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        return await _tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return records.Select(r => MapRelationshipValue(r["r"])).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<RecalledRelationship>> GetLiveAmongAsync(
        IReadOnlyList<string> entityIds, int limit, DateTimeOffset now, MemoryScope? scope = null,
        CancellationToken cancellationToken = default) =>
        GetLiveAroundAsync(entityIds, [], limit, now, scope, cancellationToken);

    public async Task<IReadOnlyList<RecalledRelationship>> GetLiveAroundAsync(
        IReadOnlyList<string> entityIds, IReadOnlyList<string> names, int limit, DateTimeOffset now, MemoryScope? scope = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entityIds);
        ArgumentNullException.ThrowIfNull(names);
        var lowered = names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal).ToList();
        if ((entityIds.Count == 0 && lowered.Count == 0) || limit <= 0) return Array.Empty<RecalledRelationship>();
        bool hasOwner = scope?.HasOwnerFilter == true;
        bool includeShared = scope?.IncludeShared ?? true;

        var cypher = _identityRelationships ? IdentityRelationshipReadQueries.GetLiveAround(hasOwner, includeShared) : RelationshipQueries.GetLiveAmong(hasOwner, includeShared);
        var parameters = new Dictionary<string, object?>
        {
            ["entityIds"] = entityIds.ToList(),
            ["names"] = lowered,
            ["limit"] = limit,
            ["now"] = now.ToString("O"),
        };
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return (IReadOnlyList<RecalledRelationship>)records.Select(r => new RecalledRelationship
            {
                Relationship = MapRelationshipValue(r["r"]),
                SourceName = r["sourceName"].As<string>() ?? string.Empty,
                TargetName = r["targetName"].As<string>() ?? string.Empty,
            }).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<RecalledRelationship>> GetLiveOfOwnerAsync(
        int limit, DateTimeOffset now, MemoryScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (limit <= 0 || scope.HasOwnerFilter != true || string.IsNullOrWhiteSpace(scope.OwnerId)) return Array.Empty<RecalledRelationship>();
        var cypher = _identityRelationships ? IdentityRelationshipReadQueries.GetLiveOfOwner() : RelationshipQueries.GetLiveOfOwner();
        var parameters = new Dictionary<string, object?>
        {
            ["limit"] = limit,
            ["now"] = now.ToString("O"),
            ["ownerId"] = scope.OwnerId,
        };
        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            var linked = records.Select(r => new RecalledRelationship
            {
                Relationship = MapRelationshipValue(r["r"]),
                SourceName = r["sourceName"].As<string>() ?? string.Empty,
                TargetName = r["targetName"].As<string>() ?? string.Empty,
            }).ToList();
            if (!_identityRelationships) return (IReadOnlyList<RecalledRelationship>)linked;
            // A connection's ends are linked only to the decisions of its own turn, so one naming a person met earlier
            // stays an unlinked observation: offered with the names the writer gave and no entity ids.
            cursor = await runner.RunAsync(IdentityRelationshipReadQueries.GetLiveObservationsOfOwner, parameters).ConfigureAwait(false);
            var observations = await cursor.ToListAsync().ConfigureAwait(false);
            var ids = linked.Select(r => r.Relationship.RelationshipId).ToHashSet(StringComparer.Ordinal);
            foreach (var row in observations)
            {
                var relationship = MapRelationshipValue(row["r"]);
                if (!ids.Add(relationship.RelationshipId)) continue;
                var original = IdentityRelationshipPayload.Decode(row["recordJson"].As<string>());
                if (original.ObservationId != relationship.RelationshipId || original.OwnerId != scope.OwnerId) continue;
                linked.Add(new RecalledRelationship
                {
                    Relationship = relationship,
                    SourceName = original.Observation.SourceEntity,
                    TargetName = original.Observation.TargetEntity,
                });
            }
            return (IReadOnlyList<RecalledRelationship>)linked
                .OrderByDescending(r => r.Relationship.CreatedAtUtc).ThenBy(r => r.Relationship.RelationshipId, StringComparer.Ordinal)
                .Take(limit).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> EndAsync(
        string relationshipId, DateTimeOffset endedAt, MemoryScope? scope = null, CancellationToken cancellationToken = default)
    {
        bool hasOwner = scope?.HasOwnerFilter == true;
        bool includeShared = scope?.IncludeShared ?? true;
        var parameters = new Dictionary<string, object?>
        {
            ["id"] = relationshipId,
            ["endedAt"] = endedAt.ToString("O"),
        };
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        return await _tx.WriteAsync(async runner =>
        {
            var cursor = await runner.RunAsync(_identityRelationships ? IdentityRelationshipReadQueries.End(hasOwner, includeShared) : RelationshipQueries.End(hasOwner, includeShared), parameters).ConfigureAwait(false);
            var record = await cursor.SingleAsync().ConfigureAwait(false);
            return record["ended"].As<bool>();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Relationship>> GetBySourceEntityAsync(
        string sourceEntityId, MemoryScope? scope = null, CancellationToken cancellationToken = default)
    {
        bool hasOwner = scope?.HasOwnerFilter == true;
        bool includeShared = scope?.IncludeShared ?? true;
        _logger.LogDebug("Getting outgoing relationships for entity {EntityId}, owner={Owner}", sourceEntityId, scope?.OwnerId);

        var cypher = _identityRelationships ? IdentityRelationshipReadQueries.GetBySource(hasOwner, includeShared) : RelationshipQueries.GetBySourceEntity(hasOwner, includeShared);
        var parameters = new Dictionary<string, object?> { ["sourceEntityId"] = sourceEntityId };
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        return await _tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return records.Select(r => MapRelationshipValue(r["r"])).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Relationship>> GetByTargetEntityAsync(
        string targetEntityId, MemoryScope? scope = null, CancellationToken cancellationToken = default)
    {
        bool hasOwner = scope?.HasOwnerFilter == true;
        bool includeShared = scope?.IncludeShared ?? true;
        _logger.LogDebug("Getting incoming relationships for entity {EntityId}, owner={Owner}", targetEntityId, scope?.OwnerId);

        var cypher = _identityRelationships ? IdentityRelationshipReadQueries.GetByTarget(hasOwner, includeShared) : RelationshipQueries.GetByTargetEntity(hasOwner, includeShared);
        var parameters = new Dictionary<string, object?> { ["targetEntityId"] = targetEntityId };
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        return await _tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return records.Select(r => MapRelationshipValue(r["r"])).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    private static Relationship MapRelationshipValue(object value) => value is IRelationship relationship
        ? MapToRelationship(relationship) : MapProperties(value.As<Dictionary<string,object>>());

    internal static Relationship MapToRelationship(IRelationship relationship) => MapProperties(relationship.Properties);

    private static Relationship MapProperties(IReadOnlyDictionary<string,object> properties) => new()
        {
            RelationshipId = properties["id"].As<string>(),
            SourceEntityId = properties["source_entity_id"].As<string>(),
            TargetEntityId = properties["target_entity_id"].As<string>(),
            RelationshipType = properties["relation_type"].As<string>(),
            OwnerId = properties.TryGetValue("owner_id", out var oid) ? oid.As<string?>() : null,
            Confidence = properties["confidence"].As<double>(),
            Description = properties.TryGetValue("description", out var desc) ? desc.As<string>() : null,
            ValidFrom = properties.TryGetValue("valid_from", out var vf)
                                ? Neo4jDateTimeHelper.ReadNullableDateTimeOffset(vf)
                                : null,
            ValidUntil = properties.TryGetValue("valid_until", out var vu)
                                ? Neo4jDateTimeHelper.ReadNullableDateTimeOffset(vu)
                                : null,
            Attributes = DeserializeMetadata(properties.TryGetValue("attributes", out var attr) ? attr.As<string>() : null),
            SourceMessageIds = properties.TryGetValue("source_message_ids", out var sm)
                                ? sm.As<IList<object>>().Select(v => v.ToString()!).ToList()
                                : Array.Empty<string>(),
            CreatedAtUtc = Neo4jDateTimeHelper.ReadDateTimeOffset(properties["created_at"]),
            Metadata = DeserializeMetadata(properties.TryGetValue("metadata", out var md) ? md.As<string>() : null)
        };
}
