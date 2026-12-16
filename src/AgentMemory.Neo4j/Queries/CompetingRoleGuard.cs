namespace AgentMemory.Neo4j.Queries;

internal static class CompetingRoleGuard
{
    // The marker is evidence of a separate claim, regardless of the endpoints'
    // current review status. Only a live, owned source can veto the original role.
    // The role variable is supplied by the query template, never by a caller.
    internal const string BeforeRole = """
        EXISTS {
            MATCH (competition:IdentityRelationshipObservation {owner_id:$ownerId, identity_role_fact_id:
        """;

    internal const string AfterRole = """
        .id})
            WHERE competition.owner_scope = 'owned:' + $ownerId
              AND competition.created_at <= datetime($now)
              AND (competition.valid_until IS NULL OR competition.valid_until > datetime($now))
            MATCH (root:Message {id:competition.identity_role_root_id})<-[:HAS_MESSAGE]-(conversation:Conversation {user_id:$ownerId})
            WHERE root.role = 'user' AND root.invalidated_at IS NULL AND root.timestamp <= datetime($now)
              AND root.conversation_id = conversation.id AND COUNT { ()-[:HAS_MESSAGE]->(root) } = 1
        }
        """;
}
