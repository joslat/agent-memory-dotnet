namespace AgentMemory.Neo4j.Queries;

/// <summary>
/// R9-RECORD: the unresolved-mention records (<c>LlmExtractionOptions.MemoryWriterUnresolvedMentions</c>, opt-in), owned by
/// the identity-evidence extension (migration 0006). A record is no entity: name lookups and candidate reads never see it.
/// </summary>
internal static class UnresolvedMentionQueries
{
    /// <summary>
    /// FACT-END-BIND: the owner's records of refused references with one of the given refusal codes whose candidates hold
    /// one of the given entity ids, by id, at most 64. Read through the owner-scope index.
    /// </summary>
    internal const string RefusedNames = """
        MATCH (u:UnresolvedMention)
        WHERE u.owner_scope = 'owned:' + $ownerId AND u.owner_id = $ownerId AND u.origin = $origin AND u.refusal_code IN $codes
          AND any(c IN coalesce(u.identity_candidate_ids, []) WHERE c IN $ids)
        RETURN u.id AS id, u.said AS said, u.said_canonical AS saidCanonical, u.origin AS origin,
               u.refusal_code AS refusal, coalesce(u.identity_candidate_ids, []) AS candidateIds
        ORDER BY u.id
        LIMIT 64
        """;

    /// <summary>
    /// Writes a turn's records in its identity transaction, after its facts are bound: each by its content id (a retry
    /// writes the same node), only where the record is the owner's, with a link from each of the owner's facts named.
    /// </summary>
    internal const string Save = """
        UNWIND $rows AS r
        MERGE (u:UnresolvedMention {id: r.id})
          ON CREATE SET u.owner_id = $ownerId, u.owner_scope = 'owned:' + $ownerId, u.created_at = datetime(r.createdAt)
        WITH u, r WHERE u.owner_id = $ownerId
        SET u += r.props,
            u.said_at = CASE WHEN r.saidAt IS NULL THEN null ELSE datetime(r.saidAt) END
        WITH u, r
        CALL (u, r) {
          UNWIND r.factIds AS fid
          MATCH (f:Fact {id: fid}) WHERE f.owner_id = $ownerId
          MERGE (f)-[:HAS_UNRESOLVED_MENTION]->(u)
        }
        RETURN count(u) AS written
        """;
}
