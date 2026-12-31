using AgentMemory.Neo4j.Infrastructure;

namespace AgentMemory.Neo4j.Queries;

/// <summary>
/// Centralized Cypher queries for Message operations.
/// Each constant corresponds to exactly one repository method in
/// <see cref="AgentMemory.Neo4j.Repositories.Neo4jMessageRepository"/>.
/// </summary>
internal static class MessageQueries
{
    // Filter the entire eligible set before the limit. A second parent invalidates
    // the proof even if it is missing an owner or refers to another session.
    private const string OwnedSession = """
        MATCH (c:Conversation {session_id:$sessionId, user_id:$ownerId})-[:HAS_MESSAGE]->(m:Message)
        WHERE m.session_id = $sessionId AND m.conversation_id = c.id
          AND NOT EXISTS { MATCH (other:Conversation)-[:HAS_MESSAGE]->(m) WHERE other <> c }
          AND (($instant IS NULL AND m.invalidated_at IS NULL) OR
               ($instant IS NOT NULL AND m.timestamp <= datetime($instant)
                 AND (m.invalidated_at IS NULL OR m.invalidated_at > datetime($instant))))
        """;

    public const string OwnedRecent = OwnedSession + "\n" + """
        RETURN DISTINCT m ORDER BY m.timestamp DESC, m.id LIMIT $limit
        """;

    public const string OwnedSearch = OwnedSession + "\n" + """
          AND m.embedding IS NOT NULL AND size(m.embedding) = size($embedding)
        WITH DISTINCT m, vector.similarity.cosine(m.embedding, $embedding) AS score
        WHERE score >= $minScore
        RETURN m, score ORDER BY score DESC, m.id LIMIT $limit
        """;

    /// <summary>
    /// The owner's sessions, other than the current one, where the owner said (a live user message the
    /// content fulltext index matches for <c>$query</c>: whole words, any of them) a name, the most recently spoken first.
    /// </summary>
    public const string OwnerSessionsSaying = """
        CALL db.index.fulltext.queryNodes('message_content', $query) YIELD node AS m
        MATCH (c:Conversation {user_id:$ownerId})-[:HAS_MESSAGE]->(m)
        WHERE c.session_id <> $sessionId AND m.session_id = c.session_id AND m.conversation_id = c.id
          AND m.invalidated_at IS NULL AND toLower(m.role) = 'user'
          AND NOT EXISTS { MATCH (other:Conversation)-[:HAS_MESSAGE]->(m) WHERE other <> c }
        WITH c.session_id AS sid, max(m.timestamp) AS last
        RETURN sid ORDER BY last DESC, sid LIMIT $limit
        """;

    /// <summary>
    /// <see cref="OwnerSessionsSaying"/>'s sessions ranked by their best message's fulltext score (the query
    /// requires a name and lets the rank words score; rounded so that a message's own name weight does not reorder messages
    /// that say no rank word), then the most recently spoken first.
    /// </summary>
    public const string OwnerSessionsSayingRanked = """
        CALL db.index.fulltext.queryNodes('message_content', $query) YIELD node AS m, score
        MATCH (c:Conversation {user_id:$ownerId})-[:HAS_MESSAGE]->(m)
        WHERE c.session_id <> $sessionId AND m.session_id = c.session_id AND m.conversation_id = c.id
          AND m.invalidated_at IS NULL AND toLower(m.role) = 'user'
          AND NOT EXISTS { MATCH (other:Conversation)-[:HAS_MESSAGE]->(m) WHERE other <> c }
        WITH c.session_id AS sid, round(max(score), 3) AS best, max(m.timestamp) AS last
        RETURN sid ORDER BY best DESC, last DESC, sid LIMIT $limit
        """;

