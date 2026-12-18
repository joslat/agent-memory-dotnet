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

    // The edge alone can outlast replacement of a fact's sources. Recheck the page, the owning
    // conversation and the sole current source. A historic change and a decayed fact remain quotable.
    internal const string WithdrawnStatements = WithdrawalCheck + " " + WithdrawalColumns;
    internal const string WithdrawnWithIds = WithdrawalCheck + " f.id AS factId, " + WithdrawalColumns;

    // Let the same application parser nominate an announcement. Still
    // require original text, binding and quote checks for every excerpt.
    internal static string WithCorrectionLeads(bool includeIds) =>
        (includeIds ? WithdrawnWithIds : WithdrawnStatements).Replace("m.content STARTS WITH 'Correction: '",
            "m.id IN $leads OR m.content STARTS WITH 'Correction: '", StringComparison.Ordinal);
    private const string WithdrawalCheck = """
        UNWIND $turns AS turn
        MATCH (m:Message {id:turn.id})<-[:HAS_MESSAGE]-(c:Conversation {id:turn.conversation, user_id:$ownerId})
        WHERE m.conversation_id = c.id AND c.session_id = turn.session AND m.session_id = turn.session
          AND m.role = 'user' AND m.invalidated_at IS NULL AND m.content = turn.content
          AND NOT EXISTS { MATCH (other:Conversation)-[:HAS_MESSAGE]->(m) WHERE other <> c }
        CALL (m) {
          MATCH (m)<-[:EXTRACTED_FROM]-(f:Fact {owner_id:$ownerId})
          WITH f LIMIT 33
          RETURN collect(f) AS claims
        }
        WITH m, claims WHERE size(claims) <= 32
        UNWIND claims AS f
        WITH m, f, claims
        WHERE f.owner_id = $ownerId AND f.derivation_key IS NULL AND f.source_message_ids = [m.id]
          AND f.invalidated_at <= datetime($now)
          AND (f.invalidated_reason = 'correction' OR
               (f.invalidated_reason IS NULL AND (f.valid_until IS NULL OR f.valid_until > f.invalidated_at)
                AND NOT EXISTS { (f)-[:SUPERSEDED_BY]->() }))
          AND size(f.subject) <= 128 AND size(f.predicate) <= 128
          AND size(f.object) <= 256 AND size(coalesce(f.metadata,'')) <= 4096
        // A second claim may survive in the excerpt only if the page accounts
        // for exactly two facts and the original message still supports both.
        WITH m, f, size(claims) AS total,
             [other IN claims WHERE other <> f AND other.invalidated_at IS NULL] AS live
        WITH m, f, total, size(live) AS n, head(live) AS kept
        WHERE n = 0 OR (total = 2 AND n = 1 AND kept.derivation_key IS NULL
          AND kept.source_message_ids = [m.id] AND kept.created_at <= datetime($now)
          AND coalesce(kept.valid_from, kept.occurred_on, kept.created_at) <= datetime($now)
          AND (kept.valid_until IS NULL OR kept.valid_until > datetime($now))
          AND NOT EXISTS { (kept)-[:SUPERSEDED_BY]->() }
          AND size(kept.subject) <= 128 AND size(kept.predicate) <= 128
          AND size(kept.object) <= 256 AND size(coalesce(kept.metadata,'')) <= 4096)
        RETURN m.id AS id,
        """;
    // Either side of an unresolved identity conflict. A claim's subject decision still holds proposal edges (it waits
    // between candidates), and a candidate holds a live subject claim with the same predicate and another value. The
    // pair is found from whichever side is on the page.
    internal const string UnresolvedConflicts = """
        UNWIND $turns AS turn
        MATCH (m:Message {id:turn.id})<-[:HAS_MESSAGE]-(c:Conversation {id:turn.conversation, user_id:$ownerId})
        WHERE m.conversation_id = c.id AND m.role = 'user' AND m.invalidated_at IS NULL AND m.content = turn.content
        CALL (m) {
          MATCH (m)<-[:EXTRACTED_FROM]-(h:Fact {owner_id:$ownerId})
          WHERE h.invalidated_at IS NULL AND h.derivation_key IS NULL
          WITH h LIMIT 33
          RETURN h
        }
        CALL (h) {
            MATCH (h)-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding {identity_fact_role:'Subject'})
                  -[:DECIDED_BY]->(:IdentityDecision {owner_id:$ownerId})-[:POSSIBLE_SAME_AS]->(x:Entity {owner_id:$ownerId})
                  <-[:RESOLVES_TO]-(:IdentityFactBinding {identity_fact_role:'Subject'})<-[:HAS_IDENTITY_BINDING]-(g:Fact {owner_id:$ownerId})
            RETURN g
          UNION
            MATCH (h)-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding {identity_fact_role:'Subject'})
                  -[:RESOLVES_TO]->(x:Entity {owner_id:$ownerId})<-[:POSSIBLE_SAME_AS]-(:IdentityDecision {owner_id:$ownerId})
                  <-[:DECIDED_BY]-(:IdentityFactBinding {identity_fact_role:'Subject'})<-[:HAS_IDENTITY_BINDING]-(g:Fact {owner_id:$ownerId})
            RETURN g
          UNION
            // A hedged edit of a confirmed person's claim, declined and recorded as unresolved (either side).
            MATCH (h)-[:UNRESOLVED_UPDATE_OF]-(g:Fact {owner_id:$ownerId})
            RETURN g
        }
        WITH m, h, g
        WHERE g <> h AND g.invalidated_at IS NULL AND g.derivation_key IS NULL
          AND g.predicate_key = h.predicate_key AND g.object_key <> h.object_key
        RETURN DISTINCT m.id AS id
        LIMIT 64
        """;

    // The facts an unresolved identity conflict contradicts, by fact id (the fact side of UnresolvedConflicts).
    internal const string ContestedFacts = """
        UNWIND $ids AS id
        MATCH (g:Fact {id:id, owner_id:$ownerId})
        CALL (g) {
            MATCH (g)-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding {identity_fact_role:'Subject'})
                  -[:RESOLVES_TO]->(x:Entity {owner_id:$ownerId})<-[:POSSIBLE_SAME_AS]-(:IdentityDecision {owner_id:$ownerId})
                  <-[:DECIDED_BY]-(:IdentityFactBinding {identity_fact_role:'Subject'})<-[:HAS_IDENTITY_BINDING]-(h:Fact {owner_id:$ownerId})
            RETURN h
          UNION
            // A hedged edit of a confirmed person's claim, declined and recorded as unresolved (either side).
            MATCH (g)-[:UNRESOLVED_UPDATE_OF]-(h:Fact {owner_id:$ownerId})
            RETURN h
        }
        WITH g, h
        WHERE h <> g AND h.invalidated_at IS NULL AND h.derivation_key IS NULL
          AND h.predicate_key = g.predicate_key AND h.object_key <> g.object_key
        RETURN DISTINCT g.id AS id
        """;

    // The withdrawal lookup can reject a malformed citation without
    // returning a row. Require positive evidence before releasing raw chat.
    internal const string IntactClauseSources = """
        UNWIND $items AS item
        MATCH (c:Conversation {id:item.conversation, user_id:$ownerId})-[:HAS_MESSAGE]->(m:Message {id:item.id})
        WHERE m.content=item.content AND m.role='user' AND m.invalidated_at IS NULL
          AND m.conversation_id=c.id AND m.session_id=item.session AND c.session_id=item.session
          AND size(coalesce(m.tool_call_ids,[]))=0 AND COUNT { ()-[:HAS_MESSAGE]->(m) }=1
          AND NOT EXISTS {
              MATCH (m)<-[:EXTRACTED_FROM]-(f:Fact {owner_id:$ownerId})
              WHERE f.invalidated_at IS NOT NULL OR EXISTS { (f)-[:SUPERSEDED_BY]->() }
          }
          AND NOT EXISTS {
              MATCH (rev:IdentityDecisionRevision {owner_id:$ownerId, identity_reassertion_root_id:item.id})
              USING INDEX rev:IdentityDecisionRevision(owner_id, identity_reassertion_root_id)
              WHERE rev.identity_record_json CONTAINS $marker AND NOT EXISTS {
                  MATCH (rev)<-[:HAS_IDENTITY_REVISION]-(d:IdentityDecision {owner_id:$ownerId})
                    <-[:DECIDED_BY]-(b:IdentityFactBinding {owner_id:$ownerId,identity_fact_role:'Subject'})
                    <-[:HAS_IDENTITY_BINDING]-(a:Fact {owner_id:$ownerId})-[:EXTRACTED_FROM]->(m)
                  WHERE a.source_message_ids=[m.id] AND b.identity_source_ids=[m.id] AND a.invalidated_at IS NULL
                    AND d.identity_record_json=rev.identity_record_json
              }
          }
        RETURN m.id AS id LIMIT 33
        """;

    private const string TerminalActivity = "m.content ENDS WITH (' ' + f.predicate + ' ' + f.object + '.')";

    // Nominate the original subject evidence only. The previous-role reader
    // checks the exact verb, gap and object before making an excerpt.
    internal static string WithSpacedActivities(string statement) =>
        statement.Replace(TerminalActivity,
            $"({TerminalActivity} OR (m.content ENDS WITH ('  ' + f.object + '.') AND " +
            "m.content CONTAINS (' ' + f.predicate + '  ')))", StringComparison.Ordinal);

    // The replacement precedes the old value. Still require the original
    // subject binding and a complete parse of this citation in Core.
    internal static string WithContrastedActivities(string statement) =>
        statement.Replace(TerminalActivity,
            $"({TerminalActivity} OR m.content CONTAINS (' ' + f.object + ' instead of '))", StringComparison.Ordinal);

    internal static string WithEmbeddedActivities(string statement) =>
        statement.Replace(TerminalActivity,
            $"({TerminalActivity} OR (f.invalidated_reason='correction' AND m.content STARTS WITH (f.subject + ', who ')))",
            StringComparison.Ordinal);

    private const string WithdrawalColumns = """
        f.subject AS subject, f.predicate AS predicate, f.object AS object, f.metadata AS metadata,
               kept {.subject, .predicate, .object, .metadata} AS retained, total = 1 AS sole,
               CASE WHEN total=1 AND size(m.content)<=2048
                 AND (f.invalidated_reason='correction' OR f.invalidated_reason IS NULL AND
                      (m.content STARTS WITH 'Correction: ' OR m.content STARTS WITH 'Remember ' OR
                       m.content STARTS WITH 'Do you remember '))
                 AND m.content ENDS WITH (' ' + f.predicate + ' ' + f.object + '.')
                 AND size(m.content)>size(f.subject)+size(f.predicate)+size(f.object)+3
                 AND COUNT { (f)-[:EXTRACTED_FROM]->() }=1
                 AND COUNT { (f)-[:HAS_IDENTITY_BINDING]->() }=1
               THEN COLLECT {
                 MATCH (f)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding {identity_fact_role:'Subject'})
                          -[:DECIDED_BY]->(d:IdentityDecision)
                          -[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision {identity_revision:1})
                 WHERE all(node IN [b,d,v] WHERE node.owner_id=$ownerId AND node.owner_scope='owned:'+$ownerId)
                   AND b.identity_source_ids=[m.id] AND b.identity_observed_surface=f.subject
                   AND b.identity_decision_id=d.id AND size(v.identity_record_json)<=65536
                   AND COUNT { (b)-[:DECIDED_BY]->() }=1 AND COUNT { ()-[:HAS_IDENTITY_BINDING]->(b) }=1
                 RETURN {fact:f.id, binding:b.id, decision:d.id, observation:v.identity_record_json} AS source LIMIT 2
               } ELSE [] END AS originals
        LIMIT 33
        """;

    // A withdrawn activity can cite just the end of a repeated role statement.
    // Recheck the page, the later decision and the two independent endpoints
    // together. The original role must still point at its earlier user turn.
    internal const string WithdrawnRoleEvidence = $$"""
        UNWIND $items AS item
        MATCH (m:Message {id:item.id})<-[:HAS_MESSAGE]-(c:Conversation {id:item.conversation, user_id:$ownerId}),
              (f:Fact {id:item.factId, owner_id:$ownerId})-[:EXTRACTED_FROM]->(m)
        WHERE m.content=item.text AND m.role='user' AND m.invalidated_at IS NULL AND m.conversation_id=c.id
          AND m.session_id=item.session AND c.session_id=item.session AND m.timestamp<=datetime($now)
          AND COUNT { ()-[:HAS_MESSAGE]->(m) }=1 AND COUNT { (m)<-[:EXTRACTED_FROM]-(:Fact {owner_id:$ownerId}) }=1
          AND f.metadata=item.metadata AND f.source_message_ids=[m.id] AND f.derivation_key IS NULL
          AND f.subject=item.actor AND f.predicate=item.verb AND f.object=item.value
          AND f.invalidated_at<=datetime($now) AND (f.invalidated_reason='correction' OR
              (f.invalidated_reason IS NULL AND (f.valid_until IS NULL OR f.valid_until>f.invalidated_at)
               AND NOT EXISTS { (f)-[:SUPERSEDED_BY]->() }))
          AND COUNT { (f)-[:EXTRACTED_FROM]->() }=1 AND COUNT { (f)-[:HAS_IDENTITY_BINDING]->() }=1
        MATCH (f)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding {identity_fact_role:'Subject'})
              -[:DECIDED_BY]->(d:IdentityDecision),
              (b)-[:RESOLVES_TO]->(actor:Entity {owner_id:$ownerId}),
              (d)-[:HAS_IDENTITY_REVISION]->(revision:IdentityDecisionRevision {identity_revision:1})
        WHERE b.identity_source_ids=[m.id] AND b.identity_decision_id=d.id AND b.identity_observed_surface=f.subject
          AND revision.owner_id=$ownerId AND revision.owner_scope=$scope AND size(revision.identity_record_json)<=65536
        CALL (item,m,f,b,d,actor,revision) {
            WITH item,m,f,b,d,actor,revision
            WHERE item.source IS NOT NULL AND revision.identity_record_json CONTAINS 'repeatedRole'
            {{VerifiedRole}}
            UNION ALL
            {{ContestedRole}}
        }
        RETURN item.id AS id, f.id AS fact, b.id AS binding, d.id AS decision, actor.id AS actor,
               revision.identity_record_json AS payload, earlier, introduction, role, sourceDecision, actorDecision, source,
               dispute
        LIMIT 33
        """;

    private const string VerifiedRole = $$"""
        CALL (item) {
            MATCH (r:Fact {owner_id:$ownerId, subject_key:item.sourceKey, predicate_key:item.roleKey})
            WHERE r.invalidated_at IS NULL AND r.derivation_key IS NULL AND r.created_at<=datetime($now)
              AND coalesce(r.valid_from,r.occurred_on,r.valid_from_inferred,r.created_at)<=datetime($now)
              AND (r.valid_until IS NULL OR r.valid_until>datetime($now))
            WITH r LIMIT 2
            WITH collect(r) AS roles WHERE size(roles)=1
            RETURN head(roles) AS role
        }
        WITH item, m, f, b, d, actor, revision, role AS r
        WHERE r.subject=item.source AND r.predicate=item.role AND r.object=item.actor
          AND COUNT { (r)-[:HAS_IDENTITY_BINDING]->() }=2 AND COUNT { (r)-[:EXTRACTED_FROM]->() }=1
          AND NOT {{CompetingRoleGuard.BeforeRole}}r{{CompetingRoleGuard.AfterRole}}
        MATCH (r)-[:EXTRACTED_FROM]->(prior:Message)<-[:HAS_MESSAGE]-(other:Conversation {user_id:$ownerId}),
              (r)-[:HAS_IDENTITY_BINDING]->(s:IdentityFactBinding {identity_fact_role:'Subject'})-[:DECIDED_BY]->(sd:IdentityDecision),
              (r)-[:HAS_IDENTITY_BINDING]->(o:IdentityFactBinding {identity_fact_role:'Object'})-[:DECIDED_BY]->(od:IdentityDecision),
              (s)-[:RESOLVES_TO]->(source:Entity {owner_id:$ownerId}), (o)-[:RESOLVES_TO]->(actor)
        WHERE prior<>m AND prior.role='user' AND prior.invalidated_at IS NULL AND prior.timestamp<m.timestamp
          AND prior.conversation_id=other.id AND COUNT { ()-[:HAS_MESSAGE]->(prior) }=1 AND size(prior.content)<=2048
          AND r.source_message_ids=[prior.id] AND s.identity_source_ids=[prior.id] AND o.identity_source_ids=[prior.id]
          AND s.identity_observed_surface=r.subject AND o.identity_observed_surface=r.object
          AND s.identity_decision_id=sd.id AND o.identity_decision_id=od.id
          AND all(n IN [s,o,b,sd,od,d] WHERE n.owner_id=$ownerId AND n.owner_scope=$scope)
          AND all(x IN [s,o,b] WHERE COUNT { (x)-[:DECIDED_BY]->() }=1 AND COUNT { (x)-[:RESOLVES_TO]->() }=1)
          AND all(x IN [sd,od,d] WHERE x.identity_revision=1 AND NOT EXISTS { (x)-[:POSSIBLE_SAME_AS]->() })
          AND source<>actor AND all(x IN [source,actor] WHERE toUpper(x.type)='PERSON'
              AND x.invalidated_at IS NULL AND x.merged_into IS NULL)
        RETURN prior.id AS earlier, prior.content AS introduction, r.id AS role, sd.id AS sourceDecision,
               od.id AS actorDecision, source.id AS source, null AS dispute
        """;

    // A competing assertion describes the later turn only. Its actor must
    // still be bound to the separate observation, never to the earlier holder.
    private const string ContestedRole = """
        MATCH (q:IdentityRelationshipObservation {owner_id:$ownerId, identity_role_root_id:m.id})
        WHERE q.owner_scope=$scope AND q.identity_source_ids=[m.id] AND q.created_at<=datetime($now)
          AND (q.valid_until IS NULL OR q.valid_until>datetime($now)) AND size(q.identity_record_json)<=65536
          AND COUNT { (:IdentityRelationshipObservation {owner_id:$ownerId, identity_role_root_id:m.id}) }=1
          AND q.identity_target_decision_id=d.id AND COUNT { (q)-[:TARGET_IDENTITY]->() }=1
          AND COUNT { (q)-[:SOURCE_IDENTITY]->() }=1
        MATCH (q)-[:TARGET_IDENTITY]->(d), (q)-[:SOURCE_IDENTITY]->(sd:IdentityDecision),
              (sd)-[:HAS_IDENTITY_REVISION]->(sv:IdentityDecisionRevision {identity_revision:1}),
              (d)-[:HAS_IDENTITY_REVISION]->(dv:IdentityDecisionRevision {identity_revision:d.identity_revision}),
              (r:Fact {id:q.identity_role_fact_id, owner_id:$ownerId})-[:EXTRACTED_FROM]->(prior:Message)
                <-[:HAS_MESSAGE]-(other:Conversation {user_id:$ownerId})
        WHERE sd<>d AND sd.id=q.identity_source_decision_id AND size(sv.identity_record_json)<=65536
          AND all(n IN [d,sd,sv,dv,b] WHERE n.owner_id=$ownerId AND n.owner_scope=$scope)
          AND sd.identity_revision=1 AND COUNT { (sd)-[:HAS_IDENTITY_REVISION]->() }=1
          AND d.identity_revision IN [1,2] AND COUNT { (d)-[:HAS_IDENTITY_REVISION]->() }=d.identity_revision
          AND size(dv.identity_record_json)<=65536 AND d.identity_record_json=dv.identity_record_json
          AND sd.identity_record_json=sv.identity_record_json
          AND COUNT { (b)-[:DECIDED_BY]->() }=1 AND COUNT { (b)-[:RESOLVES_TO]->() }=1
          AND COUNT { ()-[:HAS_IDENTITY_BINDING]->(b) }=1 AND actor.invalidated_at IS NULL
          AND actor.merged_into IS NULL AND toUpper(actor.type)='PERSON'
          AND r.source_message_ids=[prior.id] AND COUNT { (r)-[:EXTRACTED_FROM]->() }=1
          AND r.invalidated_at IS NULL AND r.derivation_key IS NULL AND r.created_at<=datetime($now)
          AND (r.valid_until IS NULL OR r.valid_until>datetime($now))
          AND prior<>m AND prior.role='user' AND prior.invalidated_at IS NULL AND prior.timestamp<m.timestamp
          AND prior.conversation_id=other.id AND COUNT { ()-[:HAS_MESSAGE]->(prior) }=1
          AND r.object=f.subject AND r.predicate=q.relation_type AND size(r.subject)<=128 AND size(r.predicate)<=128
        RETURN null AS earlier, null AS introduction, r.id AS role, sd.id AS sourceDecision,
               null AS actorDecision, null AS source,
               {id:q.id, claim:q.identity_record_json, origin:sv.identity_record_json, name:r.subject, label:r.predicate,
                version:d.identity_revision, latest:dv.identity_record_json} AS dispute
        """;

    // ── AddAsync ───────────────────────────────────────────────────────

    /// <summary>Create a message, persist its optional embedding, and maintain its conversation/order
    /// links in one query. The conversation
    /// is MERGE-d so persisting a message never silently no-ops when the conversation was not
    /// explicitly created first (e.g. from the MAF context/history providers); a thin conversation
    /// is created and later enriched by ConversationQueries.Upsert.
    /// The message node itself is also MERGE-d by id (ON CREATE SET only, first-write-wins) rather than
    /// CREATE-d, so callers that supply a deterministic id (see IMemoryIngestion.AddMessageWithIdAsync)
    /// can safely persist "the same" message more than once -- a second call with the same id is a no-op
    /// for content and never creates a duplicate node or a duplicate HAS_MESSAGE edge. Safe because
    /// message_id has a uniqueness constraint (SchemaQueries), so MERGE uses the backing index. Every
    /// existing caller is unaffected: nothing before this ever supplied a repeated id (fresh GUID each
    /// call), so this is purely additive infrastructure.</summary>
    /// <summary>
    /// RVW-ERASE-CONVERSATIONS: run first in a write that knows its owner. Creates each conversation for that owner, or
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
    /// RVW-REST-HOSTS (the review's hosts-3): a caller-supplied id is only unique within what its caller sees (a client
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
    /// Delete a message and all its relationships (DETACH DELETE), and the unresolved-mention records said in it (R9-RECORD:
    /// a record keeps its message by id, which no relationship carries).
    /// </summary>
    public const string DeleteCascade = @"
            MATCH (m:Message {id: $id})
            CALL (m) {
              MATCH (u:UnresolvedMention) WHERE m.id IN u.identity_source_ids
              DETACH DELETE u
            }
            DETACH DELETE m
            RETURN true AS deleted";

    /// <summary>Delete a message node only (preserve relationships).</summary>
    public const string DeleteSimple = @"
            MATCH (m:Message {id: $id})
            DELETE m
            RETURN true AS deleted";
}
