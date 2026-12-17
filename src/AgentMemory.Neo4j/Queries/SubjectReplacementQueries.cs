namespace AgentMemory.Neo4j.Queries;

/// <summary>Reads and locks for a writer-named replacement under the owner's identity mutex.</summary>
internal static class SubjectReplacementQueries
{
    // Ordinary upserts can replace source IDs without acquiring the identity lock.
    internal const string LockFacts = """
        MATCH (s:IdentityEvidenceScopeLock {owner_scope:$ownerScope, owner_id:$ownerId})
        SET s.identity_lock_version = 1
        WITH s
        UNWIND $expected AS item
        MATCH (f:Fact {id:item.id, owner_id:$ownerId})
        WITH f, item ORDER BY f.id
        SET f.mention_count = f.mention_count
        WITH f, item
        WHERE f.owner_id = $ownerId AND f.invalidated_at IS NULL AND f.derivation_key IS NULL
          AND f.subject = item.subject AND f.predicate = item.predicate AND f.object = item.object
          AND f.source_message_ids = item.sources AND f.created_at <= datetime($now)
          AND ((f.valid_from IS NULL AND item.start IS NULL) OR f.valid_from = datetime(item.start))
          AND ((f.valid_until IS NULL AND item.finish IS NULL) OR f.valid_until = datetime(item.finish))
          AND ((f.occurred_on IS NULL AND item.eventTime IS NULL) OR f.occurred_on = datetime(item.eventTime))
          AND ($correction OR (
            coalesce(f.valid_from, f.occurred_on, f.valid_from_inferred, f.created_at) <= datetime($now)
            AND (f.valid_until IS NULL OR f.valid_until > datetime($now))))
        RETURN count(DISTINCT f) AS locked
        """;

    // Ignore a restatement's superseded bindings only when their support is entirely
    // disjoint. A partial overlap, missing provenance or another live subject vetoes.
    internal const string Subjects = """
        UNWIND $expected AS item
        MATCH (f:Fact {id:item.id, owner_id:$ownerId})
        WHERE COUNT { (f)-[:HAS_IDENTITY_BINDING]->() } <= 64
          AND COUNT {
            MATCH (f)-[:HAS_IDENTITY_BINDING]->(other:IdentityFactBinding {identity_fact_role:'Subject'})
            WHERE coalesce(size(other.identity_source_ids), 0) = 0
               OR any(source IN other.identity_source_ids WHERE source IN f.source_message_ids)
          } = 1
        MATCH (f)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding {identity_fact_role:'Subject'}),
              (b)-[:DECIDED_BY]->(d:IdentityDecision),
              (b)-[:RESOLVES_TO]->(t:Entity {owner_id:$ownerId})
        WHERE b.owner_scope = $ownerScope AND b.owner_id = $ownerId
          AND d.owner_scope = $ownerScope AND d.owner_id = $ownerId
          AND b.identity_decision_id = d.id AND NOT EXISTS { (d)-[:POSSIBLE_SAME_AS]->() }
          AND COUNT { (b)-[:RESOLVES_TO]->() } = 1 AND COUNT { (b)-[:DECIDED_BY]->() } = 1
          AND size(b.identity_source_ids) > 0 AND size(b.identity_source_ids) <= 32
          AND all(source IN b.identity_source_ids WHERE source IN f.source_message_ids)
          AND all(source IN f.source_message_ids WHERE source IN b.identity_source_ids)
          AND size(d.identity_record_json) <= 1048576
          AND EXISTS {
            MATCH (d)-[:HAS_IDENTITY_REVISION]->(revision:IdentityDecisionRevision)
            WHERE revision.owner_scope = $ownerScope AND revision.owner_id = $ownerId
              AND revision.identity_revision = d.identity_revision
              AND revision.identity_record_json = d.identity_record_json
          }
        WITH f, b, d, t ORDER BY t.id
        SET t.name = t.name
        WITH f, b, d, t
        WHERE t.owner_id = $ownerId AND t.invalidated_at IS NULL AND t.merged_into IS NULL
          AND EXISTS { (b)-[:RESOLVES_TO]->(t) }
        RETURN f.id AS factId, t.id AS target, d.id AS decision, d.identity_revision AS version,
               b.id AS binding, b.identity_observed_surface AS surface, f.subject AS subject,
               b.identity_source_ids AS sources, d.identity_record_json AS payload, d.identity_target_snapshot AS snapshot
        LIMIT 3
        """;

    private const string LockSources = """
        UNWIND $sources AS proof
        MATCH (f:Fact {id:proof.factId, owner_id:$ownerId})-[:EXTRACTED_FROM]->(m:Message {id:proof.id})
              <-[:HAS_MESSAGE]-(c:Conversation {user_id:$ownerId})
        WHERE c.id = m.conversation_id
        WITH c, m, f, proof ORDER BY c.id, m.id
        SET c.user_id = c.user_id, m.content = m.content
        WITH c, m, f, proof
        WHERE c.user_id = $ownerId AND c.id = m.conversation_id AND m.role = 'user'
          AND m.content = proof.text AND m.invalidated_at IS NULL
          AND EXISTS { (c)-[:HAS_MESSAGE]->(m)<-[:EXTRACTED_FROM]-(f) }
          AND NOT EXISTS { MATCH (other:Conversation)-[:HAS_MESSAGE]->(m) WHERE other <> c }
        """;

    internal const string Sources = LockSources + "\n" + SourceCount;
    private const string SourceCount = "RETURN count(DISTINCT [proof.factId, m.id]) AS verified";

    // Both statements are locked by Sources. Compare their original
    // instants, including fractions of a second, even on delayed ingestion.
    internal const string OrderedSources = Sources + SourceTimes;
    private const string SourceTimes = """
        , collect({fact:proof.factId, seconds:m.timestamp.epochSeconds, nanos:m.timestamp.nanosecond}) AS times
        """;

    // Keep the proof usable after closure. A competing claim or binding
    // on either message invalidates this exact three-turn correction.
    internal const string SingleClaimSources = LockSources + "\n" + """
          AND COUNT { (m)<-[:EXTRACTED_FROM]-(:Fact {owner_id:$ownerId}) }=1
          AND COUNT { (f)-[:EXTRACTED_FROM]->() }=1
          AND COUNT { (f)-[:HAS_IDENTITY_BINDING]->() }=1
        """ + "\n" + SourceCount + SourceTimes;

    // Sources has already locked both user statements and their parents.
    // A reference to the preceding statement cannot target a fact from
    // another session, an earlier topic or a tie in the message order.
    internal const string AdjacentSources = """
        MATCH (p:Message {id:$priorId})<-[:HAS_MESSAGE]-(c:Conversation {user_id:$ownerId})
              -[:HAS_MESSAGE]->(m:Message {id:$currentId})
        WHERE p.conversation_id=c.id AND m.conversation_id=c.id AND size(c.id)>0
          AND p.session_id=c.session_id AND m.session_id=c.session_id AND size(c.session_id)>0
          AND p.timestamp < m.timestamp AND m.timestamp <= datetime($now)
          AND COUNT { ()-[:HAS_MESSAGE]->(p) }=1 AND COUNT { ()-[:HAS_MESSAGE]->(m) }=1
          AND NOT EXISTS {
            MATCH (c)-[:HAS_MESSAGE]->(t:Message)
            WHERE t<>p AND t<>m AND
              (t.timestamp IS NULL OR (t.timestamp>=p.timestamp AND t.timestamp<=m.timestamp))
          }
        RETURN count(*)=1 AS adjacent
        """;
}
