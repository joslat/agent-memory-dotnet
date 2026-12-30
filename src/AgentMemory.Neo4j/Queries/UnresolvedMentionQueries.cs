namespace AgentMemory.Neo4j.Queries;

/// <summary>
/// R9-RECORD: the unresolved-mention records (<c>LlmExtractionOptions.MemoryWriterUnresolvedMentions</c>, opt-in), owned by
/// the identity-evidence extension (migration 0006). A record is no entity: name lookups and candidate reads never see it.
/// </summary>
internal static class UnresolvedMentionQueries
{
    /// <summary>
    /// FACT-END-BIND: the owner's records of refused references with one of the given refusal codes whose candidates hold
    /// one of the given entity ids: one row per said name, refusal code and candidate list (the first record's id), at most
    /// 256, by id. Read through the owner-scope index. WIRING-AUDIT W5: a name refused again in later sessions repeats the
    /// same record content, and 64 rows by id could cut another holder's dispute.
    /// </summary>
    internal const string RefusedNames = """
        MATCH (u:UnresolvedMention)
        WHERE u.owner_scope = 'owned:' + $ownerId AND u.owner_id = $ownerId AND u.origin = $origin AND u.refusal_code IN $codes
          AND any(c IN coalesce(u.identity_candidate_ids, []) WHERE c IN $ids)
        WITH u.said AS said, u.said_canonical AS saidCanonical, u.origin AS origin, u.refusal_code AS refusal,
             coalesce(u.identity_candidate_ids, []) AS candidateIds, min(u.id) AS id
        RETURN id, said, saidCanonical, origin, refusal, candidateIds
        ORDER BY id
        LIMIT 256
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

    /// <summary>
    /// The whole decision record (design 44, phase 1; <c>IdentityResolutionOptions.WholeRecord</c>, opt-in), run after <see cref="Save"/>
    /// in the same transaction: from each of the owner's records, a CONSIDERED edge to each candidate it keeps that is the owner's
    /// entity (rank: its 1-based place in the record's own order), and a SAID_IN edge to each source message of one of the owner's
    /// conversations. A bare MERGE then SET, no time in any id: a repeat writes no second edge. Nothing reads these edges.
    /// </summary>
    internal const string SaveWholeRecord = """
        UNWIND $rows AS r
        MATCH (u:UnresolvedMention {id: r.id}) WHERE u.owner_id = $ownerId
        CALL (u, r) {
          UNWIND range(0, size(r.candidateIds) - 1) AS i
          MATCH (e:Entity {id: r.candidateIds[i]}) WHERE e.owner_id = $ownerId
          MERGE (u)-[c:CONSIDERED]->(e)
          SET c.rank = i + 1, c.by = 'writer'
          RETURN count(c) AS considered
        }
        CALL (u, r) {
          UNWIND r.sourceIds AS sid
          MATCH (m:Message {id: sid})
          MATCH (cv:Conversation {id: m.conversation_id}) WHERE cv.user_id = $ownerId
          MERGE (u)-[:SAID_IN]->(m)
          RETURN count(m) AS said
        }
        RETURN count(u) AS written
        """;

    /// <summary>
    /// The whole decision record, held-record pass: the answer on the owner's record (and one more in its count).
    /// </summary>
    internal const string RecordHeldAnswer = """
        MATCH (u:UnresolvedMention {id: $recordId})
        WHERE u.owner_scope = 'owned:' + $ownerId AND u.owner_id = $ownerId
        SET u.identity_answer = $answer, u.identity_answer_by = 'held-pass', u.identity_answer_reason = $reason,
            u.identity_answer_pick = $pick, u.identity_answer_count = coalesce(u.identity_answer_count, 0) + 1
        RETURN count(u) AS written
        """;

    /// <summary>
    /// The whole decision record, held-record pass: each CONSIDERED edge of the owner's record to a candidate the pass showed its
    /// decider takes its label and shown = true; every other CONSIDERED edge of the record gets shown = false.
    /// </summary>
    internal const string LabelConsidered = """
        MATCH (u:UnresolvedMention {id: $recordId})-[c:CONSIDERED]->(e:Entity)
        WHERE u.owner_scope = 'owned:' + $ownerId AND u.owner_id = $ownerId AND e.owner_id = $ownerId
        WITH c, e, [s IN $shown WHERE s.id = e.id] AS shownRows
        SET c.shown = size(shownRows) > 0
        FOREACH (s IN shownRows | SET c.label = s.label)
        RETURN count(c) AS edges
        """;

    /// <summary>
    /// Held-record pass: the owner's records whose first source message is in the session (a live message of one of the owner's
    /// own conversations), with every field and the owner's facts that name the record, ordered by that message's time then the
    /// record id. Read through the owner-scope index.
    /// </summary>
    internal const string ListForSession = """
        MATCH (u:UnresolvedMention)
        WHERE u.owner_scope = 'owned:' + $ownerId AND u.owner_id = $ownerId AND size(coalesce(u.identity_source_ids, [])) > 0
        MATCH (m:Message {id: head(u.identity_source_ids)})<-[:HAS_MESSAGE]-(c:Conversation {user_id: $ownerId})
        WHERE m.session_id = $sessionId AND m.conversation_id = c.id AND m.invalidated_at IS NULL
        RETURN u.id AS id, u.said AS said, u.said_canonical AS saidCanonical, u.said_type AS saidType,
               coalesce(u.quote_start, 0) AS quoteStart, coalesce(u.quote_end, 0) AS quoteEnd,
               u.said_at AS saidAt, u.created_at AS createdAt, u.identity_source_ids AS sourceIds,
               coalesce(u.identity_candidate_ids, []) AS candidateIds, u.identity_pointer_id AS pointerId,
               u.origin AS origin, u.refusal_code AS refusal,
               [(f:Fact)-[:HAS_UNRESOLVED_MENTION]->(u) WHERE f.owner_id = $ownerId | f.id] AS factIds
        ORDER BY m.timestamp, u.id
        """;

    /// <summary>
    /// Held-record pass: every live message of the owner's own conversations, across all sessions, by time then id: the
    /// order the pass numbers them in.
    /// </summary>
    internal const string OwnerMessages = """
        MATCH (c:Conversation {user_id: $ownerId})-[:HAS_MESSAGE]->(m:Message)
        WHERE m.conversation_id = c.id AND m.session_id IS NOT NULL AND m.timestamp IS NOT NULL AND m.invalidated_at IS NULL
          AND NOT EXISTS { MATCH (other:Conversation)-[:HAS_MESSAGE]->(m) WHERE other <> c }
        RETURN m.id AS id, m.session_id AS sessionId, coalesce(m.content, '') AS text, m.timestamp AS at
        ORDER BY m.timestamp, m.id
        """;

    /// <summary>
    /// Held-record pass: for each given entity that is a live entity of the owner, its own source messages and the sources of
    /// the facts and bindings that resolve to it.
    /// </summary>
    internal const string EntityEvidence = """
        UNWIND $ids AS id
        MATCH (e:Entity {id: id})
        WHERE e.owner_id = $ownerId AND e.invalidated_at IS NULL AND e.merged_into IS NULL
        OPTIONAL MATCH (e)-[:EXTRACTED_FROM]->(own:Message)
        WITH e, collect(DISTINCT own.id) AS linked
        OPTIONAL MATCH (b:IdentityFactBinding {owner_id: $ownerId})-[:RESOLVES_TO]->(e)
        OPTIONAL MATCH (f:Fact {owner_id: $ownerId})-[:HAS_IDENTITY_BINDING]->(b) WHERE f.invalidated_at IS NULL
        WITH e, linked, collect(DISTINCT b.identity_source_ids) AS bindingSources, collect(DISTINCT f.source_message_ids) AS factSources
        RETURN e.id AS id, linked AS linked, coalesce(e.source_message_ids, []) AS own, bindingSources, factSources
        """;

    /// <summary>
    /// Held-record pass: the owner's decisions whose stored record names one of the given entities (the repository keeps the
    /// ones confirmed to it), for the messages a decision placed it in.
    /// </summary>
    internal const string DecisionsNaming = """
        MATCH (d:IdentityDecision {owner_scope: $ownerScope})
        WHERE any(id IN $ids WHERE d.identity_record_json CONTAINS '"' + id + '"')
        RETURN d.identity_record_json AS recordJson
        """;

    /// <summary>
    /// Copy-join pass: the owner's records that carry a refusal code (any code) and were said in one of the given messages, with
    /// the words said and the candidates the record keeps: what the store was told is not the entity a word named. Read through
    /// the owner-scope index.
    /// </summary>
    internal const string RefusalsInMessages = """
        MATCH (u:UnresolvedMention)
        WHERE u.owner_scope = 'owned:' + $ownerId AND u.owner_id = $ownerId AND u.refusal_code IS NOT NULL
          AND any(s IN coalesce(u.identity_source_ids, []) WHERE s IN $messageIds)
        RETURN u.said_canonical AS saidCanonical, coalesce(u.identity_source_ids, []) AS sourceIds,
               coalesce(u.identity_candidate_ids, []) AS candidateIds
        """;
}
