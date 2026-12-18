namespace AgentMemory.Neo4j.Queries;

/// <summary>
/// ILC-33: identity-aware recall for people. Only confirmed identities are followed: an open proposal (a decision that
/// still has POSSIBLE_SAME_AS candidates) is listed unconfirmed, so its name makes a namesake ambiguous, and its facts are
/// never read. No name similarity authorises a join.
/// </summary>
internal static class PersonDetailQueries
{
    // Start from the confirmed source. Bound raw adjacency before filtering,
    // just as the subsequent related-action proof does. A second possible
    // role or a truncated search cannot identify a unique candidate.
    internal const string BoundRole = $$"""
        MATCH (p:Entity {id:$sourceId, owner_id:$ownerId})
        WHERE toUpper(p.type)='PERSON' AND p.invalidated_at IS NULL AND p.merged_into IS NULL
        CALL (p) {
            MATCH (p)<-[:RESOLVES_TO]-(b:IdentityFactBinding {identity_fact_role:'Subject'})
                  <-[:HAS_IDENTITY_BINDING]-(f:Fact)
            WITH b, f LIMIT 65
            RETURN collect({binding:b, fact:f}) AS claims
        }
        WITH claims WHERE size(claims) <= 64
        UNWIND claims AS item
        WITH item.binding AS b, item.fact AS f
        MATCH (b)-[:DECIDED_BY]->(d:IdentityDecision)
        WHERE f.predicate_key=$role AND f.owner_id=$ownerId AND f.invalidated_at IS NULL
          AND f.created_at <= datetime($now) AND (f.valid_until IS NULL OR f.valid_until > datetime($now))
          AND coalesce(f.valid_from, f.occurred_on, f.created_at) <= datetime($now)
          AND b.identity_decision_id=d.id AND b.owner_scope=$ownerScope AND d.owner_scope=$ownerScope
          AND b.owner_id=$ownerId AND d.owner_id=$ownerId AND {{IdentityDecisionQueries.CurrentBinding}}
          AND NOT EXISTS { (d)-[:POSSIBLE_SAME_AS]->() }
        WITH DISTINCT f LIMIT 2
        RETURN f {.*,embedding:null} AS f
        """;

    // A role can fall outside the ranked page and outside both people's
    // details. Match only the requested direction and the actual ranked
    // subjects. Never use an unresolved role as positive evidence.
    public const string MatchingActionRoles = """
        UNWIND $ids AS id
        MATCH (a:Fact {id:id, owner_id:$ownerId})
        MATCH (r:Fact {owner_id:$ownerId, owner_key:a.owner_key, subject_key:$subject, object_key:a.subject_key})
        WHERE r.predicate_key IN $predicates AND r.invalidated_at IS NULL AND r.derivation_key IS NULL
          AND r.created_at<=datetime($now)
          AND coalesce(r.valid_from,r.occurred_on,r.valid_from_inferred,r.created_at)<=datetime($now)
          AND (r.valid_until IS NULL OR r.valid_until>datetime($now))
          AND NOT EXISTS { (r)-[:SUPERSEDED_BY]->() }
        RETURN DISTINCT id, r.id AS link LIMIT 65
        """;

    internal const string ContestedRoles = $$"""
        UNWIND $ids AS id
        MATCH (f:Fact {id:id, owner_id:$ownerId})
        WHERE {{CompetingRoleGuard.BeforeRole}}f{{CompetingRoleGuard.AfterRole}}
        RETURN DISTINCT f.id AS id
        """;

    // A hit on the relationship itself can bypass the walk to the holder.
    // Check both endpoint decisions against the CURRENT sources of the hit.
    // An unrelated incoming proposal about the same name does not invalidate
    // an existing binding. An open proposal on either binding's own decision does.
    // Activities under the same spelling independently require a settled
    // subject. An object binding cannot substitute for that subject.
    public const string SettledPersonHits = $$"""
        UNWIND ($roleIds + $activityIds) AS id
        MATCH (f:Fact {id:id, owner_id:$ownerId})
        WHERE f.invalidated_at IS NULL AND f.created_at <= datetime($now)
          AND coalesce(f.valid_from, f.occurred_on, f.valid_from_inferred, f.created_at) <= datetime($now)
          AND (f.valid_until IS NULL OR f.valid_until > datetime($now))
          AND COUNT { (f)-[:HAS_IDENTITY_BINDING]->() } <= 64
          AND size(f.source_message_ids) <= 64 AND COUNT { (f)-[:EXTRACTED_FROM]->() } <= 64
          AND (NOT f.id IN $roleIds OR NOT {{CompetingRoleGuard.BeforeRole}}f{{CompetingRoleGuard.AfterRole}})
        MATCH (f)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)
        WHERE {{IdentityDecisionQueries.CurrentBinding}}
          AND (f.id IN $roleIds OR b.identity_fact_role = 'Subject')
        WITH f, collect(b) AS bindings, CASE WHEN f.id IN $roleIds THEN 2 ELSE 1 END AS needed
        WHERE size(bindings) = needed
        UNWIND bindings AS binding
        MATCH (binding)-[:DECIDED_BY]->(d:IdentityDecision),
              (binding)-[:RESOLVES_TO]->(p:Entity {owner_id:$ownerId})
        WHERE all(n IN [binding,d] WHERE n.owner_id = $ownerId AND n.owner_scope = $ownerScope)
          AND binding.identity_decision_id = d.id AND NOT EXISTS { (d)-[:POSSIBLE_SAME_AS]->() }
          AND size(binding.identity_source_ids) <= 64
          AND COUNT { (binding)-[:DECIDED_BY]->() } = 1 AND COUNT { (binding)-[:RESOLVES_TO]->() } = 1
          AND binding.identity_observed_surface = CASE binding.identity_fact_role
              WHEN 'Subject' THEN f.subject WHEN 'Object' THEN f.object END
          AND toUpper(p.type) = 'PERSON' AND p.invalidated_at IS NULL AND p.merged_into IS NULL
        MATCH (d)-[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision {identity_revision:1})
        WHERE v.owner_id = $ownerId AND v.owner_scope = $ownerScope
          AND COUNT { (d)-[:HAS_IDENTITY_REVISION]->(:IdentityDecisionRevision {identity_revision:1}) } = 1
          AND size(v.identity_record_json) <= 65536
        WITH f, needed, binding, p, d, v,
             [(f)-[:EXTRACTED_FROM]->(m:Message)<-[:HAS_MESSAGE]-(c:Conversation {user_id:$ownerId})
              WHERE m.id IN binding.identity_source_ids AND m.role = 'user' AND m.invalidated_at IS NULL
                AND m.timestamp <= datetime($now) AND m.conversation_id = c.id
                AND COUNT { ()-[:HAS_MESSAGE]->(m) } = 1
              | {id:m.id, text:m.content}] AS roots
        WHERE size(roots) = size(binding.identity_source_ids)
          AND all(source IN binding.identity_source_ids WHERE single(root IN roots WHERE root.id = source))
          AND reduce(chars = 0, root IN roots | chars + size(root.text)) <= 65536
        WITH f, needed, count(DISTINCT binding.identity_fact_role) AS slots, count(DISTINCT p.id) AS people,
             count(DISTINCT d.id) AS decisions, collect({decision:d.id, observation:v.identity_record_json,
                 surface:binding.identity_observed_surface, roots:roots, person:p.id, slot:binding.identity_fact_role}) AS evidence
        WHERE slots = needed AND people = needed AND decisions = needed
        RETURN f {.*, embedding:null} AS f, evidence
        """;

