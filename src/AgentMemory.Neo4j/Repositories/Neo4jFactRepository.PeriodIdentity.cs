using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jFactRepository : IPeriodIdentityRepository
{
    public async Task<IReadOnlyList<PeriodIdentityFact>?> ReadPeriodIdentitiesAsync(
        DateTimeOffset start, DateTimeOffset end, DateTimeOffset knownAt, bool eventsOnly, int limit,
        MemoryScope scope, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 1025);
        if (!_identityEventDetailsEnabled || scope?.HasOwnerFilter != true || limit == 0) return [];

        var parameters = PeriodParameters(start, end, knownAt, limit, scope);
        parameters["ownerScope"] = "owned:" + scope.OwnerId;
        parameters["includeShared"] = false;
        return await _tx.ReadAsync<IReadOnlyList<PeriodIdentityFact>?>(async runner =>
        {
            var snapshots = await runner.RunAsync(PeriodIdentityQueries.Snapshots, parameters).ConfigureAwait(false);
            var decisions = new Dictionary<string, IdentityDecision>(StringComparer.Ordinal);
            var pending = new HashSet<string>(StringComparer.Ordinal);
            while (await snapshots.FetchAsync().ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var row = snapshots.Current;
                var decision = IdentityDecisionPayload.Decode(row["recordJson"].As<string>());
                var observation = decision.Observation;
                if (decision.DecisionId != row["id"].As<string>() || decision.Version != row["version"].As<long>()
                    || observation.OwnerId != scope.OwnerId || decision.UpdatedAtUtc > knownAt
                    || decision.CreatedAtUtc > knownAt || observation.CreatedAtUtc > knownAt)
                    return null;

                if (decision.Status == IdentityDecisionKind.Pending) pending.UnionWith(decision.PendingEntityIds);
                if (!eventsOnly || observation.Type.Equals("EVENT", StringComparison.OrdinalIgnoreCase))
                    decisions.Add(decision.DecisionId, decision);
            }
            // The snapshot query emits no decisions when a bound is exceeded. With no
            // verified decisions, a separate relationship read cannot prove an endpoint.
            if (decisions.Count == 0) return null;

            parameters["snapshots"] = decisions.Values.Select(d => new Dictionary<string, object>
            {
                ["id"] = d.DecisionId,
                ["version"] = d.Version,
                ["target"] = d.ConfirmedEntityId ?? d.Observation.EntityId
            }).ToArray();

            var bindings = await runner.RunAsync(PeriodIdentityQueries.Bindings, parameters).ConfigureAwait(false);
            var results = new List<PeriodIdentityFact>();
            while (await bindings.FetchAsync().ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var row = bindings.Current;
                var decision = decisions[row["id"].As<string>()];
                var fact = MapPeriodFact(row["f"].As<INode>(), knownAt);
                var role = row["role"].As<string>();
                if (role is not ("Subject" or "Object") ||
                    Neo4jIdentityDecisionRepository.BindingId(decision.DecisionId, fact.FactId, role) != row["bindingId"].As<string>())
                    return null;

                // The observation's names are frozen. Mutable entity aliases and kept
                // surfaces can include assertions and spellings learned after knownAt.
                var observation = decision.Observation;
                var target = decision.ConfirmedEntityId ?? observation.EntityId;
                results.Add(new(fact, target, observation.Type, [observation.Name, .. observation.Aliases],
                    Enum.Parse<IdentityFactRole>(role), decision.Status == IdentityDecisionKind.Pending || pending.Contains(target)));
            }
            return results;
        }, cancellationToken).ConfigureAwait(false);
    }
}
