using System.Security.Cryptography;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jIdentityDecisionRepository
{
    private const string ConflictPrefix = "identity-competing-role-";

    // Both decisions were saved in this owner transaction. This observation
    // preserves a second assertion. It cannot confirm either endpoint.
    private async Task<RecordedRole> StoreCompetitionAsync(IAsyncQueryRunner runner, string ownerId,
        RoleCollision pair, IRecord? receipt, string factId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (role, prepared, source, actor, statement) = pair;
        var activity = prepared.Item;
        // An existing role cannot fall through to an ordinary upsert just
        // because one of the proposed facts has incomplete provenance.
        if (role.SourceQuoteStart != 0 || role.SourceQuoteEnd is not int end ||
            activity.SourceQuoteStart is not int from || activity.SourceQuoteEnd != statement.Text.Length)
            throw new InvalidOperationException("The competing claim requires both complete citations.");
        var claim = new CompetingRoleClaim(from == 0 ? 1 : 2, factId, 0, end,
            activity.Predicate, activity.Object, activity.Confidence);
        if (from != 0) claim = claim with { ActionQuoteStart = from, ActionQuoteEnd = activity.SourceQuoteEnd };
        if (!RoleCollision.Covers(claim, statement.Text, role.Subject, role.Predicate, role.Object))
            throw new InvalidOperationException("The competing citations must cover one complete statement.");
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var root = statement.SourceId;
        var check = await runner.RunAsync(CompetingRoleQueries.CheckRoot, new
        {
            factId, ownerId, root, statement = statement.Text, subject = role.Subject,
            predicate = role.Predicate, @object = role.Object, now = now.ToString("O")
        }).ConfigureAwait(false);
        if (await check.ToListAsync().ConfigureAwait(false) is not [_])
            throw new InvalidOperationException("The competing claim requires a separate current statement and an exact role.");

        var sourceId = source.DecisionId;
        var targetId = actor.DecisionId;
        var key = IdentityDecisionPayload.Serialize(new { ownerId, root, factId, sourceId, targetId });
        var id = ConflictPrefix + Convert.ToHexString(SHA256.HashData(key)).ToLowerInvariant();
        string? replay = null;
        if (receipt is not null)
        {
            if (receipt["id"].As<string>() != id || receipt["factId"].As<string>() != factId || receipt["endedAt"] is not null)
                throw new InvalidOperationException("A withdrawn or changed claim cannot be replayed.");
            var cursor = await runner.RunAsync(IdentityDecisionQueries.ReplayedRoleActivity, new
            {
                ownerId, ownerScope = Scope(ownerId), decisionId = targetId, target = actor.Observation.EntityId,
                messageId = root, name = activity.Subject, verb = activity.Predicate, value = activity.Object
            }).ConfigureAwait(false);
            if (await cursor.ToListAsync().ConfigureAwait(false) is not [var row])
                throw new InvalidOperationException("Replaying a competing assertion requires its original live activity.");
            var fact = Neo4jFactRepository.MapToFact(row["f"].As<INode>(), null);
            if (row["bindingId"].As<string>() != BindingId(targetId, fact.FactId, "Subject") ||
                !SourceQuoteMetadata.MatchesRange(fact.Metadata, from, statement.Text.Length))
                throw new InvalidOperationException("The competing activity's source changed.");
            replay = fact.FactId;
        }

        var observation = new IdentityRelationshipObservation
        {
            ObservationId = id, OwnerId = ownerId, SourceMessageIds = [root], CreatedAtUtc = now,
            SourceDecisionId = sourceId, TargetDecisionId = targetId,
            Observation = new() { SourceEntity = role.Subject, TargetEntity = role.Object,
                RelationshipType = role.Predicate, Confidence = role.Confidence },
            CompetingRole = claim
        };
        await SaveObservationAsync(observation, ownerId, false, true, cancellationToken).ConfigureAwait(false);
        return new(id, replay, pair);
    }
}