    // The first pass only discovers which sources and prior actions to
    // recheck. The final statement reads the decision again with its binding.
    public const string SelectedPersonDecisions = """
        UNWIND $ids AS id
        MATCH (f:Fact {id:id, owner_id:$ownerId})-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)
              -[:DECIDED_BY]->(d:IdentityDecision {owner_id:$ownerId, owner_scope:$ownerScope})
        WHERE b.owner_id=$ownerId AND b.owner_scope=$ownerScope
          AND size(d.identity_record_json) <= 65536
          AND (b.identity_fact_role='Subject' OR id IN $roleIds)
        RETURN DISTINCT d.identity_record_json AS payload LIMIT 129
        """;

    public const string LivePersonHits = $$"""
        CALL () {
          UNWIND $sources AS s
          MATCH (c:Conversation {user_id:$ownerId})-[:HAS_MESSAGE]->(m:Message {id:s.id})
          WHERE m.content=s.text AND m.role='user' AND m.invalidated_at IS NULL
            AND m.timestamp <= datetime($now) AND m.conversation_id=c.id
            AND COUNT { ()-[:HAS_MESSAGE]->(m) }=1
          RETURN collect({i:s.index, seconds:m.timestamp.epochSeconds, nanos:m.timestamp.nanosecond}) AS live
        }
        CALL () {
          {{SettledPersonHits}}
        }
        WITH f, evidence, live
        UNWIND evidence AS e
        MATCH (d:IdentityDecision {id:e.decision, owner_id:$ownerId, owner_scope:$ownerScope})
        WHERE size(d.identity_record_json) <= 65536
        WITH f, evidence, live, collect(e {.*, latest:d.identity_record_json, version:d.identity_revision}) AS checked
        WHERE size(checked)=size(evidence)
        RETURN f, checked, live
        """;

    // An unfiled denial can contest the requested activity, never prove
    // a different actor. Keep the check in the source verification read.
    private const string DirectGuard = """
        CALL (f) {
          MATCH (claim:Fact)
          USING INDEX claim:Fact(subject_key, object_key, predicate_key, owner_key)
          WHERE f.id = $directId AND claim.subject_key = f.subject_key AND claim.object_key = f.object_key
            AND claim.predicate_key IN $denials AND claim.owner_key = f.owner_key
            AND claim.owner_id = $ownerId
          WITH claim LIMIT 65
          RETURN count(*) <= 64 AND count(CASE WHEN claim.invalidated_at IS NULL
            AND claim.created_at <= datetime($now)
            AND coalesce(claim.valid_from, claim.occurred_on, claim.valid_from_inferred, claim.created_at) <= datetime($now)
            AND (claim.valid_until IS NULL OR claim.valid_until > datetime($now))
            THEN 1 END) = 0 AS unopposed
        }
        WITH * WHERE unopposed
        RETURN *
        """;

    internal const string DirectHits = "CALL () {\n" + LivePersonHits + "\n}\n" + DirectGuard;
    internal const string DirectHitsWithCorrections = "CALL () {\n" + LivePersonHitsWithCorrections + "\n}\n" + DirectGuard;

    // Keep the correction edge, its sources and the selected activity in
    // the same read. A staged role proof must never outlive a retraction.
    internal const string LivePersonHitsWithCorrections = $$"""
        CALL () {
          {{LivePersonHits}}
        }
        WITH f AS selected, checked, live
        CALL (selected, checked) {
          {{SubjectReplacementQueries.KeyedCorrections}}
        }
        RETURN selected AS f, checked, live, corrections
        """;

