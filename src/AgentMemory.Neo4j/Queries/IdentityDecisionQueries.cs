namespace AgentMemory.Neo4j.Queries;

/// <summary>Decision-owned, reversible support. These queries never create generic ABOUT or SAME_AS.</summary>
internal static class IdentityDecisionQueries
{
    // Historical bindings may list the decision's entire context. With only partial overlap we cannot
    // tell which source originally supported the fact. New bindings keep just the overlap at creation.
    internal const string CurrentBinding =
        "size(b.identity_source_ids) > 0 AND all(source IN b.identity_source_ids WHERE source IN f.source_message_ids)";

    internal const string EnsureScope = """
        MERGE (s:IdentityEvidenceScopeLock {owner_scope: $ownerScope})
        ON CREATE SET s.identity_lock_version = 0, s.owner_id = CASE WHEN $ownerScope STARTS WITH 'owned:' THEN substring($ownerScope, 6) ELSE null END
        """;

    internal const string AcquireScope = """
        MATCH (s:IdentityEvidenceScopeLock {owner_scope: $ownerScope})
        SET s.identity_lock_version = 1
        RETURN count(s) AS acquired
        """;

    internal const string LockScope = """
        MERGE (s:IdentityEvidenceScopeLock {owner_scope: $ownerScope})
        ON CREATE SET s.owner_id = CASE WHEN $ownerScope STARTS WITH 'owned:' THEN substring($ownerScope, 6) ELSE null END
        SET s.identity_lock_version = 1
        """;

    // The writer used one stored user message plus the exact earlier
    // context. Lock in stable order, then recheck both sides of ownership.
    internal const string LockOwnedConversation = """
        UNWIND $sources AS source
        WITH source ORDER BY source.id
        MATCH (c:Conversation {id:$conversation, user_id:$ownerId, session_id:$session})
            -[:HAS_MESSAGE]->(m:Message {id:source.id})
        SET c.user_id=c.user_id, m.content=m.content
        WITH c,m,source
        WHERE c.id=$conversation AND c.session_id=$session AND c.user_id=$ownerId
          AND m.id=source.id AND m.session_id=$session AND m.conversation_id=c.id
          AND m.role=source.role AND m.content=source.text AND m.invalidated_at IS NULL
          AND coalesce(m.tool_call_ids,[]) = source.tools AND m.timestamp IS NOT NULL
          AND COUNT { ()-[:HAS_MESSAGE]->(m) } = 1
        RETURN m.id AS id, m.timestamp AS stamp
        """;

    internal const string ValidateRoots = """
        UNWIND $sourceIds AS sourceId
        OPTIONAL MATCH (m:Message {id: sourceId})
        OPTIONAL MATCH (c:Conversation {id: m.conversation_id})
        RETURN count(CASE WHEN c IS NOT NULL AND (
            ($ownerId IS NULL AND c.user_id IS NOT NULL) OR
            ($ownerId IS NOT NULL AND ((c.user_id IS NULL AND NOT $includeShared) OR
                (c.user_id IS NOT NULL AND c.user_id <> $ownerId)))) THEN 1 END) = 0 AS valid
        """;

    // Lock only visible rows, retaining existing values. Re-read both text and owner after the
    // locks: ordinary message/conversation writers need not participate in identity scope locks.
    internal const string ValidateContextualSources = """
        UNWIND $sources AS source
        WITH source ORDER BY source.id
        OPTIONAL MATCH (m:Message {id: source.id})
        OPTIONAL MATCH (c:Conversation {id: m.conversation_id})
        WITH source, m, c, coalesce(
            ($ownerId IS NULL AND c IS NOT NULL AND c.user_id IS NULL) OR
            ($ownerId IS NOT NULL AND (c.user_id = $ownerId OR ($includeShared AND c IS NOT NULL AND c.user_id IS NULL))), false) AS visible
        FOREACH (node IN CASE WHEN visible THEN [c] ELSE [] END | SET node.user_id = node.user_id)
        FOREACH (node IN CASE WHEN visible THEN [m] ELSE [] END | SET node.content = node.content)
        RETURN source.id AS sourceId, coalesce(c.id = m.conversation_id AND m.invalidated_at IS NULL AND m.content = source.text AND (
            ($ownerId IS NULL AND c IS NOT NULL AND c.user_id IS NULL) OR
            ($ownerId IS NOT NULL AND (c.user_id = $ownerId OR ($includeShared AND c IS NOT NULL AND c.user_id IS NULL)))), false) AS valid
        """;

