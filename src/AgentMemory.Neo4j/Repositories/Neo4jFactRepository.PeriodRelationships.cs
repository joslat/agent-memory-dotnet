using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jFactRepository : IPeriodRelationshipRepository
{
    public async Task<IReadOnlyList<RecalledRelationship>?> ReadPeriodRelationshipsAsync(
        DateTimeOffset start, DateTimeOffset end, DateTimeOffset knownAt, int limit,
        MemoryScope scope, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThan(end, start);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 1025);
        if (!_identityEventDetailsEnabled || scope?.HasOwnerFilter != true || limit == 0) return [];

        var owner = scope.OwnerId!;
        return await _tx.ReadSingleAsync<IReadOnlyList<RecalledRelationship>?>(async runner =>
        {
            var cursor = await runner.RunAsync(PeriodRelationshipQueries.Read, new
            {
                ownerId = owner, ownerScope = "owned:" + owner,
                start = start.UtcDateTime.ToString("O"), knownAt = knownAt.UtcDateTime.ToString("O"),
            }).ConfigureAwait(false);
            var results = new List<RecalledRelationship>();
            while (await cursor.FetchAsync().ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var row = cursor.Current;
                if (row["id"] is null) return null;
                var observation = IdentityRelationshipPayload.Decode(row["recordJson"].As<string>());
                var sourceId = row["sourceId"].As<string>();
                var targetId = row["targetId"].As<string>();
                var endedAt = Neo4jDateTimeHelper.ReadNullableDateTimeOffset(row["endedAt"]);
                if (observation.ObservationId != row["id"].As<string>() || observation.OwnerId != owner
                    || observation.CreatedAtUtc > knownAt || endedAt <= start
                    || observation.SourceDecisionId != row["sourceDecisionId"].As<string>()
                    || observation.TargetDecisionId != row["targetDecisionId"].As<string>())
                    continue;

                var original = observation.Observation;
                if (!PeriodEndpointMatches(row["sourceDecision"].As<string>(), observation.SourceDecisionId!,
                        row["sourceVersion"].As<long>(), sourceId, original.SourceEntity, owner, knownAt)
                    || !PeriodEndpointMatches(row["targetDecision"].As<string>(), observation.TargetDecisionId!,
                        row["targetVersion"].As<long>(), targetId, original.TargetEntity, owner, knownAt))
                    continue;

                results.Add(new RecalledRelationship
                {
                    SourceName = original.SourceEntity,
                    TargetName = original.TargetEntity,
                    Relationship = new Relationship
                    {
                        RelationshipId = observation.ObservationId,
                        OwnerId = owner,
                        SourceEntityId = sourceId,
                        TargetEntityId = targetId,
                        RelationshipType = original.RelationshipType,
                        Confidence = original.Confidence,
                        Description = original.Description,
                        Attributes = original.Attributes,
                        SourceMessageIds = observation.SourceMessageIds,
                        CreatedAtUtc = observation.CreatedAtUtc,
                        ValidUntil = endedAt,
                    },
                });
                if (results.Count == limit) break;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return results;
        }, cancellationToken).ConfigureAwait(false);
    }

    private static bool PeriodEndpointMatches(string payload, string decisionId, long version, string entityId,
        string surface, string owner, DateTimeOffset knownAt)
    {
        var decision = IdentityDecisionPayload.Decode(payload);
        var observed = decision.Observation;
        if (decision.DecisionId != decisionId || decision.Version != version || observed.OwnerId != owner
            || decision.CreatedAtUtc > knownAt || decision.UpdatedAtUtc > knownAt || observed.CreatedAtUtc > knownAt
            || decision.PendingEntityIds.Count != 0
            || MemoryTripleCanonicalizer.CanonicalValue(observed.Name) != MemoryTripleCanonicalizer.CanonicalValue(surface))
            return false;
        return decision.Status switch
        {
            IdentityDecisionKind.New => decision.ConfirmedEntityId is null && observed.EntityId == entityId,
            IdentityDecisionKind.Confirmed => decision.ConfirmedEntityId == entityId,
            _ => false,
        };
    }
}