    /// <summary>
    /// RECALL-NAMESAKE-LEAK: who each recalled fact (bound by identity, or linked by ABOUT) and message (MENTIONS) is about,
    /// live and in scope, with each entity's facts that say what it is and, for the caller's own entities only, up to four
    /// of its source messages. One statement.
    /// </summary>
    internal const string RecalledItemEntities = $$"""
        UNWIND $items AS item
        CALL {
          WITH item
          OPTIONAL MATCH (f:Fact {id: item.id})-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:RESOLVES_TO]->(holder:Entity)
          WHERE item.kind = 'fact' AND {{IdentityDecisionQueries.CurrentBinding}}
            AND (NOT $hasOwner OR f.owner_id = $ownerId OR ($includeShared AND f.owner_id IS NULL))
          OPTIONAL MATCH (linked:Fact {id: item.id})-[:ABOUT]->(a:Entity)
          WHERE item.kind = 'fact'
            AND (NOT $hasOwner OR linked.owner_id = $ownerId OR ($includeShared AND linked.owner_id IS NULL))
            AND NOT EXISTS { (linked)-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)-[:RESOLVES_TO]->(a) }
          OPTIONAL MATCH (:Message {id: item.id})-[:MENTIONS]->(n:Entity)
          WHERE item.kind = 'message'
          WITH collect(DISTINCT holder) + collect(DISTINCT a) + collect(DISTINCT n) AS found
          UNWIND found AS e
          RETURN DISTINCT e
        }
        WITH item.id AS itemId, e
        WHERE e.invalidated_at IS NULL AND e.merged_into IS NULL
          AND (NOT $hasOwner OR e.owner_id = $ownerId OR ($includeShared AND e.owner_id IS NULL))
        WITH collect({item: itemId, id: e.id}) AS pairs, collect(DISTINCT e)[..$maxEntities] AS entities
        UNWIND entities AS e
        CALL {
          WITH e
          OPTIONAL MATCH (f:Fact)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:RESOLVES_TO]->(e)
          WHERE f.invalidated_at IS NULL AND (NOT $hasOwner OR f.owner_id = $ownerId OR ($includeShared AND f.owner_id IS NULL))
            AND {{IdentityDecisionQueries.CurrentBinding}}
          RETURN f
          UNION
          WITH e
          OPTIONAL MATCH (f:Fact)-[:ABOUT]->(e)
          WHERE f.invalidated_at IS NULL AND (NOT $hasOwner OR f.owner_id = $ownerId OR ($includeShared AND f.owner_id IS NULL))
            AND NOT EXISTS { (f)-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)-[:RESOLVES_TO]->(e) }
          RETURN f
        }
        WITH pairs, e, f ORDER BY f.created_at DESC
        WITH pairs, e, [x IN collect(f) WHERE x IS NOT NULL][..16] AS facts
        CALL {
          WITH e
          OPTIONAL MATCH (m:Message) WHERE $hasOwner AND e.owner_id = $ownerId AND m.id IN coalesce(e.source_message_ids, [])[..4]
          RETURN [t IN collect(left(coalesce(m.content, ''), 1024)) WHERE t <> ''] AS texts
        }
        RETURN pairs, e {.id, .name, .type, .owner_id, .canonical_name, .description, .subtype,
                confidence: coalesce(e.confidence, 1.0), .created_at,
                aliases: coalesce(e.aliases, [])[..32], source_message_ids: coalesce(e.source_message_ids, [])[..32]} AS entity,
               coalesce(e.identity_surfaces, [])[..32] AS kept,
               [x IN facts | {subject: coalesce(x.subject, ''), predicate: coalesce(x.predicate, ''), object: coalesce(x.object, '')}] AS known,
               texts,
               // R9-JUDGE-IDENTITY: the others an open decision has not yet told apart from this entity, either way round.
               [(e)<-[:RESOLVES_TO]-(:IdentityDecision)-[:POSSIBLE_SAME_AS]->(o:Entity)
                    WHERE o.id <> e.id AND o.invalidated_at IS NULL AND o.merged_into IS NULL
                      AND (NOT $hasOwner OR o.owner_id = $ownerId OR ($includeShared AND o.owner_id IS NULL))
                    | o.name + ' (' + coalesce(o.type, '') + ')']
               + [(e)<-[:POSSIBLE_SAME_AS]-(:IdentityDecision)-[:RESOLVES_TO]->(o:Entity)
                    WHERE o.id <> e.id AND o.invalidated_at IS NULL AND o.merged_into IS NULL
                      AND (NOT $hasOwner OR o.owner_id = $ownerId OR ($includeShared AND o.owner_id IS NULL))
                    | o.name + ' (' + coalesce(o.type, '') + ')'] AS undecided
        """;

    // A repeat keeps the fact id and replaces its sources. Historical bindings stay for review.
    // Only a binding supported by a current source can establish a path or count toward its uniqueness.
    // The question names X. Only the fact already in context can establish X -> Y.
    // Inspect bounded adjacency lists, including competing claims outside the recalled
    // page. Refuse an incomplete list. No similarity or owner-wide name lookup here.
    internal static readonly string Related = RelatedQuery(false);
    internal static readonly string RelatedByBinding = RelatedQuery(true);
    internal static readonly string RelatedAction = RelatedQuery(false, includeRole: true);
    internal static readonly string RelatedActivities = RelatedQuery(false, includeRole: true, activities: true);
    internal static readonly string RelatedWithDeclaration = RelatedActivities.Replace(
        "size(details) >= 2", "size(details) >= 1", StringComparison.Ordinal);

    // Check the retired claim in the same read as the current actor, role and activity.
    internal static readonly string RelatedAfterCorrection = $$"""
        CALL () {
          {{RelatedWithDeclaration}}
        }
        CALL (details, proofs) {
          WITH details[0] AS selected, [p IN proofs WHERE p.id = details[0].id | p] AS checked
          {{SubjectReplacementQueries.KeyedCorrections}}
        }
        RETURN *
        """;