    // The owner lock is held. Lock the source before comparing its current
    // author, text and liveness, just as for contextual identity evidence.
    private const string RoleStatement = """
        MATCH (m:Message {id: $messageId})<-[:HAS_MESSAGE]-(c:Conversation {user_id: $ownerId})
        WHERE c.id=m.conversation_id
        SET c.user_id=c.user_id, m.content=m.content
        RETURN c.user_id=$ownerId AND m.conversation_id=c.id AND m.role='user'
          AND m.content=$text AND m.invalidated_at IS NULL
        """;

    internal const string LockRoleStatement = RoleStatement + " AS valid";

    internal const string ReadReplay = """
        MATCH (d:IdentityDecision)
        WHERE d.id = $decisionId OR (d.owner_scope = $ownerScope AND d.identity_observation_key = $observationKey)
        WITH d ORDER BY d.id LIMIT 2
        SET d.identity_lock_version = coalesce(d.identity_lock_version, 0) + 1
        RETURN d.owner_scope = $ownerScope AS authorized,
            CASE WHEN d.owner_scope = $ownerScope THEN d.identity_record_json ELSE null END AS identity_record_json,
            CASE WHEN d.owner_scope = $ownerScope THEN d.identity_target_snapshot ELSE null END AS identity_target_snapshot
        """;

    // ILC-19 review queue: decisions in the exact owner scope that still hold proposal edges; bounded, stable paging.
    internal const string ListPending = """
        MATCH (d:IdentityDecision {owner_scope: $ownerScope})
        WHERE ($after IS NULL OR d.id > $after) AND EXISTS { MATCH (d)-[:POSSIBLE_SAME_AS]->(:Entity) }
        RETURN d.identity_record_json AS identity_record_json ORDER BY d.id LIMIT $limit
        """;

    // IBP-10: the review queue's size, counted as ListPending selects (decisions holding proposal edges).
    internal const string CountPending = """
        MATCH (d:IdentityDecision {owner_scope: $ownerScope})
        WHERE EXISTS { MATCH (d)-[:POSSIBLE_SAME_AS]->(:Entity) }
        RETURN count(d) AS pending
        """;

    // ER-EXPLAIN: the decisions whose stored record names an entity, oldest first. The record holds the observation, the
    // confirmed target, the proposals and the evidence receipt's candidates; the repository keeps only exact matches.
    internal const string ListForEntity = """
        MATCH (d:IdentityDecision {owner_scope: $ownerScope})
        WHERE d.identity_record_json CONTAINS $entityId
        RETURN d.identity_record_json AS identity_record_json ORDER BY d.created_at, d.id LIMIT $limit
        """;

    // KEYED-CLOSE: each fact's live subject identities by a current binding in the exact owner scope, with the key
    // assertions on each (at most 32, oldest first). A writer's named close reads this before closing one fact for another.
    internal const string SubjectIdentities = $$"""
        UNWIND $factIds AS fid
        MATCH (f:Fact {id: fid})-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:RESOLVES_TO]->(e:Entity)
        WHERE b.identity_fact_role = 'Subject' AND b.owner_scope = $ownerScope AND {{CurrentBinding}}
          AND e.invalidated_at IS NULL AND e.merged_into IS NULL
        WITH DISTINCT fid, e
        OPTIONAL MATCH (e)-[:HAS_IDENTITY_EVIDENCE]->(a:IdentityEvidenceAssertion {assertion_kind: 'key'})
        WHERE a.owner_scope = $ownerScope
        WITH fid, e, a ORDER BY a.created_at, a.namespace, a.id
        RETURN fid, e.id AS entityId, coalesce(e.type, '') AS type,
               [x IN collect(a {.namespace, .authority, .source_id, .payload}) WHERE x IS NOT NULL][..32] AS keys
        ORDER BY fid, entityId
        """;

