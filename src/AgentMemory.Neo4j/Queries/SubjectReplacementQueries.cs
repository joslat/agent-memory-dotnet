namespace AgentMemory.Neo4j.Queries;

/// <summary>Reads and locks for a writer-named replacement under the owner's identity mutex.</summary>
internal static class SubjectReplacementQueries
{
    // The caller holds the owner mutex and both subject and source locks.
    // Recheck the graph after taking the same observation locks as an ordinary end.
    internal const string LockRelationships = """
        UNWIND $links AS item
        MATCH (o:IdentityRelationshipObservation {id:item.id, owner_id:$ownerId, owner_scope:$ownerScope})
        WITH o, item ORDER BY o.id
        SET o.identity_lock_version = o.identity_lock_version
        WITH o, item
        WHERE o.owner_id = $ownerId AND o.owner_scope = $ownerScope AND o.valid_until IS NULL
          AND o.identity_role_fact_id IS NULL AND o.identity_role_root_id IS NULL
          AND o.identity_source_ids = item.sources AND o.created_at <= datetime($now)
          AND o.identity_source_decision_id = item.decision
          AND COUNT { (o)-[:SOURCE_IDENTITY]->() } = 1 AND COUNT { (o)-[:TARGET_IDENTITY]->() } = 1
          AND size(o.identity_record_json) <= 65536
        MATCH (o)-[:SOURCE_IDENTITY]->(sd:IdentityDecision)-[:RESOLVES_TO]->(s:Entity),
              (o)-[:TARGET_IDENTITY]->(td:IdentityDecision)-[:RESOLVES_TO]->(t:Entity)
        WHERE sd.id = item.decision AND td.id = o.identity_target_decision_id
          AND sd.owner_scope = $ownerScope AND td.owner_scope = $ownerScope
          AND sd.owner_id = $ownerId AND td.owner_id = $ownerId
          AND COUNT { (sd)-[:RESOLVES_TO]->() } = 1 AND COUNT { (td)-[:RESOLVES_TO]->() } = 1
          AND NOT EXISTS { (td)-[:POSSIBLE_SAME_AS]->() }
          AND EXISTS {
            MATCH (td)-[:HAS_IDENTITY_REVISION]->(revision:IdentityDecisionRevision)
            WHERE revision.owner_scope = $ownerScope AND revision.owner_id = $ownerId
              AND revision.identity_revision = td.identity_revision
              AND revision.identity_record_json = td.identity_record_json
          }
          AND s.id = $subject AND t.id <> s.id AND s.owner_id = $ownerId AND t.owner_id = $ownerId
          AND s.invalidated_at IS NULL AND t.invalidated_at IS NULL
          AND s.merged_into IS NULL AND t.merged_into IS NULL
          AND size(td.identity_record_json) <= 1048576
        RETURN o.id AS id, o.relation_type AS type, o.identity_record_json AS recordJson,
               td.id AS decision, td.identity_record_json AS payload, td.identity_revision AS version,
               t.id AS target, td.identity_target_snapshot AS snapshot
        LIMIT 3
        """;