    // Follow the object edge once. The caller supplies no preferred person. Refuse an open proposal,
    // an unowned or missing holder, or a detail that merely shares the role's original observation.
    private const string ContestedObject = """
          AND y.id IN $targetIds AND y.id <> $sourceId AND toLower(y.name) = toLower(link.object)
          AND td.identity_revision = 1 AND sd.identity_revision = 1
          AND NOT EXISTS { (:IdentityDecision)-[:POSSIBLE_SAME_AS]->(y) }
          AND all(holder IN $targetIds WHERE EXISTS {
            MATCH (person:Entity {id:holder, owner_id:$ownerId})
            WHERE toUpper(person.type) = 'PERSON' AND person.invalidated_at IS NULL AND person.merged_into IS NULL
              AND toLower(person.name) = toLower(link.object)
              AND NOT EXISTS { (:IdentityDecision)-[:POSSIBLE_SAME_AS]->(person) }
              AND EXISTS {
                MATCH (person)<-[:RESOLVES_TO]-(proof:IdentityFactBinding)<-[:HAS_IDENTITY_BINDING]-(live:Fact),
                      (proof)-[:DECIDED_BY]->(decision:IdentityDecision)
                WHERE live.owner_id = $ownerId AND live.invalidated_at IS NULL
                  AND proof.owner_scope = $ownerScope AND decision.owner_scope = $ownerScope
                  AND proof.owner_id = $ownerId AND decision.owner_id = $ownerId
                  AND proof.identity_fact_role IN ['Subject','Object'] AND live.derivation_key IS NULL
                  AND live.created_at <= datetime($now)
                  AND coalesce(live.valid_from, live.occurred_on, live.created_at) <= datetime($now)
                  AND (live.valid_until IS NULL OR live.valid_until > datetime($now))
                  AND proof.identity_decision_id = decision.id
                  AND size(proof.identity_source_ids) > 0
                  AND all(source IN proof.identity_source_ids WHERE source IN live.source_message_ids)
                  AND NOT EXISTS { (decision)-[:POSSIBLE_SAME_AS]->() } }
          })
        """;

    // Keep every live competitor until the reader has checked the entire bounded result.
    private const string IndependentDetail =
        ", (d <> td AND d.identity_target_snapshot IS NOT NULL " +
        "AND none(source IN f.source_message_ids WHERE source IN link.source_message_ids)) AS independent";

    // Project the relationship just once, even with a full page of details.
    // Preserve the order used by ordinary related reads.
    private const string DetailOrder = " ORDER BY f.created_at DESC, f.predicate, f.object, f.id";
    private const string RoleAndDetails = "WITH link, f" + DetailOrder + """

        WITH link, collect(f {.*,embedding:null}) AS details
        // A withdrawal at either endpoint can arrive under another predicate
        // or spelling, without modifying the role or acquiring a binding.
        WHERE size($vetoSubjectKeys) <= 64 AND link.subject_key IN $sourceKeys
          AND link.object_key IN $holderKeys
        CALL (link) {
            MATCH (claim:Fact)
            USING INDEX claim:Fact(subject_key, object_key, predicate_key, owner_key)
            WHERE claim.subject_key IN $vetoSubjectKeys AND claim.object_key IS NOT NULL
              AND claim.predicate_key IS NOT NULL AND claim.owner_key = link.owner_key
              AND claim.owner_id = $ownerId
            WITH claim LIMIT 65
            RETURN collect(claim) AS claims
        }
        WITH link, details, claims WHERE size(claims) <= 64 AND link IN claims
        WITH link, details, [s IN claims WHERE s.invalidated_at IS NULL
              AND s.created_at <= datetime($now)
              AND coalesce(s.valid_from, s.occurred_on, s.created_at) <= datetime($now)
              AND (s.valid_until IS NULL OR s.valid_until > datetime($now)) | s] AS active
        // A second assertion can contest the role under another spelling.
        // Only bound details can supply an answer. Keep other holder predicates
        // for the same action conflict check without returning their values.
        WHERE all(s IN active WHERE s.predicate IS NOT NULL AND size(s.predicate) > 0 AND size(s.predicate) <= 128)
          AND none(s IN active WHERE s <> link AND s.subject_key IN $sourceKeys AND s.predicate_key = link.predicate_key)
        // The name page preceded this read. A changed set would mean that
        // the search for competing claims missed a spelling at one endpoint.
        MATCH (source:Entity {id:$sourceId, owner_id:$ownerId}), (holder:Entity {id:$targetId, owner_id:$ownerId})
        WHERE all(p IN [source,holder] WHERE p.invalidated_at IS NULL AND p.merged_into IS NULL
            AND size(coalesce(p.aliases, [])) <= 64 AND size(coalesce(p.identity_surfaces, [])) <= 64)

        """;

    private const string RoleProjection = """
        RETURN link {.id, .owner_id, .subject, .predicate, .object, .confidence, .created_at,
            .valid_from, .valid_until, .occurred_on, .invalidated_at, .valid_from_precision,
            .valid_until_precision, .occurred_on_precision, .source_message_ids, .metadata} AS role, details,
            [source.name] + coalesce(source.aliases, []) + coalesce(source.identity_surfaces, []) AS sourceNames,
            [holder.name] + coalesce(holder.aliases, []) + coalesce(holder.identity_surfaces, []) AS holderNames,
            [s IN active | s.predicate] AS predicates,
            [s IN active WHERE s.subject_key IN $holderKeys AND none(d IN details WHERE d.id = s.id)
               | s.predicate] AS unverified
        """;