    // W3 (held-record pass): withdraws a decision that is still the pending save of a refused review: its revisions, its fact
    // bindings (with their RESOLVES_TO and DECIDED_BY edges) and the decision with its POSSIBLE_SAME_AS edges. Facts and entities stay.
    internal const string WithdrawPending = """
        MATCH (d:IdentityDecision {id: $decisionId, owner_scope: $ownerScope})
        WHERE d.owner_id = $ownerId
        OPTIONAL MATCH (d)-[:HAS_IDENTITY_REVISION]->(r:IdentityDecisionRevision)
        OPTIONAL MATCH (b:IdentityFactBinding {identity_decision_id: $decisionId, owner_scope: $ownerScope})
        WITH d, collect(DISTINCT r) AS revisions, collect(DISTINCT b) AS bindings
        FOREACH (x IN revisions | DETACH DELETE x)
        FOREACH (x IN bindings | DETACH DELETE x)
        DETACH DELETE d
        RETURN 1 AS withdrawn
        """;

    // W3: the observation entity of a withdrawn decision is retired, as every other retire path does (invalidated_at).
    internal const string RetireObservation = """
        MATCH (o:Entity {id: $entityId})
        WHERE o.owner_id = $ownerId AND o.identity_observation_key = $observationKey
        SET o.invalidated_at = coalesce(o.invalidated_at, datetime($now))
        RETURN count(o) AS retired
        """;

    internal const string Get = """
        MATCH (d:IdentityDecision {id: $decisionId, owner_scope: $ownerScope}) RETURN d.identity_record_json AS identity_record_json
        """;

    // RVW-IDENTITY-SHARED-LOCK: whether any of these entities is shared, so an owner ingestion takes the shared scope first.
    internal const string SharedAmong = "MATCH (e:Entity) WHERE e.id IN $ids AND e.owner_id IS NULL RETURN count(e) AS shared";

    internal const string LockCandidates = """
        UNWIND $ids AS id
        MATCH (e:Entity {id: id})
        WHERE ($ownerId IS NULL AND e.owner_id IS NULL) OR
            ($ownerId IS NOT NULL AND (e.owner_id = $ownerId OR ($includeShared AND e.owner_id IS NULL)))
        WITH e ORDER BY e.id
        SET e.identity_evidence_version = coalesce(e.identity_evidence_version, 0)
        RETURN e.id AS id
        """;

    internal const string CreateObservation = """
        MERGE (e:Entity {id: $entityId})
        // P231-A F3: created_at as a datetime, as every other entity write stores it. The map carried it as text, which the
        // prune's score could not read and every created_at comparison (as of a moment, change windows) skipped.
        ON CREATE SET e += $properties, e.created_at = datetime($properties.created_at)
        WITH e, coalesce(((e.owner_id IS NULL AND $ownerId IS NULL) OR e.owner_id = $ownerId)
            AND e.identity_observation_key = $observationKey
            AND e.name = $name AND e.type = $type, false) AS valid
        CALL {
            WITH e, valid
            UNWIND $sourceIds AS sourceId
            MATCH (m:Message {id: sourceId})
            MATCH (c:Conversation {id: m.conversation_id})
            WHERE valid AND (($ownerId IS NULL AND c.user_id IS NULL) OR ($ownerId IS NOT NULL AND (c.user_id = $ownerId OR ($includeShared AND c.user_id IS NULL))))
            MERGE (e)-[:EXTRACTED_FROM]->(m)
            RETURN count(m) AS linked
        }
        RETURN valid
        """;