    /// <summary>
    /// The owner's messages from their other conversations, with the owned search's visibility and dispute
    /// checks, highest scoring first; <c>corrected</c> when facts were recorded from the message and every one was closed
    /// (live: <c>invalidated_at</c> set; as of an instant: closed by then).
    /// </summary>
    public const string OwnerPastSearch = """
        MATCH (c:Conversation {user_id:$ownerId})-[:HAS_MESSAGE]->(m:Message)
        WHERE c.session_id <> $sessionId AND m.session_id = c.session_id AND m.conversation_id = c.id
          AND NOT EXISTS { MATCH (other:Conversation)-[:HAS_MESSAGE]->(m) WHERE other <> c }
          AND (($instant IS NULL AND m.invalidated_at IS NULL) OR
               ($instant IS NOT NULL AND m.timestamp <= datetime($instant)
                 AND (m.invalidated_at IS NULL OR m.invalidated_at > datetime($instant))))
          AND m.embedding IS NOT NULL AND size(m.embedding) = size($embedding)
        WITH DISTINCT m, vector.similarity.cosine(m.embedding, $embedding) AS score
        WHERE score >= $minScore
        WITH m, score ORDER BY score DESC, m.id LIMIT $limit
        OPTIONAL MATCH (f:Fact)-[:EXTRACTED_FROM]->(m)
        WITH m, score, collect(f) AS facts
        RETURN m, score,
               size(facts) > 0 AND all(f IN facts WHERE f.invalidated_at IS NOT NULL
                 AND ($instant IS NULL OR f.invalidated_at <= datetime($instant))) AS corrected
        ORDER BY score DESC, m.id
        """;

    /// <summary>
    /// <see cref="OwnerPastSearch"/>, each match also <c>partly</c> when at least one fact recorded from the
    /// message was closed (live: <c>invalidated_at</c> set; as of an instant: closed by then).
    /// </summary>
    public const string OwnerPastSearchClosures = """
        MATCH (c:Conversation {user_id:$ownerId})-[:HAS_MESSAGE]->(m:Message)
        WHERE c.session_id <> $sessionId AND m.session_id = c.session_id AND m.conversation_id = c.id
          AND NOT EXISTS { MATCH (other:Conversation)-[:HAS_MESSAGE]->(m) WHERE other <> c }
          AND (($instant IS NULL AND m.invalidated_at IS NULL) OR
               ($instant IS NOT NULL AND m.timestamp <= datetime($instant)
                 AND (m.invalidated_at IS NULL OR m.invalidated_at > datetime($instant))))
          AND m.embedding IS NOT NULL AND size(m.embedding) = size($embedding)
        WITH DISTINCT m, vector.similarity.cosine(m.embedding, $embedding) AS score
        WHERE score >= $minScore
        WITH m, score ORDER BY score DESC, m.id LIMIT $limit
        OPTIONAL MATCH (f:Fact)-[:EXTRACTED_FROM]->(m)
        WITH m, score, collect(f) AS facts
        RETURN m, score,
               size(facts) > 0 AND all(f IN facts WHERE f.invalidated_at IS NOT NULL
                 AND ($instant IS NULL OR f.invalidated_at <= datetime($instant))) AS corrected,
               any(f IN facts WHERE f.invalidated_at IS NOT NULL
                 AND ($instant IS NULL OR f.invalidated_at <= datetime($instant))) AS partly
        ORDER BY score DESC, m.id
        """;

    // ── AddAsync ───────────────────────────────────────────────────────

    /// <summary>Create a message, persist its optional embedding, and maintain its conversation/order
    /// links in one query. The conversation
    /// is MERGE-d so persisting a message never silently no-ops when the conversation was not
    /// explicitly created first (e.g. from the MAF context/history providers); a thin conversation
    /// is created and later enriched by ConversationQueries.Upsert.
    /// The message node itself is also MERGE-d by id (ON CREATE SET only, first-write-wins) rather than
    /// So callers that supply a deterministic id (see IMemoryIngestion.AddMessageWithIdAsync)
    /// can safely persist "the same" message more than once -- a second call with the same id is a no-op
    /// for content and never creates a duplicate node or a duplicate HAS_MESSAGE edge. Safe because
    /// message_id has a uniqueness constraint (SchemaQueries), so MERGE uses the backing index. Every
    /// existing caller is unaffected: nothing before this ever supplied a repeated id (fresh GUID each
    /// call), so this is purely additive infrastructure.</summary>
    /// <summary>
    /// Run first in a write that knows its owner. Creates each conversation for that owner, or
    /// adopts one that has none, and returns every conversation's owner so the caller refuses one another owner holds
    /// before any message is written. The owner erase finds an owner's messages through <c>Conversation.user_id</c>,
    /// which only this ever stamps on the message paths.
    /// </summary>
    public const string ClaimConversations = @"
            UNWIND $conversations AS c
            MERGE (conv:Conversation {id: c.id})
            ON CREATE SET conv.session_id = c.session_id,
                          conv.created_at = datetime(c.timestamp),
                          conv.updated_at = datetime(c.timestamp)
            SET conv.user_id = coalesce(conv.user_id, $ownerId)
            RETURN conv.id AS id, conv.user_id AS owner";