    // Broad questions require the entire group and the original actor evidence
    // for every binding. Read only the live revision and a single owned user
    // source per fact. Return no partial group on overflow or incomplete proof.
    private const string ActivityProofs = """
        WITH link, details, active, source, holder
        WHERE size(details) >= 2 AND size(details) <= 8 AND source.name = link.subject AND holder.name = link.object
          AND all(p IN [source,holder] WHERE toUpper(p.type) = 'PERSON'
              AND NOT EXISTS { (:IdentityDecision)-[:POSSIBLE_SAME_AS]->(p) })
          AND all(detail IN details WHERE detail.subject = link.object AND detail.subject_key IN $holderKeys
              AND any(s IN active WHERE s.id = detail.id))
          AND all(s IN active WHERE NOT s.subject_key IN $holderKeys OR any(detail IN details WHERE s.id = detail.id))
        CALL (link, details) {
            MATCH (link)-[:EXTRACTED_FROM]->(intro:Message)
            UNWIND [link.id] + [item IN details | item.id] AS factId
            MATCH (claim:Fact {id:factId, owner_id:$ownerId})-[:EXTRACTED_FROM]->(m:Message)
                  <-[:HAS_MESSAGE]-(conversation:Conversation {user_id:$ownerId}),
                  (claim)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:RESOLVES_TO]->(p:Entity {owner_id:$ownerId}),
                  (b)-[:DECIDED_BY]->(d:IdentityDecision)-[:HAS_IDENTITY_REVISION]->(revision:IdentityDecisionRevision)
            WHERE m.role = 'user' AND m.invalidated_at IS NULL AND size(m.content) <= 2048
              AND m.timestamp <= datetime($now) AND m.conversation_id = conversation.id
              AND COUNT { ()-[:HAS_MESSAGE]->(m) } = 1 AND COUNT { (claim)-[:EXTRACTED_FROM]->() } = 1
              AND claim.source_message_ids = [m.id] AND b.identity_source_ids = [m.id]
              AND b.identity_observed_surface = CASE b.identity_fact_role WHEN 'Subject' THEN claim.subject
                  WHEN 'Object' THEN claim.object END
              AND coalesce(claim.valid_from, claim.occurred_on, claim.valid_from_inferred, claim.created_at) <= datetime($now)
              AND COUNT { (claim)-[:HAS_IDENTITY_BINDING]->() } = CASE WHEN claim = link THEN 2 ELSE 1 END
              AND COUNT { (b)-[:DECIDED_BY]->() } = 1 AND COUNT { (b)-[:RESOLVES_TO]->() } = 1
              AND b.identity_decision_id = d.id AND NOT EXISTS { (d)-[:POSSIBLE_SAME_AS]->() }
              AND all(n IN [b,d,revision] WHERE n.owner_id = $ownerId AND n.owner_scope = $ownerScope)
              AND revision.identity_revision = d.identity_revision AND revision.identity_record_json = d.identity_record_json
              AND size(d.identity_record_json) <= 32768
            WITH claim, b, d, p, m, intro LIMIT 11
            RETURN collect({id:claim.id, slot:b.identity_fact_role, entity:p.id, decision:d.id,
                binding:b.id, later:m.timestamp > intro.timestamp, snapshot:d.identity_target_snapshot,
                payload:d.identity_record_json, version:d.identity_revision, message:m.id, text:m.content}) AS proofs
        }
        WITH link, details, active, source, holder, proofs
        WHERE size(proofs) = size(details) + 2
        """;

    private static string RelatedQuery(bool byBinding, bool includeRole = false, bool activities = false) => $$"""
        MATCH (x:Entity {id:$sourceId, owner_id:$ownerId}), (link:Fact {id:$factId, owner_id:$ownerId})
        WHERE toUpper(x.type) = 'PERSON' AND x.invalidated_at IS NULL AND x.merged_into IS NULL
          AND link.derivation_key IS NULL AND link.predicate_key IS NOT NULL AND link.owner_key IS NOT NULL
          AND NOT {{CompetingRoleGuard.BeforeRole}}link{{CompetingRoleGuard.AfterRole}}
        // A second current role can veto this route even if extraction did not
        // bind its holder. Text alone never authorizes a route.
        CALL (link) {
            MATCH (other:Fact)
            USING INDEX other:Fact(subject_key, object_key, predicate_key, owner_key)
            WHERE other.subject_key = link.subject_key AND other.object_key IS NOT NULL
              AND other.predicate_key = link.predicate_key AND other.owner_key = link.owner_key
              AND other.owner_id = $ownerId
            WITH other LIMIT 65
            RETURN collect(other) AS literalClaims
        }
        WITH link, x, literalClaims
        WHERE size(literalClaims) <= 64 AND link IN literalClaims
          AND none(other IN literalClaims WHERE other <> link AND other.invalidated_at IS NULL
              AND other.created_at <= datetime($now)
              AND coalesce(other.valid_from, other.occurred_on, other.created_at) <= datetime($now)
              AND (other.valid_until IS NULL OR other.valid_until > datetime($now)))
        CALL (x) {
            MATCH (x)<-[:RESOLVES_TO]-(b:IdentityFactBinding {identity_fact_role:'Subject'})
                  <-[:HAS_IDENTITY_BINDING]-(claim:Fact)
            WITH b, claim LIMIT 65
            RETURN collect({binding:b, fact:claim}) AS claims
        }
        WITH link, claims WHERE size(claims) <= 64
        UNWIND claims AS item
        WITH link, item.binding AS a, item.fact AS claim
        WHERE claim.owner_id = $ownerId AND claim.predicate_key = link.predicate_key
          AND size(a.identity_source_ids) > 0 AND all(source IN a.identity_source_ids WHERE source IN claim.source_message_ids)
          AND claim.invalidated_at IS NULL AND claim.created_at <= datetime($now)
          AND coalesce(claim.valid_from, claim.occurred_on, claim.created_at) <= datetime($now)
          AND (claim.valid_until IS NULL OR claim.valid_until > datetime($now))
        WITH link, collect(claim) AS matches, collect(a) AS bindings
        WHERE size(matches) = 1 AND matches[0] = link
          AND COUNT { (link)-[:HAS_IDENTITY_BINDING]->() } <= 64
          AND COUNT { MATCH (link)-[:HAS_IDENTITY_BINDING]->(candidate)
                      WHERE size(candidate.identity_source_ids) > 0
                        AND all(source IN candidate.identity_source_ids WHERE source IN link.source_message_ids) } = 2
        WITH link, bindings[0] AS a
        MATCH (a)-[:DECIDED_BY]->(sd:IdentityDecision),
              (link)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding {identity_fact_role:'Object'}),
              (b)-[:DECIDED_BY]->(td:IdentityDecision),
              (b)-[:RESOLVES_TO]->(y:Entity {{(byBinding ? "{owner_id:$ownerId}" : "{id:$targetId, owner_id:$ownerId}")}})
        WHERE toUpper(y.type) = 'PERSON' AND y.invalidated_at IS NULL AND y.merged_into IS NULL
          AND size(b.identity_source_ids) > 0 AND all(source IN b.identity_source_ids WHERE source IN link.source_message_ids)
          AND a.identity_decision_id = sd.id AND b.identity_decision_id = td.id
          AND all(n IN [a,b,sd,td] WHERE n.owner_id = $ownerId AND n.owner_scope = $ownerScope)
          AND NOT EXISTS { (sd)-[:POSSIBLE_SAME_AS]->() }
          AND NOT EXISTS { (td)-[:POSSIBLE_SAME_AS]->() }
          AND COUNT { (a)-[:RESOLVES_TO]->() } = 1 AND COUNT { (b)-[:RESOLVES_TO]->() } = 1{{(byBinding ? "\n" + ContestedObject : "")}}
        CALL (y) {
            MATCH (y)<-[:RESOLVES_TO]-(c:IdentityFactBinding {identity_fact_role:'Subject'})
                  <-[:HAS_IDENTITY_BINDING]-(f:Fact)
            WITH c, f LIMIT 65
            RETURN collect({binding:c, fact:f}) AS details
        }
        WITH link, details{{(byBinding ? ", td" : "")}} WHERE size(details) <= 64
        UNWIND details AS item
        WITH link, item.binding AS c, item.fact AS f{{(byBinding ? ", td" : "")}}
        MATCH (c)-[:DECIDED_BY]->(d:IdentityDecision)
        WHERE c.identity_decision_id = d.id AND c.owner_id = $ownerId AND d.owner_id = $ownerId
          AND c.owner_scope = $ownerScope AND d.owner_scope = $ownerScope
          AND NOT EXISTS { (d)-[:POSSIBLE_SAME_AS]->() }
          AND COUNT { (c)-[:RESOLVES_TO]->() } = 1
          AND size(c.identity_source_ids) > 0 AND all(source IN c.identity_source_ids WHERE source IN f.source_message_ids)
          AND COUNT { (f)-[:HAS_IDENTITY_BINDING]->() } <= 64
          AND COUNT { MATCH (f)-[:HAS_IDENTITY_BINDING]->(candidate:IdentityFactBinding {identity_fact_role:'Subject'})
                      WHERE size(candidate.identity_source_ids) > 0
                        AND all(source IN candidate.identity_source_ids WHERE source IN f.source_message_ids) } = 1
          AND f.owner_id = $ownerId AND f.derivation_key IS NULL
          AND f.invalidated_at IS NULL AND f.created_at <= datetime($now)
          AND coalesce(f.valid_from, f.occurred_on, f.created_at) <= datetime($now)
          AND (f.valid_until IS NULL OR f.valid_until > datetime($now))
        {{(activities ? RoleAndDetails + ActivityProofs + "\n" + RoleProjection + ", proofs" :
            includeRole ? RoleAndDetails + RoleProjection : "RETURN f {.*,embedding:null} AS f" + (byBinding ? IndependentDetail : "") + DetailOrder)}}
        """;