    internal const string Create = """
        CREATE (d:IdentityDecision {id: $decisionId, owner_scope: $ownerScope, owner_id: $ownerId,
            identity_observation_key: $observationKey, identity_record_json: $recordJson, identity_target_snapshot: $targetSnapshot,
            identity_revision: 1, identity_lock_version: 0, created_at: datetime($createdAt)})
        CREATE (r:IdentityDecisionRevision {id: $revisionId, owner_scope: $ownerScope, owner_id: $ownerId,
            identity_record_json: $recordJson, identity_revision: 1, created_at: datetime($createdAt)})
        CREATE (d)-[:HAS_IDENTITY_REVISION]->(r)
        """;

    /// <summary>
    /// IDENTITY-CONFIRMED-ALIAS: a decision confirmed as a person keeps the names its observation was seen under (its name
    /// and the short forms the writer's reference gave it) among that person's kept names (identity_surfaces), as Bind keeps
    /// a bound fact's: only on a target the decision's owner owns, starting, when none are kept yet, from the person's own
    /// bindings. Review withdraws names that lose their last support. A confirmed observation may have no entity, so without this a
    /// later turn that says the short form alone finds nobody. Kept names are no aliases: identity does not match on them.
    /// </summary>
    internal const string KeepSeenNames = """
        MATCH (t:Entity {id: $targetId})
        WHERE $ownerId IS NOT NULL AND t.owner_id = $ownerId AND t.invalidated_at IS NULL AND t.merged_into IS NULL
        WITH t, CASE WHEN t.identity_surfaces IS NULL
            THEN [(t)<-[:RESOLVES_TO]-(o:IdentityFactBinding) WHERE o.owner_id = t.owner_id AND o.identity_observed_surface IS NOT NULL
                  | o.identity_observed_surface]
            ELSE t.identity_surfaces END AS have
        WITH t, have, [s IN $names WHERE NOT s IN have] AS added
        FOREACH (_ IN CASE WHEN size(added) > 0 OR t.identity_surfaces IS NULL THEN [1] ELSE [] END |
            SET t.identity_surfaces = reduce(names = [], s IN have + added | CASE WHEN s IN names THEN names ELSE names + s END))
        RETURN size(added) AS kept
        """;

    internal const string Proposals = """
        MATCH (d:IdentityDecision {id: $decisionId, owner_scope: $ownerScope})
        UNWIND $ids AS id
        MATCH (e:Entity {id: id})
        WHERE e.invalidated_at IS NULL AND e.merged_into IS NULL AND
            (($ownerId IS NULL AND e.owner_id IS NULL) OR
             ($ownerId IS NOT NULL AND (e.owner_id=$ownerId OR ($includeShared AND e.owner_id IS NULL))))
        MERGE (d)-[:POSSIBLE_SAME_AS]->(e)
        RETURN count(e) AS linked
        """;

    internal const string BindingIds = """
        MATCH (b:IdentityFactBinding {identity_decision_id: $decisionId, owner_scope: $ownerScope})
        RETURN b.id AS id ORDER BY id LIMIT $limit
        """;

