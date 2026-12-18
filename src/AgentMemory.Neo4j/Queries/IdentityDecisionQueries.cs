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

    // Include existing receipts in the outer transaction's source check.
    // A changed writer policy or an omitted actor must not bypass replay.
    internal const string ValidateIngestionRoots = ValidateRoots + """
        , collect(COLLECT {
            MATCH (m)<-[:EXTRACTED_FROM]-(:Fact {owner_id:$ownerId})
                  -[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding {owner_id:$ownerId, identity_fact_role:'Subject'})
                  -[:DECIDED_BY]->(d:IdentityDecision {owner_id:$ownerId, owner_scope:$ownerScope})
                  -[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision {owner_id:$ownerId, identity_revision:1})
            WHERE sourceId IN b.identity_source_ids AND v.owner_scope=$ownerScope
                AND v.identity_record_json CONTAINS $addition
            RETURN DISTINCT {decision:d.id, root:sourceId, record:v.identity_record_json} AS payload LIMIT 3
            UNION
            MATCH (d:IdentityDecision {owner_id:$ownerId, owner_scope:$ownerScope})-[:HAS_IDENTITY_REVISION]->
                  (v:IdentityDecisionRevision {owner_id:$ownerId, identity_reassertion_root_id:sourceId})
            USING INDEX v:IdentityDecisionRevision(owner_id, identity_reassertion_root_id)
            WHERE v.owner_scope=$ownerScope AND v.identity_revision=1
                AND (v.identity_record_json CONTAINS $addition OR v.identity_record_json CONTAINS $embedded)
            RETURN DISTINCT {decision:d.id, root:sourceId, record:v.identity_record_json} AS payload LIMIT 3
        }) AS receipts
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

    // The original decision revision survives closing or deleting either
    // fact. A retry can have different writer output and no new observation.
    internal const string FamilyReceipts = """
        UNWIND $roots AS root
        MATCH (:Message {id:root})<-[:EXTRACTED_FROM]-(e:Entity {owner_id:$ownerId})
        MATCH (d:IdentityDecision {owner_scope:$ownerScope, identity_observation_key:e.identity_observation_key})
              -[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision {identity_revision:1, owner_scope:$ownerScope})
        WHERE e.identity_observation_key IS NOT NULL AND v.identity_record_json CONTAINS $receipt
        RETURN root, v.identity_record_json AS payload
        LIMIT 3
        """;

    // Either original person or the bound relationship can survive a
    // deletion. Check both discovery paths before an ordinary upsert.
    internal const string FamilyReceiptsBySource = """
        UNWIND $roots AS root
        CALL (root) {
          MATCH (:Message {id:root})<-[:EXTRACTED_FROM]-(e:Entity {owner_id:$ownerId})
          MATCH (d:IdentityDecision {owner_scope:$ownerScope, identity_observation_key:e.identity_observation_key})
          WHERE e.identity_observation_key IS NOT NULL
          RETURN d
          UNION
          MATCH (:Message {id:root})<-[:EXTRACTED_FROM]-(:Fact {owner_id:$ownerId})
            -[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding {owner_scope:$ownerScope})
            -[:DECIDED_BY]->(d:IdentityDecision {owner_scope:$ownerScope})
          WHERE b.identity_source_ids=[root]
          RETURN d
        }
        MATCH (d)-[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision {identity_revision:1, owner_scope:$ownerScope})
        WHERE v.identity_record_json CONTAINS $receipt
        RETURN root, v.identity_record_json AS payload
        LIMIT 3
        """;

    internal const string ReplayFamilyIntroduction = """
        MATCH (c:Conversation {user_id:$ownerId})-[:HAS_MESSAGE]->(m:Message {id:$root})
        SET c.user_id=c.user_id, m.content=m.content
        WITH c,m WHERE m.conversation_id=c.id AND m.role='user' AND m.content=$text
          AND m.invalidated_at IS NULL AND COUNT { ()-[:HAS_MESSAGE]->(m) }=1
        MATCH (r:Fact {owner_id:$ownerId, subject:$source, predicate:$role, object:$actor})-[:EXTRACTED_FROM]->(m),
              (a:Fact {owner_id:$ownerId, subject:$actor, predicate:$verb, object:$value})-[:EXTRACTED_FROM]->(m)
        SET r.mention_count=r.mention_count, a.mention_count=a.mention_count
        WITH m,r,a WHERE all(f IN [r,a] WHERE f.source_message_ids=[$root] AND f.invalidated_at IS NULL
            AND f.valid_until IS NULL AND f.derivation_key IS NULL AND NOT EXISTS { (f)-[:SUPERSEDED_BY]->() }
            AND COUNT { (f)-[:EXTRACTED_FROM]->() }=1)
          AND COUNT { (r)-[:HAS_IDENTITY_BINDING]->() }=2 AND COUNT { (a)-[:HAS_IDENTITY_BINDING]->() }=1
        MATCH (r)-[:HAS_IDENTITY_BINDING]->(s:IdentityFactBinding {identity_fact_role:'Subject'})-[:RESOLVES_TO]->(p:Entity {name:$source}),
              (r)-[:HAS_IDENTITY_BINDING]->(h:IdentityFactBinding {identity_fact_role:'Object'})-[:RESOLVES_TO]->(q:Entity {name:$actor}),
              (a)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding {identity_fact_role:'Subject'})-[:RESOLVES_TO]->(q)
        WHERE p<>q AND all(e IN [p,q] WHERE e.owner_id=$ownerId AND e.invalidated_at IS NULL AND e.merged_into IS NULL
            AND EXISTS { (e)-[:EXTRACTED_FROM]->(m) })
          AND all(x IN [s,h,b] WHERE x.owner_id=$ownerId AND x.identity_source_ids=[$root]
            AND COUNT { (x)-[:RESOLVES_TO]->() }=1 AND COUNT { (x)-[:DECIDED_BY]->() }=1)
          AND h.identity_decision_id=b.identity_decision_id
        RETURN p.id AS anchor, q.id AS actor, r.id AS relation, a.id AS activity,
               r.metadata AS roleCitation, a.metadata AS actionCitation
        LIMIT 2
        """;

    internal const string ReplayFamilyDeclaration = """
        MATCH (c:Conversation {user_id:$ownerId})-[:HAS_MESSAGE]->(m:Message {id:$root})
        SET c.user_id=c.user_id, m.content=m.content
        WITH c,m WHERE m.conversation_id=c.id AND m.role='user' AND m.content=$text
          AND m.invalidated_at IS NULL AND COUNT { ()-[:HAS_MESSAGE]->(m) }=1
          AND m.timestamp<=datetime($now) AND size(coalesce(m.tool_call_ids,[]))=0
        MATCH (r:Fact {owner_id:$ownerId, subject:$source, predicate:$role, object:$actor})-[:EXTRACTED_FROM]->(m)
        SET r.mention_count=r.mention_count
        WITH m,r WHERE r.source_message_ids=[$root] AND r.invalidated_at IS NULL AND r.derivation_key IS NULL
          AND r.created_at<=datetime($now) AND coalesce(r.valid_from_inferred,r.created_at)<=datetime($now)
          AND r.valid_from IS NULL AND r.occurred_on IS NULL AND r.valid_until IS NULL AND r.period_key=''
          AND COUNT { (r)-[:EXTRACTED_FROM]->() }=1 AND COUNT { (m)<-[:EXTRACTED_FROM]-(:Fact {owner_id:$ownerId}) }=1
        RETURN r.id AS id, r.metadata AS citation
        LIMIT 2
        """;

    internal const string LockFamilyDeclaration = RoleStatement + "\n" + """
          AND COUNT { ()-[:HAS_MESSAGE]->(m) }=1 AND m.timestamp<=datetime($now)
          AND size(coalesce(m.tool_call_ids,[]))=0 AS valid,
          EXISTS { (m)<-[:EXTRACTED_FROM]-(:Fact {owner_id:$ownerId}) }
          OR EXISTS {
            UNWIND $keys AS k
            MATCH (f:Fact {owner_id:$ownerId, subject_key:k.subject, predicate_key:k.predicate, object_key:k.value})
            WHERE f.period_key=''
          } AS collision
        """;

    internal const string LockFamilyIntroduction = RoleStatement + "\n" + """
          AND COUNT { ()-[:HAS_MESSAGE]->(m) } = 1 AND m.timestamp <= datetime($now) AS valid,
          EXISTS {
            UNWIND $keys AS k
            MATCH (f:Fact {owner_id:$ownerId, subject_key:k.subject, predicate_key:k.predicate, object_key:k.value})
            WHERE f.period_key='' AND coalesce(f.source_message_ids,[]) <> [$messageId]
          } AS collision
        """;

    // Both names are new. Include non-person types, canonical names, aliases
    // and the historical spellings on pre-surface-cache bindings. If any
    // part of this owner page exceeds the limit, decline the observation.
    internal const string FamilyIntroductionNames = """
        MATCH (p:Entity {owner_id:$ownerId})
        WHERE p.invalidated_at IS NULL AND p.merged_into IS NULL
        WITH p LIMIT $limit
        CALL (p) {
          WITH p WHERE p.identity_surfaces IS NULL
          MATCH (p)<-[:RESOLVES_TO]-(b:IdentityFactBinding {owner_id:$ownerId})
          WITH DISTINCT b.identity_observed_surface AS surface LIMIT 65
          RETURN collect(surface) AS older
        }
        WITH p, coalesce(p.identity_surfaces,older) AS bound
        WITH CASE WHEN p.name IS NOT NULL AND size(coalesce(p.aliases,[])) <= 64 AND size(bound) <= 64
          THEN [s IN [p.name,p.canonical_name] + coalesce(p.aliases,[]) + bound WHERE s IS NOT NULL] END AS names
        RETURN CASE WHEN all(s IN names WHERE size(s) <= 256) THEN names END AS names
        """;

    // Lock the actor's earlier action and both user turns before reading its
    // subject decision. A second live value for this predicate is ambiguous.
    internal const string LockPriorAction = """
        MATCH (f:Fact {owner_id:$ownerId, subject_key:$subjectKey, predicate_key:$predicateKey})
        WHERE f.invalidated_at IS NULL AND f.derivation_key IS NULL AND f.created_at <= datetime($now)
          AND coalesce(f.valid_from, f.occurred_on, f.valid_from_inferred, f.created_at) <= datetime($now)
          AND (f.valid_until IS NULL OR f.valid_until > datetime($now))
        WITH f LIMIT 2
        WITH collect(f) AS matches WHERE size(matches) = 1
        UNWIND matches AS f
        SET f.mention_count = f.mention_count
        WITH f
        WHERE f.owner_id = $ownerId AND f.subject = $name AND f.predicate = $predicate AND f.object = $value
          AND f.invalidated_at IS NULL AND f.derivation_key IS NULL AND size(f.source_message_ids) = 1
          AND f.created_at <= datetime($now)
          AND coalesce(f.valid_from, f.occurred_on, f.valid_from_inferred, f.created_at) <= datetime($now)
          AND (f.valid_until IS NULL OR f.valid_until > datetime($now))
        MATCH (f)-[:EXTRACTED_FROM]->(p:Message)<-[:HAS_MESSAGE]-(a:Conversation {user_id:$ownerId}),
              (m:Message {id:$currentId})<-[:HAS_MESSAGE]-(c:Conversation {user_id:$ownerId})
        WHERE f.source_message_ids = [p.id] AND p.id <> m.id AND a.id = p.conversation_id AND c.id = m.conversation_id
        SET a.user_id=a.user_id, c.user_id=c.user_id, p.content=p.content, m.content=m.content
        WITH f,p,m,a,c
        WHERE a.user_id = $ownerId AND c.user_id = $ownerId AND a.id = p.conversation_id AND c.id = m.conversation_id
          AND p.timestamp < m.timestamp AND m.timestamp <= datetime($now)
          AND p.role = 'user' AND m.role = 'user' AND p.invalidated_at IS NULL AND m.invalidated_at IS NULL
          AND size(p.content) <= 2048 AND m.content = $currentText
          AND COUNT { (f)-[:EXTRACTED_FROM]->() } = 1
          AND EXISTS { (a)-[:HAS_MESSAGE]->(p)<-[:EXTRACTED_FROM]-(f) }
          AND EXISTS { (c)-[:HAS_MESSAGE]->(m) }
          AND COUNT { ()-[:HAS_MESSAGE]->(p) } = 1 AND COUNT { ()-[:HAS_MESSAGE]->(m) } = 1
        RETURN f.id AS factId, p.id AS priorId, p.content AS priorText,
               CASE WHEN size(f.metadata)<=4096 THEN f.metadata END AS citation
        LIMIT 2
        """;

    // The person page cannot see a same-owner business or place. Check its
    // live spellings in the transaction before creating a missing person.
    internal const string LockNewHolderStatement = RoleStatement + "\n" + """
          AND NOT EXISTS {
            MATCH (e:Entity {owner_id:$ownerId})
            WHERE e.invalidated_at IS NULL AND e.merged_into IS NULL
              AND toUpper(coalesce(e.type,'')) <> 'PERSON'
              AND any(s IN [e.name,e.canonical_name] + coalesce(e.aliases,[]) + coalesce(e.identity_surfaces,[])
                      WHERE toLower(s) = $holderLower)
          } AS valid
        """;

    // Include unbound facts. Another spelling of the source may carry
    // a competing assertion even if only one identity has that name.
    internal const string ActiveRoleSubjects = """
        MATCH (f:Fact {owner_id:$ownerId})
        WHERE f.predicate_key IN $roles AND f.invalidated_at IS NULL AND f.created_at <= datetime($now)
          AND coalesce(f.valid_from, f.occurred_on, f.valid_from_inferred, f.created_at) <= datetime($now)
          AND (f.valid_until IS NULL OR f.valid_until > datetime($now))
        RETURN f.id AS id, f.predicate_key AS predicate, CASE WHEN size(f.subject) <= 256 THEN f.subject END AS subject
        LIMIT 65
        """;

    internal static readonly string ActiveRoleEndpoints = ActiveRoleSubjects.Replace(" END AS subject",
        " END AS subject, CASE WHEN size(f.object) <= 256 THEN f.object END AS holder", StringComparison.Ordinal);

    // A reverse reference cannot supply a missing predicate. Only one
    // current fact in the compatible family can nominate the role, even
    // when another possible holder has no activity or no binding.
    internal const string PriorFamilyRole = """
        MATCH (r:Fact {owner_id:$ownerId, subject_key:$subjectKey})
        WHERE r.predicate_key IN $roles AND r.invalidated_at IS NULL AND r.created_at <= datetime($now)
          AND coalesce(r.valid_from, r.occurred_on, r.valid_from_inferred, r.created_at) <= datetime($now)
          AND (r.valid_until IS NULL OR r.valid_until > datetime($now))
        RETURN r.predicate AS role, r.object=$name AS holder
        LIMIT 2
        """;

    // Recheck the second person's decision independently of the holder's.
    // A revoke, a newly compatible role or a change in message order
    // invalidates reliance on the later reference without rewriting history.
    internal const string ReciprocalReferences = """
        UNWIND $items AS item
        MATCH (d:IdentityDecision {id:item.reference,owner_id:$ownerId,owner_scope:$ownerScope})
              -[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision {identity_revision:1}),
              (r:Fact {id:item.role,owner_id:$ownerId})-[:EXTRACTED_FROM]->(prior:Message {id:item.earlier}),
              (later:Message {id:item.later})
        WHERE d.identity_revision=1 AND COUNT { (d)-[:HAS_IDENTITY_REVISION]->() }=1
          AND v.owner_id=$ownerId AND v.owner_scope=$ownerScope
          AND size(d.identity_record_json)<=65536 AND d.identity_record_json=v.identity_record_json
          AND prior.timestamp<later.timestamp AND later.timestamp<=datetime($now)
          AND r.subject=item.source AND r.object=item.actor AND r.predicate_key IN item.roles
          AND r.source_message_ids=[prior.id] AND r.invalidated_at IS NULL
          AND NOT EXISTS {
            MATCH (other:Fact {owner_id:$ownerId})
            WHERE other<>r AND other.invalidated_at IS NULL
              AND ((other.subject_key IN item.sources AND other.predicate_key IN item.roles)
                OR (other.subject_key IN item.actors AND other.predicate_key IN item.spoken
                  AND (other.object IS NULL OR other.object<>item.source)))
              AND other.created_at<=datetime($now)
              AND coalesce(other.valid_from,other.occurred_on,other.valid_from_inferred,other.created_at)<=datetime($now)
              AND (other.valid_until IS NULL OR other.valid_until>datetime($now))
          }
        RETURN item.index AS position, d.identity_record_json AS payload
        LIMIT 65
        """;

    // Nominate one role by the actor alone. The normal correction query
    // repeats uniqueness across all roles before touching either action.
    internal const string SolePreviousRole = """
        MATCH (r:Fact {owner_id:$ownerId, object_key:$key})
        WHERE r.predicate_key IN $roles AND r.invalidated_at IS NULL
          AND r.created_at <= datetime($now)
          AND coalesce(r.valid_from,r.occurred_on,r.valid_from_inferred,r.created_at) <= datetime($now)
          AND (r.valid_until IS NULL OR r.valid_until > datetime($now))
        RETURN r.predicate AS role
        LIMIT 2
        """;

    // The omitted endpoint must be unique before considering its evidence.
    // Include unbound alternatives. Reject a single intervening turn,
    // duplicate ownership, tied timestamps or moved messages. History
    // outside this interval cannot change the reference.
    private const string PreviousRoleRoots = $$"""
        UNWIND $items AS item
        CALL (item) {
          MATCH (r:Fact {owner_id:$ownerId, object_key:item.key})
          WHERE r.predicate_key IN item.roles AND r.invalidated_at IS NULL
            AND r.created_at <= datetime($now)
            AND coalesce(r.valid_from,r.occurred_on,r.valid_from_inferred,r.created_at) <= datetime($now)
            AND (r.valid_until IS NULL OR r.valid_until > datetime($now))
          WITH r LIMIT 2
          WITH collect(r) AS candidates WHERE size(candidates)=1
          RETURN head(candidates) AS r
        }
        MATCH (r)-[:EXTRACTED_FROM]->(p:Message)<-[:HAS_MESSAGE]-(c:Conversation {user_id:$ownerId})
              -[:HAS_MESSAGE]->(m:Message {id:item.later})
        WHERE r.object=item.name AND r.predicate=item.role AND size(r.subject)<=256
          AND r.source_message_ids=[p.id] AND r.derivation_key IS NULL
          AND NOT {{CompetingRoleGuard.BeforeRole}}r{{CompetingRoleGuard.AfterRole}}
          AND m<>p AND c.id=p.conversation_id AND c.id=m.conversation_id
          AND size(c.id)>0 AND size(c.id)<=4096 AND size(c.session_id)>0 AND size(c.session_id)<=4096
          AND c.session_id=p.session_id AND c.session_id=m.session_id
          AND m.role='user' AND p.role='user' AND p.timestamp < m.timestamp AND m.timestamp<=datetime($now)
          AND m.invalidated_at IS NULL AND p.invalidated_at IS NULL
          AND COUNT { (r)-[:EXTRACTED_FROM]->() }=1
          AND COUNT { ()-[:HAS_MESSAGE]->(p) }=1 AND COUNT { ()-[:HAS_MESSAGE]->(m) }=1
        """;

    internal const string PreviousRoles = PreviousRoleRoots + "\n" + """
          AND NOT EXISTS {
            MATCH (c)-[:HAS_MESSAGE]->(t:Message)
            WHERE t<>p AND t<>m AND
              (t.timestamp IS NULL OR (t.timestamp>=p.timestamp AND t.timestamp<=m.timestamp))
          }
        RETURN item.index AS position, r.subject AS source, r.id AS roleId, p.id AS earlier,
               c.id AS conversation, c.session_id AS session
        LIMIT 65
        """;

    // Select the role before the intervening statement. Neither its object
    // nor the supplied update target can disambiguate a person. Keep the
    // old statement as evidence after this correction closes its fact.
    internal const string PreviousRoleCorrections = PreviousRoleRoots + "\n" + """
        CALL (c,p,m) {
          MATCH (c)-[:HAS_MESSAGE]->(t:Message)
          WHERE t<>p AND t<>m AND
            (t.timestamp IS NULL OR (t.timestamp>=p.timestamp AND t.timestamp<=m.timestamp))
          WITH t LIMIT 2
          WITH collect(t) AS turns WHERE size(turns)=1
          RETURN head(turns) AS a
        }
        WITH item,r,c,p,m,a
        WHERE a.timestamp>p.timestamp AND a.timestamp<m.timestamp AND a.role='user'
          AND a.invalidated_at IS NULL AND a.session_id=c.session_id AND a.conversation_id=c.id
          AND COUNT { ()-[:HAS_MESSAGE]->(a) }=1 AND size(a.content)<=2048
          AND size(p.content)<=2048 AND size(m.content)<=2048
          AND COUNT { (a)<-[:EXTRACTED_FROM]-(:Fact {owner_id:$ownerId}) }=1
        MATCH (a)<-[:EXTRACTED_FROM]-(f:Fact {owner_id:$ownerId,subject:item.name})
              -[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding {identity_fact_role:'Subject'})
              -[:DECIDED_BY]->(d:IdentityDecision)
              -[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision {identity_revision:1}),
              (b)-[:RESOLVES_TO]->(h:Entity {owner_id:$ownerId}),
              (r)-[:HAS_IDENTITY_BINDING]->(o:IdentityFactBinding {identity_fact_role:'Object'})-[:RESOLVES_TO]->(h),
              (r)-[:HAS_IDENTITY_BINDING]->(s:IdentityFactBinding {identity_fact_role:'Subject'})
                -[:RESOLVES_TO]->(u:Entity {owner_id:$ownerId})
        WHERE f.predicate=item.verb AND f.source_message_ids=[a.id]
          AND (item.old IS NULL OR f.object=item.old) AND f.object<>item.replacement
          AND coalesce(f.valid_from_inferred,f.created_at)<=datetime($now)
          AND all(turn IN [p,a,m] WHERE size(coalesce(turn.tool_call_ids,[]))=0)
          AND f.derivation_key IS NULL AND f.created_at<=datetime($now) AND size(f.metadata)<=4096
          AND f.valid_from IS NULL AND f.valid_until IS NULL AND f.occurred_on IS NULL
          AND ((f.invalidated_at IS NULL AND NOT EXISTS { (f)-[:SUPERSEDED_BY]->() })
            OR (NOT item.requireLive AND f.invalidated_reason='correction' AND f.invalidated_at<=datetime($now)
              AND coalesce(f.valid_from_inferred,f.created_at)<=f.invalidated_at AND f.created_at<=f.invalidated_at
              AND COUNT { (f)-[:SUPERSEDED_BY]->() }=1
              AND COUNT { (m)<-[:EXTRACTED_FROM]-(:Fact {owner_id:$ownerId}) }=1
              AND EXISTS {
                MATCH (f)-[:SUPERSEDED_BY]->(next:Fact {owner_id:$ownerId})-[:EXTRACTED_FROM]->(m)
                WHERE next.subject=item.name AND next.predicate=item.verb AND next.source_message_ids=[m.id]
                  AND next.object=item.replacement AND next.invalidated_at IS NULL AND next.derivation_key IS NULL
                  AND COUNT { (next)-[:EXTRACTED_FROM]->() }=1 AND COUNT { (next)-[:HAS_IDENTITY_BINDING]->() }=1
                  AND EXISTS {
                    MATCH (next)-[:HAS_IDENTITY_BINDING]->(link:IdentityFactBinding {identity_fact_role:'Subject'})
                          -[:RESOLVES_TO]->(h)
                    WHERE link.owner_id=$ownerId AND link.owner_scope=$ownerScope AND link.identity_source_ids=[m.id]
                  }
              }))
          AND COUNT { (f)-[:EXTRACTED_FROM]->() }=1 AND COUNT { (f)-[:HAS_IDENTITY_BINDING]->() }=1
          AND COUNT { (b)-[:DECIDED_BY]->() }=1 AND COUNT { (b)-[:RESOLVES_TO]->() }=1
          AND COUNT { ()-[:HAS_IDENTITY_BINDING]->(b) }=1
          AND b.identity_source_ids=[a.id] AND b.identity_observed_surface=item.name
          AND b.identity_decision_id=d.id AND d.identity_revision=1
          AND COUNT { (d)-[:HAS_IDENTITY_REVISION]->() }=1 AND NOT EXISTS { (d)-[:POSSIBLE_SAME_AS]->() }
          AND all(n IN [b,d,v,s,o] WHERE n.owner_id=$ownerId AND n.owner_scope=$ownerScope)
          AND size(d.identity_record_json)<=65536 AND d.identity_record_json=v.identity_record_json
        RETURN item.index AS position, r.subject AS source, r.id AS roleId, p.id AS earlier,
               c.id AS conversation, c.session_id AS session, a.id AS middle, f.id AS factId,
               d.id AS decision, b.id AS binding, h.id AS actor, u.id AS origin, f.metadata AS citation,
               o.identity_decision_id AS holderDecision, s.identity_decision_id AS sourceDecision,
               d.identity_record_json AS payload, d.identity_target_snapshot AS snapshot, f.object AS oldValue,
               a.content AS statement, p.content AS declaration,
               m.content AS correction, [toString(p.timestamp),toString(a.timestamp),toString(m.timestamp)] AS times
        LIMIT 65
        """;

    // A named role can nominate one earlier activity. Confirm both facts,
    // their decisions, the direction and the two messages under lock before use.
    internal const string PriorRoleActivity = $$"""
        MATCH (r:Fact {owner_id:$ownerId, subject_key:$subjectKey, predicate_key:$predicateKey})
        WHERE r.subject=$source AND r.predicate=$role AND r.object=$name
          AND r.invalidated_at IS NULL AND r.derivation_key IS NULL AND r.created_at <= datetime($now)
          AND coalesce(r.valid_from, r.occurred_on, r.valid_from_inferred, r.created_at) <= datetime($now)
          AND (r.valid_until IS NULL OR r.valid_until > datetime($now))
          AND NOT {{CompetingRoleGuard.BeforeRole}}r{{CompetingRoleGuard.AfterRole}}
        MATCH (r)-[:EXTRACTED_FROM]->(p:Message)<-[:EXTRACTED_FROM]-(f:Fact {owner_id:$ownerId, subject:$name})
        WHERE f.invalidated_at IS NULL AND f.derivation_key IS NULL AND f.source_message_ids = [p.id]
          AND r.source_message_ids = [p.id] AND f.created_at <= datetime($now)
          AND EXISTS {
            MATCH (r)-[:HAS_IDENTITY_BINDING]->(o:IdentityFactBinding {identity_fact_role:'Object'})
            WHERE o.identity_observed_surface = $name
          }
          AND coalesce(f.valid_from, f.occurred_on, f.valid_from_inferred, f.created_at) <= datetime($now)
          AND (f.valid_until IS NULL OR f.valid_until > datetime($now))
          AND size(f.predicate) <= 128 AND size(f.object) <= 2048
        RETURN r.id AS roleId, f.id AS actionId, f.predicate AS verb, f.object AS value
        LIMIT 2
        """;

    // LockPriorAction has locked this exact fact and both user messages.
    // A standalone declaration must supply both of its own original bindings.
    internal const string DeclarationEndpoints = $$"""
        MATCH (r:Fact {id:$id, owner_id:$ownerId})
        WHERE COUNT { (r)-[:HAS_IDENTITY_BINDING]->() }=2
          AND NOT {{CompetingRoleGuard.BeforeRole}}r{{CompetingRoleGuard.AfterRole}}
          AND NOT EXISTS { (r)-[:SUPERSEDED_BY]->() }
        MATCH (r)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:DECIDED_BY]->(d:IdentityDecision),
              (b)-[:RESOLVES_TO]->(t:Entity {owner_id:$ownerId})
        WHERE all(n IN [b,d] WHERE n.owner_id=$ownerId AND n.owner_scope=$ownerScope)
          AND b.identity_source_ids=[$root] AND b.identity_decision_id=d.id AND d.identity_revision=1
          AND b.identity_observed_surface=t.name AND t.invalidated_at IS NULL AND t.merged_into IS NULL
          AND toUpper(t.type)='PERSON' AND size(d.identity_record_json)<=1048576
          AND COUNT { (b)-[:DECIDED_BY]->() }=1 AND COUNT { (b)-[:RESOLVES_TO]->() }=1
          AND COUNT { ()-[:HAS_IDENTITY_BINDING]->(b) }=1
          AND NOT EXISTS { (d)-[:POSSIBLE_SAME_AS]->() }
          AND EXISTS {
            MATCH (d)-[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision)
            WHERE v.owner_scope=$ownerScope AND v.owner_id=$ownerId AND v.identity_revision=1
              AND v.identity_record_json=d.identity_record_json
          }
        WITH b,d,t ORDER BY t.id
        SET t.name=t.name
        WITH b,d,t WHERE t.owner_id=$ownerId AND t.invalidated_at IS NULL AND t.merged_into IS NULL
          AND EXISTS { (b)-[:RESOLVES_TO]->(t) } AND b.identity_observed_surface=t.name
        RETURN b.id AS binding, b.identity_fact_role AS slot, d.id AS decision, t.id AS target,
               t.name AS name, d.identity_record_json AS payload
        LIMIT 3
        """;

    // The person page cannot rule out the same spelling on another type.
    // Check an otherwise supported prior action on confirmation, replay and broad recall.
    internal const string ActivityOtherNames = """
        MATCH (e:Entity {owner_id:$ownerId})
        WHERE e.invalidated_at IS NULL AND e.merged_into IS NULL
          AND toUpper(coalesce(e.type,'')) <> 'PERSON'
        WITH e LIMIT $limit
        WITH CASE WHEN e.name IS NOT NULL AND size(coalesce(e.aliases,[])) <= 64
                AND size(coalesce(e.identity_surfaces,[])) <= 64
            THEN [s IN [e.name,e.canonical_name] + coalesce(e.aliases,[]) + coalesce(e.identity_surfaces,[])
                WHERE s IS NOT NULL] END AS names
        RETURN CASE WHEN all(s IN names WHERE size(s) <= 256) THEN names END AS names
        """;

    // A second sentence can identify the subject through a role. Do not
    // infer the introducer from capitalization. Verify both bound endpoints
    // from the same user message as the action, under the owner lock.
    internal const string LockPriorIntroduction = $$"""
        MATCH (r:Fact {owner_id:$ownerId, subject_key:$subjectKey, predicate_key:$predicateKey})
        WHERE r.invalidated_at IS NULL AND r.derivation_key IS NULL AND r.created_at <= datetime($now)
          AND coalesce(r.valid_from, r.occurred_on, r.valid_from_inferred, r.created_at) <= datetime($now)
          AND (r.valid_until IS NULL OR r.valid_until > datetime($now))
        WITH r LIMIT 2
        WITH collect(r) AS roles WHERE size(roles) = 1
        UNWIND roles AS r
        SET r.mention_count = r.mention_count
        WITH r WHERE r.owner_id = $ownerId AND r.subject = $source AND r.predicate = $role AND r.object = $name
          AND r.source_message_ids = [$sourceId] AND r.invalidated_at IS NULL AND r.derivation_key IS NULL
          AND r.created_at <= datetime($now)
          AND coalesce(r.valid_from, r.occurred_on, r.valid_from_inferred, r.created_at) <= datetime($now)
          AND (r.valid_until IS NULL OR r.valid_until > datetime($now))
          AND COUNT { (r)-[:EXTRACTED_FROM]->() } = 1
          AND EXISTS { (r)-[:EXTRACTED_FROM]->(:Message {id:$sourceId}) }
          AND COUNT { (r)-[:HAS_IDENTITY_BINDING]->() } = 2
          AND NOT {{CompetingRoleGuard.BeforeRole}}r{{CompetingRoleGuard.AfterRole}}
        MATCH (r)-[:HAS_IDENTITY_BINDING]->(s:IdentityFactBinding {identity_fact_role:'Subject'}),
              (r)-[:HAS_IDENTITY_BINDING]->(o:IdentityFactBinding {identity_fact_role:'Object'}),
              (s)-[:RESOLVES_TO]->(a:Entity {owner_id:$ownerId, name:$source}),
              (o)-[:RESOLVES_TO]->(b:Entity {owner_id:$ownerId, id:$target}),
              (s)-[:DECIDED_BY]->(sd:IdentityDecision),
              (o)-[:DECIDED_BY]->(od:IdentityDecision {id:$decision})
        WHERE a <> b AND all(p IN [a,b] WHERE toUpper(p.type) = 'PERSON'
              AND p.invalidated_at IS NULL AND p.merged_into IS NULL)
          AND all(n IN [s,o,sd,od] WHERE n.owner_id = $ownerId AND n.owner_scope = $ownerScope)
          AND s.identity_decision_id = sd.id AND o.identity_decision_id = od.id
          AND s.identity_source_ids = [$sourceId] AND o.identity_source_ids = [$sourceId]
          AND all(x IN [s,o] WHERE COUNT { (x)-[:DECIDED_BY]->() } = 1 AND COUNT { (x)-[:RESOLVES_TO]->() } = 1)
          AND all(d IN [sd,od] WHERE d.identity_revision = 1 AND NOT EXISTS { (d)-[:POSSIBLE_SAME_AS]->() })
        RETURN r.id AS id, a.id AS source, sd.id AS decision, s.id AS subjectBinding, o.id AS objectBinding,
               CASE WHEN size(r.metadata)<=4096 THEN r.metadata END AS citation
        LIMIT 2
        """;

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

    // This observation deliberately has no binding. Register the source
    // now so re-extraction without a person cannot recreate the old fact.
    internal const string CreateWithPreservedActivity = Create + "\nSET r.identity_reassertion_root_id=$preservedRoot";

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

    // The role is still the exact, independently supported original claim.
    // The later source decision belongs to the new message alone.
    internal const string RepeatedRole = """
        MATCH (r:Fact {id:$roleId, owner_id:$ownerId}), (p:Fact {id:$priorId, owner_id:$ownerId}),
              (d:IdentityDecision {id:$sourceDecisionId, owner_id:$ownerId, owner_scope:$ownerScope})
        WHERE d.identity_revision=1 AND NOT EXISTS { (d)-[:POSSIBLE_SAME_AS]->() }
          AND r.source_message_ids=[$original] AND p.source_message_ids=[$original]
          AND r.invalidated_at IS NULL AND p.invalidated_at IS NULL
          AND r.period_key='' AND r.valid_from IS NULL AND r.valid_until IS NULL AND r.occurred_on IS NULL
          AND r.derivation_key IS NULL AND p.derivation_key IS NULL
        RETURN r, p, d.identity_record_json AS decision
        LIMIT 2
        """;

    // The first revision outlives a fact and its binding. The owner and
    // current message select candidates. Validate the typed receipt next.
    internal const string RoleReceiptForMessages = """
        UNWIND $sourceIds AS root
        MATCH (v:IdentityDecisionRevision {owner_id:$ownerId, identity_reassertion_root_id:root})
        USING INDEX v:IdentityDecisionRevision(owner_id, identity_reassertion_root_id)
        WHERE v.identity_revision=1 AND v.owner_scope=$ownerScope
        RETURN root, v.identity_record_json AS payload
        LIMIT 17
        """;

    // The first binding is later than the replay check, inside the same
    // transaction. Recording the root earlier would veto the initial write.
    internal const string ClaimRepeatedActivity = """
        MATCH (d:IdentityDecision {id:$decisionId, owner_id:$ownerId})-[:HAS_IDENTITY_REVISION]->
              (v:IdentityDecisionRevision {identity_revision:1, owner_id:$ownerId}),
              (f:Fact {id:$factId, owner_id:$ownerId})-[:EXTRACTED_FROM]->(:Message {id:$messageId})
        WHERE d.owner_scope=$ownerScope AND v.owner_scope=$ownerScope
          AND (v.identity_reassertion_root_id IS NULL OR ($additionRetry AND v.identity_reassertion_root_id=$messageId))
          AND f.invalidated_at IS NULL AND f.subject=$name AND f.source_message_ids=[$messageId]
        FOREACH (_ IN CASE WHEN v.identity_reassertion_root_id IS NULL THEN [1] ELSE [] END |
            SET v.identity_reassertion_root_id=$messageId)
        RETURN f
        """;

    // A pending actor cannot authorize reviving a previously closed role
    // through the normal present-tense fact merge.
    internal const string LockRepeatedRoleState = """
        MATCH (r:Fact {owner_id:$ownerId, subject_key:$subjectKey, predicate_key:$predicateKey,
                       object_key:$objectKey, period_key:''})
        WITH r LIMIT 2
        SET r.mention_count=r.mention_count
        RETURN r.id AS factId, r.owner_id=$ownerId AND r.invalidated_at IS NULL AND r.valid_until IS NULL
          AND NOT EXISTS { (r)-[:SUPERSEDED_BY]->() } AS active
        """;

    internal const string ReplayedRoleActivity = """
        MATCH (d:IdentityDecision {id:$decisionId, owner_scope:$ownerScope, owner_id:$ownerId})
              <-[:DECIDED_BY]-(b:IdentityFactBinding)<-[:HAS_IDENTITY_BINDING]-(f:Fact)
        WHERE b.owner_id=$ownerId AND b.owner_scope=$ownerScope AND f.owner_id=$ownerId
        WITH b,f LIMIT 2
        WITH collect({binding:b, fact:f}) AS candidates WHERE size(candidates)=1
        WITH candidates[0].binding AS b, candidates[0].fact AS f
        SET f.mention_count=f.mention_count
        WITH b,f
        WHERE b.identity_fact_role='Subject' AND b.identity_decision_id=$decisionId
          AND b.owner_id=$ownerId AND b.owner_scope=$ownerScope AND b.identity_source_ids=[$messageId]
          AND COUNT { (b)-[:DECIDED_BY]->() }=1 AND COUNT { ()-[:HAS_IDENTITY_BINDING]->(b) }=1
          AND b.identity_observed_surface=$name AND COUNT { (b)-[:RESOLVES_TO]->() }=1
          AND EXISTS { (b)-[:RESOLVES_TO]->(:Entity {id:$target, owner_id:$ownerId}) }
          AND f.owner_id=$ownerId AND f.invalidated_at IS NULL AND f.derivation_key IS NULL
          AND f.source_message_ids=[$messageId] AND f.subject=$name AND f.predicate=$verb AND f.object=$value
          AND f.period_key='' AND f.valid_from IS NULL AND f.valid_until IS NULL AND f.occurred_on IS NULL
          AND COUNT { (f)-[:EXTRACTED_FROM]->() }=1 AND EXISTS { (f)-[:EXTRACTED_FROM]->(:Message {id:$messageId}) }
          AND COUNT { (f)-[:HAS_IDENTITY_BINDING]->() }=1
        RETURN f, b.id AS bindingId
        LIMIT 2
        """;

    // The writer can omit a target or change the operation on retry.
    // Look up the original source before any natural-key fact write.
    internal const string RevisionSources = """
        UNWIND $roots AS root
        MATCH (:Message {id:root})<-[:EXTRACTED_FROM]-(f:Fact {owner_id:$owner})
              -[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding {identity_fact_role:'Subject', owner_scope:$scope})
              -[:DECIDED_BY]->(d:IdentityDecision {owner_scope:$scope})
              -[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision {owner_scope:$scope, identity_revision:1})
        WHERE root IN b.identity_source_ids AND (v.identity_record_json CONTAINS $receipt OR
            (f.invalidated_at IS NOT NULL AND v.identity_record_json CONTAINS $qualified))
        WITH root, f, b, d, v LIMIT 2
        SET f.mention_count=f.mention_count
        RETURN v.identity_record_json AS original, d.identity_record_json AS currentRecord, f.id AS factId,
               d.identity_target_snapshot AS snapshot, b.id AS binding,
               [(b)-[:RESOLVES_TO]->(p:Entity {owner_id:$owner}) | p.id] AS targets,
               f.owner_id=$owner AND b.owner_id=$owner AND d.owner_id=$owner AND v.owner_id=$owner
                   AND f.invalidated_at IS NULL AND f.source_message_ids=[root] AND f.valid_until IS NULL
                   AND COUNT { (f)-[:HAS_IDENTITY_BINDING]->() }=1
                   AND COUNT { (b)-[:DECIDED_BY]->() }=1 AND COUNT { (b)-[:RESOLVES_TO]->() }=1
                   AND NOT EXISTS { (f)-[:SUPERSEDED_BY]->() } AND COUNT { (f)-[:EXTRACTED_FROM]->() }=1 AS active
        """;

    // A soft invalidation can leave a node at the open merge key. A repeat
    // must not clear it. A historical binding alone cannot block a new fact.
    internal const string BoundActivityAtMergeKey = """
        MATCH (f:Fact {owner_id:$ownerId, subject_key:$subjectKey, predicate_key:$predicateKey,
                       object_key:$objectKey, period_key:''})
        SET f.mention_count=f.mention_count
        WITH f
        WHERE size(f.source_message_ids)=1 AND f.source_message_ids<>[$root]
        MATCH (f)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding {owner_id:$ownerId, owner_scope:$ownerScope,
            identity_fact_role:'Subject'})-[:RESOLVES_TO]->(:Entity {owner_id:$ownerId,type:'PERSON'}),
              (b)-[:DECIDED_BY]->(d:IdentityDecision {owner_id:$ownerId,owner_scope:$ownerScope})
        WHERE b.identity_source_ids=f.source_message_ids AND b.identity_decision_id=d.id
          AND NOT EXISTS { (d)-[:POSSIBLE_SAME_AS]->() }
        RETURN true AS present LIMIT 1
        """;

    internal const string QualifiedBindingFact = """
        MATCH (f:Fact {id: $factId, owner_id: $ownerId})
        WHERE f.invalidated_at IS NULL AND f.subject = $name AND f.source_message_ids = [$messageId]
        RETURN f
        """;

    // A named return needs its own full-name decision even after a
    // revoked observation stops competing in the live names page.
    internal const string DeclarationReferences = """
        UNWIND $items AS item
        MATCH (d:IdentityDecision {id:item.id, owner_scope:$ownerScope, owner_id:$ownerId})
              -[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision {identity_revision:1})
        WHERE d.identity_revision=1 AND COUNT { (d)-[:HAS_IDENTITY_REVISION]->() }=1
          AND v.owner_scope=$ownerScope AND v.owner_id=$ownerId
          AND size(d.identity_record_json)<=65536 AND d.identity_record_json=v.identity_record_json
          AND NOT EXISTS { (d)-[:POSSIBLE_SAME_AS]->() }
        RETURN item.index AS position, d.identity_record_json AS payload
        LIMIT 65
        """;

    // An ordinary retry of the original role must not revive a withdrawal.
    internal const string StaleDeclaration = """
        MATCH (f:Fact {owner_id:$owner,subject_key:$subject,predicate_key:$role,object_key:$holder})
        WHERE $root IN f.source_message_ids
        SET f.mention_count=f.mention_count
        RETURN f.invalidated_at IS NOT NULL OR EXISTS { (f)-[:SUPERSEDED_BY]->() } AS stale
        LIMIT 2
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
}