    /// <summary>
    /// REV5-4: the people both reads see, defined once, so the light read never stops at a different person than the
    /// full read would: every live person in scope, without the observation of a decision confirmed as another person.
    /// </summary>
    private const string LivePeople = """
        CALL {
          // REV1-M4, REV2-2b: each scope is its own index seek on (owner, type), so the read reaches the owner's people
          // directly, never every entity the owner has. Types are written in upper case; these three spellings are read.
          // P231A-PART4: a scope's condition decides which spellings it seeks, none when it does not apply. Written beside
          // the seek, a parameter test runs after it: the unowned scope sought every person in the store for every owner's
          // read, and threw them away.
          UNWIND CASE WHEN $hasOwner THEN ['PERSON', 'Person', 'person'] ELSE [] END AS type
          MATCH (p:Entity {owner_id: $ownerId, type: type}) RETURN p
          UNION
          UNWIND CASE WHEN $hasOwner AND $includeShared THEN ['PERSON', 'Person', 'person'] ELSE [] END AS type
          MATCH (p:Entity {owner_key: '*', type: type}) RETURN p
          UNION
          UNWIND CASE WHEN $hasOwner THEN [] ELSE ['PERSON', 'Person', 'person'] END AS type
          MATCH (p:Entity {type: type}) RETURN p
        }
        WITH p WHERE p.invalidated_at IS NULL AND p.merged_into IS NULL
          AND NOT EXISTS {
            MATCH (o:IdentityDecision)-[:RESOLVES_TO]->(t:Entity)
            // P231A-PART4: the decision of this person's observation, sought by its unique key, and the entity it resolves to
            // compared as a node (by id, the entities' index was scanned instead). Left to the planner, index samples from a
            // smaller store made it scan every decision, or every entity, in the store for each person (160 million hits).
            USING INDEX o:IdentityDecision(owner_scope, identity_observation_key)
            WHERE p.identity_observation_key IS NOT NULL AND o.identity_observation_key=p.identity_observation_key
              AND o.owner_scope=CASE WHEN p.owner_id IS NULL THEN 'shared' ELSE 'owned:'+p.owner_id END
              AND t<>p AND NOT EXISTS { (o)-[:POSSIBLE_SAME_AS]->() } }
        """;

    /// <summary>
    /// REV2-2b: the names a person's bound facts used. An owned person keeps them (identity_surfaces, written as facts are
    /// bound); a shared person's are read through its bindings, by owner, so no owner's spelling sits on a shared node, and
    /// so is an owned person whose names were never kept (bound before 2.3.1 and not bound since), so no namesake is ever
    /// missed.
    /// </summary>
    private const string BoundNames = """
        CALL {
          WITH p
          WITH p WHERE p.owner_id IS NULL OR p.identity_surfaces IS NULL
          MATCH (p)<-[:RESOLVES_TO]-(b:IdentityFactBinding)
          WHERE NOT $hasOwner OR b.owner_id=$ownerId OR ($includeShared AND b.owner_id IS NULL)
          RETURN collect(DISTINCT b.identity_observed_surface) AS walked
        }
        WITH p, CASE WHEN p.owner_id IS NULL OR p.identity_surfaces IS NULL THEN walked ELSE p.identity_surfaces END AS bound
        """;