    /// <remarks>
    /// A caller-supplied id is only unique within what its caller sees (a client
    /// numbering messages "1", "2"; another user's id, known or guessed). An id another conversation already holds is not
    /// this message: merged on it, the write linked the other conversation's message into this one, overwrote its vector
    /// and read it back as this turn's. Such a write takes the id qualified by its own conversation (<c>id@conversation</c>),
    /// the same for every component writing it, so they still converge on one node; the read-back carries the id used.
    /// Ids may contain '@', so another conversation can already hold the qualified id itself (#282 review): the node the
    /// write lands on is checked after the MERGE, and when it is another conversation's the row ends there, before
    /// anything is set or linked. No row comes back, the repository refuses the write and the transaction rolls back.
    /// A node with no conversation_id (written before conversations were recorded) is accepted, as before.
    /// </remarks>
    public const string Add = @"
            OPTIONAL MATCH (held:Message {id: $id})
            WITH CASE WHEN held IS NOT NULL AND held.conversation_id <> $conversationId
                      THEN $id + '@' + $conversationId ELSE $id END AS id
            MERGE (conv:Conversation {id: $conversationId})
            ON CREATE SET conv.session_id = $sessionId,
                          conv.created_at = datetime($timestamp),
                          conv.updated_at = datetime($timestamp)
            MERGE (m:Message {id: id})
            ON CREATE SET
                m.conversation_id = $conversationId,
                m.session_id      = $sessionId,
                m.role            = $role,
                m.content         = $content,
                m.timestamp       = datetime($timestamp),
                m.tool_call_ids   = $toolCallIds,
                m.metadata        = $metadata
            WITH conv, m, id, m { .* } AS persisted
            WHERE NOT coalesce(m.conversation_id <> $conversationId, false)
            SET m.embedding = CASE
                WHEN $embedding IS NOT NULL THEN $embedding
                ELSE m.embedding
            END
            MERGE (conv)-[:HAS_MESSAGE]->(m)
            WITH conv, m, id, persisted
            OPTIONAL MATCH (conv)-[:FIRST_MESSAGE]->(first:Message)
            FOREACH (_ IN CASE WHEN first IS NULL THEN [1] ELSE [] END |
                MERGE (conv)-[:FIRST_MESSAGE]->(m)
            )
            WITH conv, m, id, persisted
            OPTIONAL MATCH (conv)-[:HAS_MESSAGE]->(prev:Message)
            WHERE prev.id <> id
            WITH m, persisted, prev ORDER BY prev.timestamp DESC
            WITH m, persisted, head(collect(prev)) AS prev
            FOREACH (_ IN CASE WHEN prev IS NULL THEN [] ELSE [1] END |
                MERGE (prev)-[:NEXT_MESSAGE]->(m)
            )
            RETURN persisted AS m";

    /// <summary>Link the first message in a conversation via FIRST_MESSAGE.</summary>
    public const string CreateFirstMessageLink = @"
                MATCH (conv:Conversation {id: $conversationId}), (m:Message {id: $id})
                WHERE NOT EXISTS { MATCH (conv)-[:FIRST_MESSAGE]->() }
                MERGE (conv)-[:FIRST_MESSAGE]->(m)";

    /// <summary>Establish NEXT_MESSAGE linked-list pointer from previous last message. MERGE (not CREATE)
    /// so re-persisting a message with the same id never creates a second edge to the SAME prev/next pair.
    /// NOTE: "prev" is re-selected fresh on every call (not carried from a prior call). This DOES happen in
    /// the real cross-provider-in-one-turn scenario (#89): Neo4jChatHistoryProvider persists a request
    /// message between the two providers' response-persist calls, so the second response-persist links a
    /// NEW prev->response edge, forming an inert 2-cycle rather than a duplicate of the first edge. Harmless
    /// because NEXT_MESSAGE (like FIRST_MESSAGE) is write-only -- nothing in this codebase reads or
    /// traverses either relationship; ordering is always read via the `timestamp` property. Not guarded
    /// against since there's nothing depending on it being a clean linked list.</summary>
    public const string LinkNextMessage = @"
            MATCH (conv:Conversation {id: $conversationId})-[:HAS_MESSAGE]->(prev:Message)
            WHERE prev.id <> $id
            WITH prev ORDER BY prev.timestamp DESC LIMIT 1
            MATCH (m:Message {id: $id})
            MERGE (prev)-[:NEXT_MESSAGE]->(m)";

