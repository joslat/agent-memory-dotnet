namespace AgentMemory.Neo4j.Queries;

internal static class PeriodRelationshipQueries
{
    // Bound the exact-owner page before following either endpoint. An incomplete page
    // cannot show that a link is the only one matching the question.
    // Only an incomplete read emits a single row with a null id. No matches emit no rows.
    internal const string Read = """
        MATCH (o:IdentityRelationshipObservation)
        USING INDEX o:IdentityRelationshipObservation(owner_scope, id)
        WHERE o.owner_scope = $ownerScope AND o.id IS NOT NULL
          AND o.identity_role_fact_id IS NULL AND o.identity_role_root_id IS NULL
        WITH o LIMIT 1025
        WITH collect(o) AS observations
        WITH CASE WHEN size(observations) <= 1024 THEN observations END AS page
        CALL (page) {
            UNWIND page AS o
            WITH o WHERE o.owner_id = $ownerId AND o.created_at <= datetime($knownAt)
                AND (o.valid_until IS NULL OR o.valid_until > datetime($start))
            MATCH (o)-[:SOURCE_IDENTITY]->(sd:IdentityDecision)-[:RESOLVES_TO]->(s:Entity),
                  (o)-[:TARGET_IDENTITY]->(td:IdentityDecision)-[:RESOLVES_TO]->(t:Entity)
            WHERE sd.id = o.identity_source_decision_id AND td.id = o.identity_target_decision_id
                AND sd.owner_scope = $ownerScope AND td.owner_scope = $ownerScope
                AND sd.owner_id = $ownerId AND td.owner_id = $ownerId
                AND sd.created_at <= datetime($knownAt) AND td.created_at <= datetime($knownAt)
                AND s.id <> t.id
                AND s.owner_id = $ownerId AND t.owner_id = $ownerId
                AND s.created_at <= datetime($knownAt) AND t.created_at <= datetime($knownAt)
                AND (s.invalidated_at IS NULL OR s.invalidated_at > datetime($knownAt))
                AND (t.invalidated_at IS NULL OR t.invalidated_at > datetime($knownAt))
                AND s.merged_into IS NULL AND t.merged_into IS NULL
                AND NOT EXISTS { MATCH (sd)-[:RESOLVES_TO]->(other:Entity) WHERE other.id <> s.id }
                AND NOT EXISTS { MATCH (td)-[:RESOLVES_TO]->(other:Entity) WHERE other.id <> t.id }
                AND NOT EXISTS {
                    MATCH (s)<-[:POSSIBLE_SAME_AS]-(p:IdentityDecision)
                    WHERE p.owner_scope = $ownerScope AND p.owner_id = $ownerId
                        AND p.created_at <= datetime($knownAt)
                }
                AND NOT EXISTS {
                    MATCH (t)<-[:POSSIBLE_SAME_AS]-(p:IdentityDecision)
                    WHERE p.owner_scope = $ownerScope AND p.owner_id = $ownerId
                        AND p.created_at <= datetime($knownAt)
                }
            WITH DISTINCT o, sd, td, s, t
            RETURN collect({ observation: o, sourceDecision: sd, targetDecision: td, source: s.id, target: t.id }) AS edges
        }
        WITH edges, page IS NOT NULL AND reduce(total = 0, e IN edges | total + size(e.observation.identity_record_json)
            + size(e.sourceDecision.identity_record_json) + size(e.targetDecision.identity_record_json)) <= 16777216 AS complete
        UNWIND CASE WHEN complete THEN edges ELSE [null] END AS e
        RETURN e.observation.id AS id, e.observation.identity_record_json AS recordJson,
            e.observation.valid_until AS endedAt,
            e.source AS sourceId, e.target AS targetId,
            e.sourceDecision.id AS sourceDecisionId, e.targetDecision.id AS targetDecisionId,
            e.sourceDecision.identity_revision AS sourceVersion, e.targetDecision.identity_revision AS targetVersion,
            e.sourceDecision.identity_record_json AS sourceDecision, e.targetDecision.identity_record_json AS targetDecision
        ORDER BY e.observation.confidence DESC, e.observation.created_at DESC, id
        """;
}