    /// <summary>
    /// Every live person in scope, the names they are known by and whether facts are bound to them through a decided
    /// identity (confirmed), bounded. A person with no bound facts is listed too, unconfirmed (PR260-F4): an entity-only
    /// open proposal or an entity written outside identity still makes its name ambiguous. The observation of a decision
    /// confirmed as another person is not a person of its own.
    /// </summary>
    public const string Identities = LivePeople + "\n" + """
        // REV2-2b: read no further than the bound (the caller names nobody from a full page).
        WITH p LIMIT $limit
        """ + "\n" + BoundNames + "\n" + "WITH p, bound, " + Confirmed + " AS confirmed\n" + "WITH p, confirmed, " + Spellings + """
         AS spellings
        // REV1-L12: spellings that differ only in case are one name (the first is kept, the primary name first). toString
        // because the planner cannot tell the collected names are strings.
        """ + "\nWITH p, confirmed, " + DistinctNames + """
         AS names
        RETURN p.id AS id, names[..32] AS surfaces, size(names) <= 32 AS complete, confirmed
        ORDER BY id
        """;

    /// <summary>
    /// Whether facts are bound to person <c>p</c> through a decided identity: <see cref="Identities"/> reads it for every
    /// person, <see cref="Named"/> for the candidates only.
    /// </summary>
    private const string Confirmed = $$"""
        EXISTS {
          MATCH (p)<-[:RESOLVES_TO]-(b:IdentityFactBinding)-[:DECIDED_BY]->(d:IdentityDecision)
          // P231A-PART4: compared as lists, the binding's decision cannot be looked up in the bindings' index, so the check
          // starts from this person. As two equalities it let the planner scan every binding in the store and join them
          // back, for each person (with index samples from a smaller store: minutes for 1,000 people).
          WHERE [b.identity_decision_id, b.owner_scope]=[d.id, d.owner_scope]
            AND EXISTS { MATCH (f:Fact)-[:HAS_IDENTITY_BINDING]->(b)
                         WHERE {{IdentityDecisionQueries.CurrentBinding}} }
            AND (NOT $hasOwner OR b.owner_id=$ownerId OR ($includeShared AND b.owner_id IS NULL))
            AND NOT EXISTS { (d)-[:POSSIBLE_SAME_AS]->() } }
        """;

    /// <summary>
    /// R9-QUESTION-RESOLVE: the holders of a contested name the question says, each with whether it is confirmed, its own
    /// live facts (bound or ABOUT, newest first, at most 16) and up to four of its source messages, from which recall reads
    /// what it is known as, and the other holders an open decision pairs it with. In name order; the id only between two
    /// holders of one name written in one turn, and no pick depends on the order.
    /// </summary>
    public const string Holders = """
        UNWIND $holderIds AS holderId
        MATCH (p:Entity {id: holderId})
        WHERE p.invalidated_at IS NULL AND p.merged_into IS NULL
          AND (NOT $hasOwner OR p.owner_id=$ownerId OR ($includeShared AND p.owner_id IS NULL))
        """ + "\nWITH p, " + Confirmed + " AS confirmed\n" + $$"""
        CALL {
          WITH p
          CALL {
            WITH p
            MATCH (f:Fact)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:RESOLVES_TO]->(p)
            WHERE {{IdentityDecisionQueries.CurrentBinding}}
            RETURN f
            UNION
            WITH p
            MATCH (f:Fact)-[:ABOUT]->(p)
            WHERE NOT EXISTS { (f)-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)-[:RESOLVES_TO]->(p) }
            RETURN f
          }
          WITH f WHERE f.invalidated_at IS NULL AND (NOT $hasOwner OR f.owner_id=$ownerId OR ($includeShared AND f.owner_id IS NULL))
          WITH f ORDER BY f.created_at DESC, toLower(f.subject), toLower(f.predicate), toLower(f.object), f.id LIMIT 16
          RETURN collect({subject: coalesce(f.subject, ''), predicate: coalesce(f.predicate, ''), object: coalesce(f.object, '')}) AS known
        }
        CALL {
          WITH p
          OPTIONAL MATCH (m:Message) WHERE $hasOwner AND p.owner_id = $ownerId AND m.id IN coalesce(p.source_message_ids, [])[..4]
            AND m.invalidated_at IS NULL
          WITH m ORDER BY m.timestamp, m.id
          RETURN [t IN collect(left(coalesce(m.content, ''), 1024)) WHERE t <> ''] AS texts
        }
        RETURN p {.id, .name, .type, .owner_id, .canonical_name, .description, .subtype, confidence: coalesce(p.confidence, 1.0),
                .created_at, aliases: coalesce(p.aliases, [])[..32], source_message_ids: coalesce(p.source_message_ids, [])[..32]} AS entity,
               confirmed, known, texts,
               [(p)<-[:RESOLVES_TO]-(:IdentityDecision)-[:POSSIBLE_SAME_AS]->(o:Entity) WHERE o.id IN $holderIds AND o.id <> p.id | o.id]
               + [(p)<-[:POSSIBLE_SAME_AS]-(:IdentityDecision)-[:RESOLVES_TO]->(o:Entity) WHERE o.id IN $holderIds AND o.id <> p.id | o.id] AS paired
        ORDER BY toLower(p.name), p.created_at, p.id
        """;

    /// <summary>Person <c>p</c>'s spellings: its name, its aliases and the names its bound facts used (<c>bound</c>).</summary>
    private const string Spellings = "[spelling IN [p.name] + coalesce(p.aliases, []) + bound WHERE spelling IS NOT NULL]";

    /// <summary><c>spellings</c> with those that differ only in case dropped, the first kept (REV1-L12).</summary>
    private const string DistinctNames = """
        [i IN range(0, size(spellings) - 1)
            WHERE NOT toLower(toString(spellings[i])) IN [j IN range(0, i - 1) | toLower(toString(spellings[j]))] | spellings[i]]
        """;

