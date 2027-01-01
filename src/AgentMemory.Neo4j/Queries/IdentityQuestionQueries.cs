namespace AgentMemory.Neo4j.Queries;

/// <summary>
/// Identity questions (<c>IIdentityQuestions</c>, registered only by <c>AddIdentityQuestions()</c>): the reads that make the owner's open
/// questions and the note an answer leaves on a held mention. Nothing here runs unless the service is registered and called. Owned only.
/// </summary>
internal static class IdentityQuestionQueries
{
    /// <summary>
    /// The owner's unresolved-mention records whose first source message is a live message of one of the owner's own conversations,
    /// with every field, the owner's facts that name the record, that message's session, time and text, who answered the record, and the
    /// owner's decision the held-record link made for it (found by its observation key, <c>held-record-pass:</c> and the record id,
    /// through the decisions' owner-scope and observation-key index). By that message's time, then the record id.
    /// </summary>
    internal const string OwnerHeldMentions = """
        MATCH (u:UnresolvedMention)
        WHERE u.owner_scope = 'owned:' + $ownerId AND u.owner_id = $ownerId AND size(coalesce(u.identity_source_ids, [])) > 0
        MATCH (m:Message {id: head(u.identity_source_ids)})<-[:HAS_MESSAGE]-(c:Conversation {user_id: $ownerId})
        WHERE m.conversation_id = c.id AND m.invalidated_at IS NULL AND m.session_id IS NOT NULL AND m.timestamp IS NOT NULL
        RETURN u.id AS id, u.said AS said, u.said_canonical AS saidCanonical, u.said_type AS saidType,
               coalesce(u.quote_start, 0) AS quoteStart, coalesce(u.quote_end, 0) AS quoteEnd,
               u.said_at AS saidAt, u.created_at AS createdAt, u.identity_source_ids AS sourceIds,
               coalesce(u.identity_candidate_ids, []) AS candidateIds, u.identity_pointer_id AS pointerId,
               u.origin AS origin, u.refusal_code AS refusal,
               [(f:Fact)-[:HAS_UNRESOLVED_MENTION]->(u) WHERE f.owner_id = $ownerId | f.id] AS factIds,
               m.session_id AS sessionId, m.timestamp AS at, coalesce(m.content, '') AS text, u.identity_answer_by AS answerBy,
               COLLECT {
                   MATCH (d:IdentityDecision {owner_scope: 'owned:' + $ownerId, identity_observation_key: 'held-record-pass:' + u.id})
                   RETURN d.identity_record_json
               } AS decisions
        ORDER BY m.timestamp, u.id
        LIMIT $limit
        """;

    /// <summary>
    /// The owner's live people among the given ids or going by one of the given names (lower case, trimmed), with every name each goes
    /// by. Not the observation of a decision of the owner that is confirmed to another entity (RESOLVES_TO elsewhere) or pending (it
    /// holds proposals): those are not identities. By id.
    /// </summary>
    internal const string LivePeople = """
        MATCH (e:Entity {owner_id: $ownerId})
        WHERE e.invalidated_at IS NULL AND e.merged_into IS NULL AND toUpper(coalesce(e.type, '')) = 'PERSON'
        WITH e, [n IN [e.name, e.canonical_name] + coalesce(e.aliases, []) + coalesce(e.identity_surfaces, []) WHERE n IS NOT NULL] AS names
        WHERE (e.id IN $ids OR any(n IN names WHERE toLower(trim(n)) IN $names))
          AND NOT EXISTS {
            MATCH (d:IdentityDecision {owner_scope: 'owned:' + $ownerId})
            WHERE e.identity_observation_key IS NOT NULL AND d.identity_observation_key = e.identity_observation_key
              AND (EXISTS { MATCH (d)-[:POSSIBLE_SAME_AS]->(:Entity) } OR EXISTS { MATCH (d)-[:RESOLVES_TO]->(t:Entity) WHERE t.id <> e.id }) }
        RETURN e.id AS id, coalesce(e.name, '') AS name, names
        ORDER BY id
        """;

    /// <summary>
    /// For each of the owner's decisions given with its first source message: that message's session and time when it is a message of
    /// one of the owner's own conversations, and the number of distinct live facts of the owner the decision binds.
    /// </summary>
    internal const string DecisionSources = """
        UNWIND $rows AS r
        MATCH (d:IdentityDecision {id: r.decisionId, owner_scope: 'owned:' + $ownerId})
        OPTIONAL MATCH (c:Conversation {user_id: $ownerId})-[:HAS_MESSAGE]->(m:Message {id: r.messageId})
        WHERE m.conversation_id = c.id
        WITH d, head(collect(m)) AS m
        RETURN d.id AS decisionId, m.session_id AS sessionId, m.timestamp AS at,
               size(COLLECT {
                   MATCH (f:Fact)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:DECIDED_BY]->(d)
                   WHERE f.owner_id = $ownerId AND f.invalidated_at IS NULL AND b.owner_id = $ownerId
                   RETURN DISTINCT f.id
               }) AS bound
        """;

    /// <summary>The owner's answer, noted on the owner's held record (and one more in its count).</summary>
    internal const string RecordUserAnswer = """
        MATCH (u:UnresolvedMention {id: $recordId})
        WHERE u.owner_scope = 'owned:' + $ownerId AND u.owner_id = $ownerId
        SET u.identity_answer = $answer, u.identity_answer_by = 'user', u.identity_answer_reason = 'user answer',
            u.identity_answer_pick = $pick, u.identity_answer_count = coalesce(u.identity_answer_count, 0) + 1
        RETURN count(u) AS written
        """;
}