    // ── AddBatchAsync ──────────────────────────────────────────────────

    /// <summary>Batch create messages and link to conversations via UNWIND. MERGE-d by id (ON CREATE SET
    /// only) for the same idempotency guarantee as <see cref="Add"/>; safe under UNWIND because message_id
    /// is a uniqueness-constrained property (no eagerness-analysis duplicate-row hazard). NOTE: this API
    /// is only ever fed fresh-GUID messages today (batch ingestion doesn't accept caller-supplied ids) --
    /// if a caller ever passed two Message objects with the same id in one call, MERGE would collapse them
    /// to one node and the returned list would have one fewer entry than the input, silently. Out of scope
    /// to guard against since nothing does this. A message whose node turns out to be another conversation's returns no
    /// row (see <see cref="Add"/>), and the repository refuses the whole batch.</summary>
    public const string AddBatch = @"
            UNWIND $messages AS msg
            OPTIONAL MATCH (held:Message {id: msg.id})
            WITH msg, CASE WHEN held IS NOT NULL AND held.conversation_id <> msg.conversation_id
                           THEN msg.id + '@' + msg.conversation_id ELSE msg.id END AS id
            MERGE (conv:Conversation {id: msg.conversation_id})
            ON CREATE SET conv.session_id = msg.session_id,
                          conv.created_at = datetime(msg.timestamp),
                          conv.updated_at = datetime(msg.timestamp)
            MERGE (m:Message {id: id})
            ON CREATE SET
                m.conversation_id = msg.conversation_id,
                m.session_id      = msg.session_id,
                m.role            = msg.role,
                m.content         = msg.content,
                m.timestamp       = datetime(msg.timestamp),
                m.tool_call_ids   = msg.tool_call_ids,
                m.metadata        = msg.metadata
            WITH msg, id, conv, m
            WHERE NOT coalesce(m.conversation_id <> msg.conversation_id, false)
            MERGE (conv)-[:HAS_MESSAGE]->(m)
            RETURN msg.id AS requested, id AS used";

    /// <summary>
    /// One-query batch write preserving <see cref="AddBatch"/>'s behavior: first-write-wins message
    /// properties, unconditional overwrite for supplied embeddings, intra-batch ordering, connection to
    /// the prior conversation tail, and ordered read-back. The input must already be timestamp ordered. A message whose
    /// node turns out to be another conversation's gets no vector and no link, and the batch then returns no row (see
    /// <see cref="Add"/>): the links and the read-back never run on it, and the repository refuses the whole batch.
    /// </summary>
    public static string AddBatchOptimized { get; } = @"
            UNWIND range(0, size($messages) - 1) AS i
            WITH i, $messages[i] AS raw
            OPTIONAL MATCH (held:Message {id: raw.id})
            WITH i, raw, held
            ORDER BY i
            WITH collect(raw {.*, id: CASE WHEN held IS NOT NULL AND held.conversation_id <> raw.conversation_id
                                          THEN raw.id + '@' + raw.conversation_id ELSE raw.id END}) AS messages
            WITH messages, [msg IN messages | msg.id] AS batchIds
            UNWIND messages AS msg
            MERGE (conv:Conversation {id: msg.conversation_id})
            ON CREATE SET conv.session_id = msg.session_id,
                          conv.created_at = datetime(msg.timestamp),
                          conv.updated_at = datetime(msg.timestamp)
            MERGE (m:Message {id: msg.id})
            ON CREATE SET
                m.conversation_id = msg.conversation_id,
                m.session_id      = msg.session_id,
                m.role            = msg.role,
                m.content         = msg.content,
                m.timestamp       = datetime(msg.timestamp),
                m.tool_call_ids   = msg.tool_call_ids,
                m.metadata        = msg.metadata
            WITH messages, batchIds, msg, conv, m, coalesce(m.conversation_id <> msg.conversation_id, false) AS foreign
            FOREACH (_ IN CASE WHEN msg.embedding IS NULL OR foreign THEN [] ELSE [1] END |
                SET m.embedding = msg.embedding
            )
            FOREACH (_ IN CASE WHEN foreign THEN [] ELSE [1] END |
                MERGE (conv)-[:HAS_MESSAGE]->(m)
            )
            WITH messages, batchIds, sum(CASE WHEN foreign THEN 1 ELSE 0 END) AS refused
            WHERE refused = 0
            CALL {
                WITH messages
                UNWIND CASE
                    WHEN size(messages) > 1 THEN range(1, size(messages) - 1)
                    ELSE []
                END AS i
                MATCH (prev:Message {id: messages[i - 1].id})
                MATCH (next:Message {id: messages[i].id})
                MERGE (prev)-[:NEXT_MESSAGE]->(next)
                RETURN count(*) AS linked
            }
            WITH messages, batchIds
            MATCH (conv:Conversation {id: messages[0].conversation_id})
            MATCH (first:Message {id: messages[0].id})
            OPTIONAL MATCH (conv)-[:HAS_MESSAGE]->(prev:Message)
            WHERE NOT prev.id IN batchIds
            WITH messages, first, prev
            ORDER BY prev.timestamp DESC
            WITH messages, first, head(collect(prev)) AS prev
            FOREACH (_ IN CASE WHEN prev IS NULL THEN [] ELSE [1] END |
                MERGE (prev)-[:NEXT_MESSAGE]->(first)
            )
            WITH messages
            UNWIND messages AS msg
            WITH DISTINCT msg.id AS id
            MATCH (m:Message {id: id})
            WITH m ORDER BY m.timestamp
            RETURN m {.id, .conversation_id, .session_id, .role, .content, .timestamp, .invalidated_at, .tool_call_ids, .metadata} AS m";

