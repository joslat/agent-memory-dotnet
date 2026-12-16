namespace AgentMemory.Neo4j.Queries;

internal static class CompetingRoleQueries
{
    internal const string Receipt = """
        UNWIND $sourceIds AS root
        MATCH (o:IdentityRelationshipObservation {owner_id:$ownerId, identity_role_root_id:root})
        RETURN o.id AS id, o.identity_role_fact_id AS factId, o.valid_until AS endedAt
        LIMIT 2
        """;

    internal const string Mark = """
        MATCH (o:IdentityRelationshipObservation {id:$id, owner_id:$ownerId})
        WHERE o.owner_scope = 'owned:' + $ownerId AND o.identity_source_ids=[$root]
        SET o.identity_role_fact_id=$factId, o.identity_role_root_id=$root
        RETURN o.id AS id
        """;

    internal const string CheckRoot = """
        MATCH (r:Fact {id:$factId, owner_id:$ownerId}),
              (c:Conversation {user_id:$ownerId})-[:HAS_MESSAGE]->(m:Message {id:$root})
        WHERE r.subject=$subject AND r.predicate=$predicate AND r.object=$object
          AND r.derivation_key IS NULL AND r.period_key='' AND r.valid_from IS NULL AND r.occurred_on IS NULL
          AND size(r.source_message_ids)>0 AND NOT $root IN r.source_message_ids
          AND m.conversation_id=c.id AND COUNT { ()-[:HAS_MESSAGE]->(m) }=1
          AND m.invalidated_at IS NULL AND m.role='user' AND m.content=$statement AND m.timestamp<=datetime($now)
        RETURN m.id AS id
        LIMIT 2
        """;
}