    internal const string Bind = """
        MATCH (d:IdentityDecision {id: $decisionId, owner_scope: $ownerScope}), (f:Fact {id: $factId}), (t:Entity {id: $targetId})
        WHERE (($ownerId IS NULL AND f.owner_id IS NULL) OR ($ownerId IS NOT NULL AND f.owner_id = $ownerId))
            AND (($role = 'Subject' AND f.subject_key = $surfaceKey) OR ($role = 'Object' AND f.object_key = $surfaceKey))
            // The fact was said in one of the decision's source messages, or (PR260-N1) this binding already ties this
            // fact to this decision: its provenance was checked when it was made, and a fact said again since keeps only
            // its latest source, so reviewing that decision must not fail on it.
            AND (any(source IN $sourceIds WHERE source IN coalesce(f.source_message_ids, [])) OR EXISTS {
                MATCH (f)-[:HAS_IDENTITY_BINDING]->(existing:IdentityFactBinding {id: $bindingId})
                WHERE existing.identity_decision_id = $decisionId AND existing.owner_scope = $ownerScope })
            AND (($ownerId IS NULL AND t.owner_id IS NULL) OR
                ($ownerId IS NOT NULL AND (t.owner_id = $ownerId OR ($includeShared AND t.owner_id IS NULL))))
        MERGE (b:IdentityFactBinding {id: $bindingId})
        ON CREATE SET b.identity_decision_id = $decisionId, b.owner_scope = $ownerScope, b.owner_id = $ownerId, b.identity_fact_role = $role,
            // Only the messages that also support this fact can attest the binding. Do not refresh them on review.
            b.identity_observed_surface = $surface, b.created_at = datetime($createdAt),
            b.identity_source_ids = [source IN $sourceIds WHERE source IN f.source_message_ids]
        WITH d, f, t, b
        WHERE b.identity_decision_id = $decisionId AND b.owner_scope = $ownerScope AND b.identity_fact_role = $role AND b.identity_observed_surface = $surface
        MERGE (f)-[:HAS_IDENTITY_BINDING]->(b)
        MERGE (b)-[:DECIDED_BY]->(d)
        MERGE (b)-[:RESOLVES_TO]->(t)
        // REV2-2b: the name this binding saw is kept on its person, so recall for people reads a person's names without
        // walking every binding. Only on a target the binding's owner owns: one owner's spelling never sits on a shared
        // node another owner reads. A review of a confirmation checks surviving support after rewiring. A
        // person with no names kept yet (bound before 2.3.1 and not bound since) starts from all of its own bindings, this
        // one included, so the first new binding never hides the names bound before it.
        WITH b, t, CASE WHEN t.identity_surfaces IS NULL AND t.owner_id IS NOT NULL AND t.owner_id = b.owner_id
            THEN [(t)<-[:RESOLVES_TO]-(o:IdentityFactBinding) WHERE o.owner_id = t.owner_id AND o.identity_observed_surface IS NOT NULL
                  | o.identity_observed_surface]
            ELSE t.identity_surfaces END AS have
        FOREACH (_ IN CASE WHEN t.owner_id IS NOT NULL AND t.owner_id = b.owner_id
                AND (t.identity_surfaces IS NULL OR NOT b.identity_observed_surface IN t.identity_surfaces) THEN [1] ELSE [] END |
            SET t.identity_surfaces = reduce(names = [], s IN have + b.identity_observed_surface |
                CASE WHEN s IN names THEN names ELSE names + s END))
        RETURN b.id AS id
        """;

    // COPY-JOIN (live identities): the owner's own entities of the given types that are not retired and not merged away. Whether an
    // entity is a decision's observation shadow is read from the decisions (LiveDecisions), where the status is kept.
    internal const string LiveEntities = """
        MATCH (e:Entity {owner_id: $ownerId})
        WHERE e.type IN $types AND e.invalidated_at IS NULL AND e.merged_into IS NULL
        RETURN e.id AS id, e.type AS type, e.name AS name, coalesce(e.canonical_name, '') AS canonicalName,
               coalesce(e.aliases, []) AS aliases, e.created_at AS createdAt, e.identity_observation_key AS observationKey
        ORDER BY e.created_at, e.id
        """;

    // COPY-JOIN: the owner's decisions of these observation keys, through the (owner_scope, identity_observation_key) index.
    internal const string ObservationDecisions = """
        UNWIND $keys AS key
        MATCH (d:IdentityDecision {owner_scope: $ownerScope, identity_observation_key: key})
        RETURN d.identity_record_json AS recordJson
        """;

    // COPY-JOIN: the owner's decisions that are the observation of one of the entities, or whose stored record names one of them
    // (a decision confirmed to it, or one that rejected it). The status and the rejected candidates live in the record only.
    internal const string LiveDecisions = """
        MATCH (d:IdentityDecision {owner_scope: $ownerScope})
        WHERE any(id IN $ids WHERE d.identity_record_json CONTAINS '"' + id + '"')
        RETURN d.identity_record_json AS recordJson
        """;