    // A correction of a confirmed person's claim that the claim lifecycle declined because its statement is hedged: the
    // pair stays live and is recorded as unresolved, under the locks the check already holds. Recall withholds both
    // claims while both are live. Idempotent for a retried write.
    internal const string MarkUnresolvedUpdate = """
        MATCH (current:Fact {id:$currentId, owner_id:$ownerId}), (prior:Fact {id:$priorId, owner_id:$ownerId})
        WHERE current <> prior AND current.invalidated_at IS NULL AND prior.invalidated_at IS NULL
          AND current.derivation_key IS NULL AND prior.derivation_key IS NULL
          AND current.predicate_key = prior.predicate_key AND current.object_key <> prior.object_key
        MERGE (current)-[r:UNRESOLVED_UPDATE_OF]->(prior)
          ON CREATE SET r.owner_id = $ownerId, r.reason = 'hedged', r.created_at = datetime($now)
        RETURN count(r) AS marked
        """;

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
    internal const string Subjects = SubjectBindings + "\nSET t.name = t.name\n" + SubjectTargets;
    private const string ReadSubjects = SubjectBindings + "\n" + SubjectTargets;
    private const string SubjectBindings = """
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
        """;
    private const string SubjectTargets = """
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
    private const string Adjacent = """
        WHERE p.conversation_id=c.id AND m.conversation_id=c.id AND size(c.id)>0
          AND p.session_id=c.session_id AND m.session_id=c.session_id AND size(c.session_id)>0
          AND p.timestamp < m.timestamp AND m.timestamp <= datetime($now)
          AND COUNT { ()-[:HAS_MESSAGE]->(p) }=1 AND COUNT { ()-[:HAS_MESSAGE]->(m) }=1
          AND NOT EXISTS {
            MATCH (c)-[:HAS_MESSAGE]->(t:Message)
            WHERE t<>p AND t<>m AND
              (t.timestamp IS NULL OR (t.timestamp>=p.timestamp AND t.timestamp<=m.timestamp))
          }
        """;

    internal const string AdjacentSources = """
        MATCH (p:Message {id:$priorId})<-[:HAS_MESSAGE]-(c:Conversation {user_id:$ownerId})
              -[:HAS_MESSAGE]->(m:Message {id:$currentId})
        """ + "\n" + Adjacent + "\nRETURN count(*)=1 AS adjacent";

    // The same two keyed decisions must still describe one subject. The
    // order comes from the live user messages, never fact rank or creation.
    internal static string WithOrderedActivities(string statement) => $$"""
        UNWIND $activityIds AS firstId
        WITH firstId, head([id IN $activityIds WHERE id <> firstId]) AS secondId, head($roleIds) AS roleId
        WHERE size($roleIds)=1
        MATCH (a:Fact {id:firstId, owner_id:$ownerId})-[:EXTRACTED_FROM]->(p:Message)
              <-[:HAS_MESSAGE]-(c:Conversation {user_id:$ownerId})-[:HAS_MESSAGE]->(m:Message)
              <-[:EXTRACTED_FROM]-(b:Fact {id:secondId, owner_id:$ownerId}),
              (c)-[:HAS_MESSAGE]->(i:Message)<-[:EXTRACTED_FROM]-(link:Fact {id:roleId, owner_id:$ownerId})
        {{ActivityOrder}}
          AND link.source_message_ids=[i.id] AND COUNT { (link)-[:EXTRACTED_FROM]->() }=1
          AND size(p.content)<=2048 AND size(m.content)<=2048
          AND a.source_message_ids=[p.id] AND b.source_message_ids=[m.id]
          AND a.subject=b.subject AND a.predicate=b.predicate AND a.object<>b.object
          AND a.invalidated_at IS NULL AND b.invalidated_at IS NULL
        MATCH (a)-[:HAS_IDENTITY_BINDING]->(x:IdentityFactBinding {identity_fact_role:'Subject'})
              -[:RESOLVES_TO]->(actor:Entity {owner_id:$ownerId})<-[:RESOLVES_TO]-
              (y:IdentityFactBinding {identity_fact_role:'Subject'})<-[:HAS_IDENTITY_BINDING]-(b)
        WHERE x.identity_source_ids=[p.id] AND y.identity_source_ids=[m.id]
          AND EXISTS {
              MATCH (link)-[:HAS_IDENTITY_BINDING]->(holder:IdentityFactBinding {identity_fact_role:'Object'})
                    -[:RESOLVES_TO]->(actor)
              WHERE holder.owner_id=$ownerId AND holder.owner_scope=$ownerScope AND holder.identity_source_ids=[i.id]
          }
          AND x.identity_decision_id <> y.identity_decision_id
          AND all(n IN [x,y] WHERE n.owner_id=$ownerId AND n.owner_scope=$ownerScope
              AND n.identity_decision_id IN [lookup IN $directory | lookup.decision])
        WITH a, b, p, m LIMIT 2
        WITH collect({first:a.id, second:b.id, prior:p.content, added:m.content}) AS ordered
        WHERE size(ordered)=1
        CALL () {
          {{statement}}
        }
        RETURN *
        """;

    // Lock the proposed predecessor before checking its versioned subject
    // binding, citation and position between introduction and addition.
    internal const string ReadAdditionBase = AdditionBase + "\n" + AdditionEvidence +
        "\nCALL () {\n" + ReadSubjects + "\n}\nRETURN * LIMIT 2";
    internal const string LockAdditionBase = AdditionBase +
        "\nSET f.mention_count=f.mention_count, p.content=p.content, c.user_id=c.user_id\n" + AdditionEvidence +
        "\nCALL () {\n" + Subjects + "\n}\nRETURN * LIMIT 2";
    private const string AdditionBase = """
        MATCH (f:Fact {id:$factId, owner_id:$ownerId})-[:EXTRACTED_FROM]->(p:Message)
              <-[:HAS_MESSAGE]-(c:Conversation {user_id:$ownerId})
        """;
    private const string AdditionEvidence = """
        WITH f,p,c
        WHERE f.owner_id=$ownerId AND f.subject=$name AND f.predicate=$predicate
          AND f.source_message_ids=[p.id] AND f.invalidated_at IS NULL AND f.derivation_key IS NULL
          AND f.valid_from IS NULL AND f.valid_until IS NULL AND f.occurred_on IS NULL
          AND f.created_at<=datetime($now) AND coalesce(f.valid_from_inferred,f.created_at)<=datetime($now)
          AND NOT EXISTS { (f)-[:SUPERSEDED_BY]->() } AND COUNT { (f)-[:EXTRACTED_FROM]->() }=1
          AND COUNT { (f)-[:HAS_IDENTITY_BINDING]->() }=1 AND c.user_id=$ownerId
          AND c.id=p.conversation_id AND size(p.content)<=2048
          AND EXISTS { (c)-[:HAS_MESSAGE]->(p)<-[:EXTRACTED_FROM]-(f) }
        MATCH (c)-[:HAS_MESSAGE]->(m:Message {id:$currentId}), (c)-[:HAS_MESSAGE]->(i:Message {id:$introId})
        """ + "\n" + ActivityOrder + "\n" + """
        WITH p.id AS message, p.content AS statement, f.object AS value, f.metadata AS citation
        """;

    internal const string ConsecutiveActivities = """
        MATCH (p:Message {id:$priorId})<-[:HAS_MESSAGE]-(c:Conversation {user_id:$ownerId})
              -[:HAS_MESSAGE]->(m:Message {id:$currentId}), (c)-[:HAS_MESSAGE]->(i:Message {id:$introId})
        """ + "\n" + ActivityOrder + "\nRETURN count(*)=1 AS adjacent";

    private const string ActivityOrder = Adjacent + "\n" + """
          AND i.conversation_id=c.id AND i.session_id=c.session_id AND i.timestamp<p.timestamp
          AND all(t IN [i,p,m] WHERE t.role='user' AND t.invalidated_at IS NULL
              AND size(coalesce(t.tool_call_ids,[]))=0 AND COUNT { ()-[:HAS_MESSAGE]->(t) }=1)
        """;

    // A confirmed withdrawal can justify keeping the role text only
    // while the two subjects still share the same original endpoints.
    internal const string EmbeddedWithdrawal = """
        MATCH (old:Fact {id:$oldId, owner_id:$ownerId})-[:SUPERSEDED_BY]->(f:Fact {owner_id:$ownerId}),
              (old)-[:EXTRACTED_FROM]->(p:Message {id:$priorId})<-[:HAS_MESSAGE]-
              (c:Conversation {id:$conversation, user_id:$ownerId})-[:HAS_MESSAGE]->(m:Message)<-[:EXTRACTED_FROM]-(f),
              (c)-[:HAS_MESSAGE]->(i:Message {id:$introId})<-[:EXTRACTED_FROM]-
              (role:Fact {id:$roleId, owner_id:$ownerId})
        """ + "\n" + ActivityOrder + "\n" + """
          AND c.session_id=$session AND p.content=$before AND i.content=$intro AND size(m.content)<=2048
          AND old.invalidated_at<=datetime($now) AND old.invalidated_reason='correction'
          AND f.invalidated_at IS NULL AND f.valid_until IS NULL AND f.created_at<=datetime($now)
          AND f.derivation_key IS NULL AND coalesce(f.valid_from,f.occurred_on,f.created_at)<=datetime($now)
          AND old.subject=$actor AND old.predicate=$verb AND old.object=$value AND old.metadata=$metadata
          AND f.subject=$actor AND f.predicate=$verb AND f.object<>$value AND size(f.metadata)<=4096
          AND COUNT { (old)-[:SUPERSEDED_BY]->() }=1 AND COUNT { ()-[:SUPERSEDED_BY]->(f) }=1
          AND NOT EXISTS { (f)-[:SUPERSEDED_BY]->() }
          AND role.subject=$source AND role.predicate=$label AND role.object=$actor
          AND role.invalidated_at IS NULL AND role.valid_until IS NULL AND size(role.metadata)<=4096
          AND role.derivation_key IS NULL AND coalesce(role.valid_from,role.occurred_on,role.created_at)<=datetime($now)
          AND NOT EXISTS { (role)-[:SUPERSEDED_BY]->() }
          AND role.source_message_ids=[i.id] AND old.source_message_ids=[p.id] AND f.source_message_ids=[m.id]
          AND all(t IN [old,f,role] WHERE COUNT { (t)-[:EXTRACTED_FROM]->() }=1)
          AND all(t IN [old,f] WHERE COUNT { (t)-[:HAS_IDENTITY_BINDING]->() }=1)
          AND all(t IN [p,m] WHERE COUNT { (t)<-[:EXTRACTED_FROM]-(:Fact {owner_id:$ownerId}) }=1)
        MATCH (role)-[:HAS_IDENTITY_BINDING]->(left:IdentityFactBinding {id:$left,identity_fact_role:'Subject'})
              -[:RESOLVES_TO]->(s:Entity {id:$sourceId,owner_id:$ownerId}),
              (role)-[:HAS_IDENTITY_BINDING]->(right:IdentityFactBinding {id:$right,identity_fact_role:'Object'})
              -[:RESOLVES_TO]->(a:Entity {id:$target,owner_id:$ownerId}),
              (old)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding {id:$binding,identity_fact_role:'Subject'})-[:RESOLVES_TO]->(a),
              (f)-[:HAS_IDENTITY_BINDING]->(next:IdentityFactBinding {identity_fact_role:'Subject'})-[:RESOLVES_TO]->(a)
        WHERE left.identity_source_ids=[i.id] AND right.identity_source_ids=[i.id]
          AND b.identity_source_ids=[p.id] AND next.identity_source_ids=[m.id]
          AND left.identity_decision_id=$leftDecision AND right.identity_decision_id=$rightDecision
          AND b.identity_decision_id=$priorDecision AND COUNT { (role)-[:HAS_IDENTITY_BINDING]->() }=2
          AND all(edge IN [left,right,b,next] WHERE edge.owner_scope=$scope AND edge.owner_id=$ownerId
              AND COUNT { (edge)-[:RESOLVES_TO]->() }=1 AND COUNT { (edge)-[:DECIDED_BY]->() }=1
              AND EXISTS {
                  MATCH (edge)-[:DECIDED_BY]->(d:IdentityDecision)-[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision)
                  WHERE all(node IN [d,v] WHERE node.owner_id=$ownerId AND node.owner_scope=$scope AND node.identity_revision=1)
                    AND d.id=edge.identity_decision_id AND d.identity_record_json=v.identity_record_json
                    AND size(d.identity_record_json)<=65536 AND NOT EXISTS { (d)-[:POSSIBLE_SAME_AS]->() }
              })
        MATCH (next)-[:DECIDED_BY]->(update:IdentityDecision),(b)-[:DECIDED_BY]->(earlier:IdentityDecision)
        WHERE earlier.identity_record_json=$original
        RETURN m.id AS root,m.content AS text,f.id AS fact,f.object AS value,f.metadata AS metadata,
               role.metadata AS introduction, next.id AS binding,update.id AS decision,update.identity_record_json AS payload
        LIMIT 2
        """;

    // A direct correction can supply a single activity only while the
    // actual supersession, its actor and both source statements still agree.
    internal const string KeyedCorrections = """
        WITH selected.id AS id, [entry IN checked | entry.decision] AS keys
        MATCH (old:Fact {owner_id:$ownerId})-[:SUPERSEDED_BY]->(f:Fact {id:id, owner_id:$ownerId})
        WHERE f.invalidated_at IS NULL AND old.invalidated_reason='correction' AND old.invalidated_at<=datetime($now)
          AND old.subject=f.subject AND old.predicate=f.predicate AND old.object<>f.object
          AND COUNT { (old)-[:SUPERSEDED_BY]->() }=1 AND COUNT { ()-[:SUPERSEDED_BY]->(f) }=1
        MATCH (old)-[:EXTRACTED_FROM]->(p:Message)<-[:HAS_MESSAGE]-(c:Conversation {user_id:$ownerId})
              -[:HAS_MESSAGE]->(m:Message)<-[:EXTRACTED_FROM]-(f)
        """ + "\n" + Adjacent + "\n" + """
          AND p.role='user' AND m.role='user' AND p.invalidated_at IS NULL AND m.invalidated_at IS NULL
          AND size(p.content)<=2048 AND size(m.content)<=2048
          AND old.source_message_ids=[p.id] AND f.source_message_ids=[m.id]
          AND COUNT { (old)-[:EXTRACTED_FROM]->() }<=64 AND COUNT { (f)-[:EXTRACTED_FROM]->() }=1
        MATCH (old)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding {identity_fact_role:'Subject'})
              -[:RESOLVES_TO]->(actor:Entity {owner_id:$ownerId})<-[:RESOLVES_TO]-
              (target:IdentityFactBinding {identity_fact_role:'Subject'})<-[:HAS_IDENTITY_BINDING]-(f),
              (b)-[:DECIDED_BY]->(d:IdentityDecision)-[:HAS_IDENTITY_REVISION]->(revision:IdentityDecisionRevision)
        WHERE target.identity_decision_id IN keys AND target.identity_source_ids=[m.id]
          AND b.identity_decision_id=d.id AND b.identity_source_ids=[p.id] AND b.identity_observed_surface=old.subject
          AND COUNT { (old)-[:HAS_IDENTITY_BINDING]->() } <= 64
          AND COUNT {
            MATCH (old)-[:HAS_IDENTITY_BINDING]->(other:IdentityFactBinding {identity_fact_role:'Subject'})
            WHERE coalesce(size(other.identity_source_ids), 0) = 0
               OR any(source IN other.identity_source_ids WHERE source IN old.source_message_ids)
          } = 1
          AND COUNT { (b)-[:RESOLVES_TO]->() }=1 AND COUNT { (b)-[:DECIDED_BY]->() }=1
          AND all(n IN [b,target,d,revision] WHERE n.owner_id=$ownerId AND n.owner_scope=$ownerScope)
          AND d.identity_revision=1 AND revision.identity_revision=1 AND revision.identity_record_json=d.identity_record_json
          AND NOT EXISTS { (d)-[:POSSIBLE_SAME_AS]->() } AND size(d.identity_record_json)<=65536
        WITH old, d, b, actor, target, p, m LIMIT 2
        RETURN collect({prior:old {.*, embedding:null}, payload:d.identity_record_json, binding:b.id, actor:actor.id,
            decision:target.identity_decision_id, previous:p.content, text:m.content}) AS corrections
        """;
}
