namespace AgentMemory.Neo4j.Queries;

internal static class PeriodIdentityQueries
{
    // Proposals can veto a match even without a binding. Read the owner's decision set
    // through the observation constraint, never a partial set of possible vetoes.
    // Review rewires RESOLVES_TO in place, so select the immutable revision known then.
    internal const string Snapshots = """
        MATCH (d:IdentityDecision)
        USING INDEX d:IdentityDecision(owner_scope, identity_observation_key)
        WHERE d.owner_scope = $ownerScope AND d.identity_observation_key IS NOT NULL
        WITH d LIMIT 1025
        WITH collect(d) AS decisions
        WHERE size(decisions) <= 1024 AND all(d IN decisions WHERE d.identity_revision <= 64)
        UNWIND decisions AS d
        WITH d WHERE d.owner_id = $ownerId AND d.created_at <= datetime($knownAt)
        CALL {
            WITH d
            MATCH (d)-[:HAS_IDENTITY_REVISION]->(r:IdentityDecisionRevision)
            WITH r LIMIT 64
            WITH r WHERE r.owner_scope = $ownerScope AND r.owner_id = $ownerId
                AND r.created_at <= datetime($knownAt)
            RETURN r ORDER BY r.identity_revision DESC LIMIT 1
        }
        WITH collect({id: d.id, revision: r}) AS page
        WHERE reduce(total = 0, item IN page | total + size(item.revision.identity_record_json)) <= 16777216
        UNWIND page AS item
        RETURN item.id AS id, item.revision.identity_revision AS version,
               item.revision.identity_record_json AS recordJson
        """;

    // The pair of indexed seeks uses IDs from the visible revisions. Binding storage
    // permits at most 256 endpoints per decision. The caller treats a full page as ambiguous.
    internal static readonly string Bindings = $$"""
        UNWIND $snapshots AS item
        MATCH (e:Entity {id: item.target})
        USING INDEX e:Entity(id)
        WHERE e.owner_id = $ownerId AND e.created_at <= datetime($knownAt)
          AND (e.invalidated_at IS NULL OR e.invalidated_at > datetime($knownAt))
          AND e.merged_into IS NULL
        CALL {
            WITH item
            MATCH (b:IdentityFactBinding)
            USING INDEX b:IdentityFactBinding(owner_scope, identity_decision_id)
            WHERE b.owner_scope = $ownerScope AND b.identity_decision_id = item.id
            WITH b LIMIT 256
            MATCH (f:Fact)-[:HAS_IDENTITY_BINDING]->(b)-[:DECIDED_BY]->(d:IdentityDecision)
            RETURN f, b, d
        }
        WITH item, e, f, b, d
        WHERE d.id = item.id AND d.owner_scope = $ownerScope AND d.owner_id = $ownerId
          AND b.owner_id = $ownerId AND b.created_at <= datetime($knownAt)
          AND {{IdentityDecisionQueries.CurrentBinding}}
          AND (d.identity_revision > item.version OR EXISTS { MATCH (b)-[:RESOLVES_TO]->(e) })
          AND {{PeriodFactQueries.Visible}}
        RETURN item.id AS id, b.identity_fact_role AS role, b.id AS bindingId, f
        LIMIT $limit
        """;
}