    // COPY-JOIN, before the merge: the copy was weighed against its single holder and joined to it (design 44). A bare MERGE on the
    // edge, then SET: no time in any id, so a repeat writes the same edge. Nothing reads this edge.
    internal const string RecordCopyJoin = """
        MATCH (copy:Entity {id: $copyId}), (holder:Entity {id: $holderId})
        WHERE copy.owner_id = $ownerId AND holder.owner_id = $ownerId
        MERGE (copy)-[c:CONSIDERED]->(holder)
        SET c.rank = 1, c.name_form = 'first word', c.said_together = false, c.by = 'copy-join',
            copy.identity_answer = $answer, copy.identity_answer_by = 'copy-join'
        RETURN count(c) AS written
        """;

    // NEW-PERSON-REVIEW: an earlier review's answer on each of the owner's entities, and the live facts each is the subject of
    // by an identity binding, with their source messages.
    internal const string ReadReviewViews = """
        UNWIND $ids AS id
        MATCH (e:Entity {id: id})
        WHERE e.owner_id = $ownerId
        OPTIONAL MATCH (b:IdentityFactBinding {owner_id: $ownerId})-[:RESOLVES_TO]->(e)
        WHERE toLower(coalesce(b.identity_fact_role, '')) = 'subject'
        OPTIONAL MATCH (f:Fact {owner_id: $ownerId})-[:HAS_IDENTITY_BINDING]->(b)
        WHERE f.invalidated_at IS NULL
        WITH e, f ORDER BY f.id
        WITH e, collect(DISTINCT CASE WHEN f IS NULL THEN null ELSE {id: f.id,
            text: coalesce(f.subject, '') + ' ' + replace(coalesce(f.predicate, ''), '_', ' ') + ' ' + coalesce(f.object, ''),
            sources: coalesce(f.source_message_ids, [])} END) AS facts
        RETURN e.id AS id, e.identity_answer_by AS answerBy, facts
        """;

    // NEW-PERSON-REVIEW (design 44): the answer on the new entity, and a CONSIDERED edge to each person shown (picked only for the
    // pick). Written before a join; a merge does not move it.
    internal const string RecordNewPersonReview = """
        MATCH (n:Entity {id: $newId})
        WHERE n.owner_id = $ownerId
        SET n.identity_answer = $answer, n.identity_answer_by = 'new-person-review', n.identity_answer_reason = $reason
        WITH n
        UNWIND $shown AS row
        MATCH (p:Entity {id: row.id})
        WHERE p.owner_id = $ownerId AND p <> n
        MERGE (n)-[c:CONSIDERED]->(p)
        SET c.by = 'new-person-review', c.label = row.label, c.shown = true, c.picked = ($pickId IS NOT NULL AND row.id = $pickId)
        RETURN count(c) AS written
        """;

    // COPY-JOIN, after the merge: the survivor takes the copy's evidence (the messages in the owner's conversations, and the
    // copy's source_message_ids), so a later run sees the two as said together.
    internal const string MoveCopyEvidence = """
        MATCH (copy:Entity {id: $copyId}), (survivor:Entity {id: $survivorId})
        WHERE copy.owner_id = $ownerId AND survivor.owner_id = $ownerId
        CALL (survivor) {
            UNWIND $messageIds AS messageId
            MATCH (m:Message {id: messageId})
            MATCH (c:Conversation {id: m.conversation_id})
            WHERE c.user_id = $ownerId
            MERGE (survivor)-[:EXTRACTED_FROM]->(m)
            RETURN count(m) AS linked
        }
        SET survivor.source_message_ids = reduce(ids = coalesce(survivor.source_message_ids, []), id IN coalesce(copy.source_message_ids, []) |
            CASE WHEN id IN ids THEN ids ELSE ids + id END)
        RETURN linked
        """;
}