    /// <summary>Create NEXT_MESSAGE link between two specific messages. MERGE (not CREATE) for the same
    /// idempotency guarantee as <see cref="LinkNextMessage"/>.</summary>
    public const string CreateNextMessageLink =
        "MATCH (prev:Message {id: $prevId}), (next:Message {id: $nextId}) MERGE (prev)-[:NEXT_MESSAGE]->(next)";

    /// <summary>Connect first batch message to the existing last message in the conversation. MERGE (not
    /// CREATE) for the same idempotency guarantee as <see cref="LinkNextMessage"/>.</summary>
    public const string LinkBatchToExisting = @"
                    MATCH (conv:Conversation {id: $conversationId})-[:HAS_MESSAGE]->(prev:Message)
                    WHERE NOT prev.id IN $batchIds
                    WITH prev ORDER BY prev.timestamp DESC LIMIT 1
                    MATCH (first:Message {id: $firstId})
                    MERGE (prev)-[:NEXT_MESSAGE]->(first)";

    /// <summary>Re-read all created messages by ids ordered by timestamp.</summary>
    public const string GetByIds =
        "MATCH (m:Message) WHERE m.id IN $ids RETURN m ORDER BY m.timestamp";

    // ── GetByIdAsync ───────────────────────────────────────────────────

    /// <summary>Get a single message by id.</summary>
    public const string GetById = "MATCH (m:Message {id: $id}) RETURN m";

    // ── GetByConversationAsync ─────────────────────────────────────────

    /// <summary>
    /// Get all live messages in a conversation ordered by timestamp. Forgotten messages are skipped: retroactive
    /// conversation extraction reads this, and would otherwise re-learn (and revive) what was forgotten.
    /// </summary>
    public const string GetByConversation = @"
            MATCH (c:Conversation {id: $conversationId})-[:HAS_MESSAGE]->(m:Message)
            WHERE m.invalidated_at IS NULL
            RETURN m
            ORDER BY m.timestamp";

    // ── GetRecentBySessionAsync ────────────────────────────────────────

    /// <summary>Get recent messages for a session, ordered by timestamp descending.</summary>
    public const string GetRecentBySession = @"
            MATCH (m:Message {session_id: $sessionId})
            WHERE m.invalidated_at IS NULL
            RETURN m
            ORDER BY m.timestamp DESC
            LIMIT $limit";

    // ── 37.4: deferred extraction ──────────────────────────────────────

    /// <summary>Marks messages as waiting for extraction, held for an owner (or a session); null removes the mark.</summary>
    public const string SetExtractionDeferred = @"
            UNWIND $messageIds AS messageId
            MATCH (m:Message {id: messageId})
            SET m.extraction_deferred = $heldFor";

