namespace AgentMemory.Neo4j.Queries;

internal static class CompetingRoleQueries
{
    internal const string Mark = """
        MATCH (o:IdentityRelationshipObservation {id:$id, owner_id:$ownerId})
        WHERE o.owner_scope = 'owned:' + $ownerId AND o.identity_source_ids=[$root]
        SET o.identity_role_fact_id=$factId, o.identity_role_root_id=$root
        RETURN o.id AS id
        """;
}