    /// <summary>
    /// PEOPLE-READ-FEWER: recall's first read of people. Every live person in scope with its names, as
    /// <see cref="Identities"/> lists them but without the confirmation, ordered by id; or, when the scope has
    /// <c>$limit</c> people or more, nobody and <c>reached</c>. The people are counted before any per-person work, so a
    /// large owner's read is the people index's seek and nothing else.
    /// </summary>
    public const string NamesPage = LivePeople + "\n" + """
        WITH p LIMIT $limit
        WITH collect(p) AS people
        CALL (people) {
          UNWIND CASE WHEN size(people) >= $limit THEN [] ELSE people END AS p
        """ + "\n" + BoundNames + "\n" + "WITH p, " + Spellings + " AS spellings\n" + "WITH p, " + DistinctNames + """
         AS names
          ORDER BY p.id
          RETURN collect({id: p.id, surfaces: names[..32], complete: size(names) <= 32}) AS rows
        }
        RETURN size(people) >= $limit AS reached, rows
        """;

    /// <summary>
    /// REV2-2: the first, light read: every spelling a live person in scope is known by (its name, its aliases, and the
    /// names facts bound to a person used), distinct, at most <c>$limit</c>. No decision checks; recall reads
    /// <see cref="Identities"/> only when one of these is in the question, or when this page comes back full.
    /// </summary>
    public const string Names = LivePeople + "\n" + """
        // REV4-1: no further than the people bound: with that many people nobody is named anyway.
        WITH p LIMIT $people
        """ + "\n" + BoundNames + "\n" + """
        UNWIND [p.name] + coalesce(p.aliases, []) + bound AS spelling
        WITH DISTINCT spelling WHERE spelling IS NOT NULL
        RETURN toString(spelling) AS spelling LIMIT $limit
        """;

    /// <summary>The live facts bound to the named people, newest first, taken in turn from each person.</summary>
    public const string Read = """
        UNWIND range(0,size($personIds)-1) AS personRank
        WITH personRank,$personIds[personRank] AS personId
        """ + "\n" + BoundFacts + "\n" + "RETURN f {.*,embedding:null} AS f";

    /// <summary>
    /// The facts <see cref="Read"/> returns, from the person at <c>personId</c> of rank <c>personRank</c> to the ordered,
    /// bounded <c>f</c> rows.
    /// </summary>
    private const string BoundFacts = $$"""
        MATCH (p:Entity {id:personId})
        WHERE toUpper(p.type)='PERSON' AND p.invalidated_at IS NULL AND p.merged_into IS NULL
          AND (NOT $hasOwner OR p.owner_id=$ownerId OR ($includeShared AND p.owner_id IS NULL))
        // P231A-PART4: the walk from the person to its bound facts alone in a subquery, the filters after it. Beside the
        // filters, the planner could start from every fact of the owner, when index samples made those filters look
        // selective (480,000 database hits for one person's facts). Alone, the person is the only cheap start.
        CALL {
          WITH p
          MATCH (f:Fact)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:DECIDED_BY]->(d:IdentityDecision),
                (b)-[:RESOLVES_TO]->(p)
          RETURN f, b, d
        }
        WITH personRank, f, b, d
        WHERE NOT f.id IN $excludeIds AND f.invalidated_at IS NULL
          AND (f.valid_until IS NULL OR f.valid_until >= datetime($now))
          AND (NOT $hasOwner OR f.owner_id=$ownerId OR ($includeShared AND f.owner_id IS NULL))
          AND [b.identity_decision_id, b.owner_scope]=[d.id, d.owner_scope]
          AND {{IdentityDecisionQueries.CurrentBinding}}
          AND b.owner_scope=CASE WHEN f.owner_id IS NULL THEN 'shared' ELSE 'owned:'+f.owner_id END
          AND ((f.owner_id IS NULL AND b.owner_id IS NULL AND d.owner_id IS NULL) OR
               (f.owner_id=b.owner_id AND f.owner_id=d.owner_id))
          AND NOT EXISTS { (d)-[:POSSIBLE_SAME_AS]->() }
        WITH personRank, f ORDER BY personRank, f.created_at DESC, toLower(f.subject), toLower(f.predicate), toLower(f.object), f.id
        WITH personRank, collect(DISTINCT f)[..$limit] AS bound
        UNWIND range(0,size(bound)-1) AS turn
        WITH bound[turn] AS f, min(turn*3+personRank) AS rank
        ORDER BY rank, toLower(f.subject), toLower(f.predicate), toLower(f.object), f.id LIMIT $limit
        """;

    /// <summary>
    /// PEOPLE-READ-FEWER: who a question names and their facts, in one read. Of <c>$candidateIds</c> (in the question's
    /// order), the first three people confirmed as <see cref="Identities"/> decides it, checked for these candidates only,
    /// as <c>named</c>; then their facts as <see cref="Read"/> reads them, as <c>facts</c>. One row, even when nobody is
    /// named.
    /// </summary>
    public const string Named = """
        UNWIND range(0,size($candidateIds)-1) AS candidateRank
        WITH candidateRank,$candidateIds[candidateRank] AS candidateId
        MATCH (p:Entity {id:candidateId})
        WHERE toUpper(p.type)='PERSON' AND p.invalidated_at IS NULL AND p.merged_into IS NULL
          AND (NOT $hasOwner OR p.owner_id=$ownerId OR ($includeShared AND p.owner_id IS NULL))
          AND
        """ + " " + Confirmed + "\n" + """
        WITH candidateRank, p.id AS id ORDER BY candidateRank LIMIT 3
        WITH collect(id) AS named
        CALL (named) {
          UNWIND range(0,size(named)-1) AS personRank
          WITH personRank,named[personRank] AS personId
        """ + "\n" + BoundFacts + "\n" + """
          RETURN collect(f {.*,embedding:null}) AS facts
        }
        RETURN named, facts
        """;
}