    /// <summary>The live messages held for an owner (or a session), oldest first; a seek on the deferral index.</summary>
    public const string GetExtractionDeferred = @"
            MATCH (m:Message {extraction_deferred: $heldFor})
            WHERE m.invalidated_at IS NULL
            RETURN m
            ORDER BY m.timestamp ASC, m.id ASC
            LIMIT $limit";

    // ── GetAllBySessionAsync ───────────────────────────────────────────

    /// <summary>Get ALL messages for a session in chronological (oldest-first) order, with no cap.
    /// Used by retroactive whole-session extraction, which must see every message — unlike the recall
    /// path (<see cref="GetRecentBySession"/>), which is intentionally capped and newest-first.</summary>
    public const string GetAllBySession = @"
            MATCH (m:Message {session_id: $sessionId})
            WHERE m.invalidated_at IS NULL
            RETURN m
            ORDER BY m.timestamp";

    // ── SearchByVectorAsync ────────────────────────────────────────────

    /// <summary>
    /// Builds a vector similarity search query for messages with optional session and metadata filters.
    /// Session-scoped search uses the indexed Conversation session id, traverses HAS_MESSAGE, and
    /// calculates exact cosine inside that session; unscoped search uses the global vector index.
    /// </summary>
    /// <param name="hasSessionFilter">When true, scopes traversal through <c>Conversation.session_id</c>.</param>
    /// <param name="metadataFilterFragment">
    /// Optional pre-formatted AND condition lines from <see cref="MetadataFilterBuilder.Build"/>.
    /// </param>
    /// <param name="topK">Number of candidates to retrieve from the unscoped vector index.</param>
    public static string SearchByVector(bool hasSessionFilter, string? metadataFilterFragment = null, int topK = 10)
    {
        if (hasSessionFilter)
        {
            return $$"""
                MATCH (:Conversation {session_id: $sessionId})-[:HAS_MESSAGE]->(node:Message)
                WHERE node.embedding IS NOT NULL AND size(node.embedding) = size($embedding) AND node.invalidated_at IS NULL
                {{metadataFilterFragment}}
                WITH node, vector.similarity.cosine(node.embedding, $embedding) AS score
                WHERE score >= $minScore
                RETURN node, score
                ORDER BY score DESC
                LIMIT $limit
                """;
        }

        return new CypherBuilder()
            .WithVectorSearch("message_embedding_idx", "$embedding", "node", topK)
            .Where("score >= $minScore")
            .And("node.invalidated_at IS NULL")
            .AndRawFragment(metadataFilterFragment)
            .Return("node, score")
            .OrderBy("score DESC")
            // Always: the index is asked for more than `limit` (filters apply after it), the caller gets `limit`.
            .Limit("$limit")
            .Build();
    }

    // ── InvalidateAsync (G-30: forget a message, keep it) ──────────────

    /// <summary>
    /// Forget a message non-destructively: stamp <c>invalidated_at</c> (the first time is kept), so every recall
    /// read skips it while as-of reads of earlier times and provenance edges keep it.
    /// </summary>
    public const string Invalidate = @"
            MATCH (m:Message {id: $id})
            SET m.invalidated_at = coalesce(m.invalidated_at, datetime($now))
            RETURN count(m) > 0 AS invalidated";

    // ── DeleteBySessionAsync ───────────────────────────────────────────

    /// <summary>Delete all messages for a given session.</summary>
    public const string DeleteBySession =
        "MATCH (m:Message {session_id: $sessionId}) DETACH DELETE m";

    // ── DeleteAsync ────────────────────────────────────────────────────

    /// <summary>
    /// Delete a message and all its relationships (DETACH DELETE), and the unresolved-mention records and identity mentions said in it (each keeps its message by id, which no relationship carries).
    /// </summary>
    public const string DeleteCascade = @"
            MATCH (m:Message {id: $id})
            CALL (m) {
              MATCH (u:UnresolvedMention) WHERE m.id IN u.identity_source_ids
              DETACH DELETE u
            }
            CALL (m) {
              MATCH (i:IdentityMention) WHERE i.message_id = m.id
              DETACH DELETE i
            }
            DETACH DELETE m
            RETURN true AS deleted";

    /// <summary>Delete a message node only (preserve relationships).</summary>
    public const string DeleteSimple = @"
            MATCH (m:Message {id: $id})
            DELETE m
            RETURN true AS deleted";
}
