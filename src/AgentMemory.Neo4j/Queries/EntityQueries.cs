using AgentMemory.Neo4j.Infrastructure;

namespace AgentMemory.Neo4j.Queries;

/// <summary>
/// Centralized Cypher queries for Entity operations.
/// Each constant or method corresponds to exactly one repository method in
/// <see cref="AgentMemory.Neo4j.Repositories.Neo4jEntityRepository"/>.
/// </summary>
internal static class EntityQueries
{
    // ── UpsertAsync ────────────────────────────────────────────────────

    /// <summary>Merge an entity by id, setting all properties on create/match.</summary>
    public const string Upsert = @"
            MERGE (e:Entity {id: $id})
            ON CREATE SET
                e.owner_id           = $ownerId,
                e.owner_key          = CASE WHEN $ownerId STARTS WITH '*' THEN '*' + $ownerId ELSE coalesce($ownerId, '*') END,
                e.name               = $name,
                e.canonical_name     = $canonicalName,
                e.type               = $type,
                e.subtype            = $subtype,
                e.description        = $description,
                e.confidence         = $confidence,
                e.aliases            = $aliases,
                e.attributes         = $attributes,
                e.source_message_ids = $sourceMessageIds,
                e.created_at         = datetime($createdAtUtc),
                e.metadata           = $metadata
            ON MATCH SET
                e.owner_key          = CASE WHEN e.owner_id STARTS WITH '*' THEN '*' + e.owner_id ELSE coalesce(e.owner_id, '*') END,
                e.name               = $name,
                e.canonical_name     = $canonicalName,
                e.type               = $type,
                e.subtype            = $subtype,
                e.description        = $description,
                e.confidence         = $confidence,
                e.aliases            = $aliases,
                e.attributes         = $attributes,
                e.source_message_ids = $sourceMessageIds,
                e.metadata           = $metadata,
                e.updated_at         = datetime()
            RETURN e";

    // ── GetByIdAsync ───────────────────────────────────────────────────

    /// <summary>Get a single entity by id.</summary>
    public const string GetById = "MATCH (e:Entity {id: $id}) RETURN e";

    // ── ApplyConfidenceDeltaAsync (entity feedback) ────────────────────

    /// <summary>
    /// Nudges an entity's confidence by <c>$delta</c> (positive or negative), clamped to [0,1], and
    /// stamps <c>updated_at</c>. Backs the entity-feedback surface (reinforce/penalize). Honors an
    /// optional owner/shared filter (R1) so feedback cannot mutate another owner's private entity;
    /// null owner ⇒ unscoped. Returns the node (no row ⇒ not found or out of scope).
    /// </summary>
    public static string ApplyConfidenceDelta(bool hasOwnerFilter, bool includeShared)
    {
        var owner = !hasOwnerFilter ? string.Empty
            : includeShared ? " AND (e.owner_id = $ownerId OR e.owner_id IS NULL)"
                            : " AND e.owner_id = $ownerId";
        return $@"
            MATCH (e:Entity {{id: $id}})
            WHERE true{owner}
            SET e.confidence = CASE
                    WHEN e.confidence + $delta > 1.0 THEN 1.0
                    WHEN e.confidence + $delta < 0.0 THEN 0.0
                    ELSE e.confidence + $delta END,
                e.updated_at = datetime()
            RETURN e";
    }

    // ── GetByNameAsync ─────────────────────────────────────────────────

    /// <summary>
    /// Builds the get-by-name query, optionally matching aliases, with an optional owner/shared
    /// filter (R1). Null owner ⇒ unscoped (today's behavior).
    /// </summary>
    public static string GetByName(bool includeAliases, bool hasOwnerFilter, bool includeShared)
    {
        var nameMatch = includeAliases
            ? "MATCH (e:Entity) WHERE (e.name = $name OR $name IN e.aliases)"
            : "MATCH (e:Entity) WHERE e.name = $name";
        var owner = !hasOwnerFilter ? string.Empty
            : includeShared ? " AND (e.owner_id = $ownerId OR e.owner_id IS NULL)"
                            : " AND e.owner_id = $ownerId";
        return $"{nameMatch}{owner} RETURN e";
    }

    // ── SearchByVectorAsync ────────────────────────────────────────────

    /// <summary>
    /// Vector similarity search on entity embeddings, with an optional owner/shared filter (R1).
    /// Over-fetches <paramref name="topK"/> candidates then LIMITs to <c>$limit</c> after filtering. When
    /// <paramref name="recencyRerank"/> is set (D1) the clamped ACT-R retention score is blended into the
    /// order key; when unset the query is byte-for-byte today's semantic-only ranking.
    /// </summary>
    /// <param name="ownerScan">
    /// <c>OwnerFirstEntityAndPreferenceSearch</c> (G-14 for entities): score this owner's own (and shared) entities
    /// directly instead of asking the global index; every clause after the head is the indexed query's. Requires
    /// <c>$ownerId</c>. False leaves the query byte-for-byte what it was.
    /// </param>
    public static string SearchByVector(
        bool hasOwnerFilter, bool includeShared, int topK, bool recencyRerank = false, bool omitEmbedding = false,
        bool filteredOwner = false, bool exactScore = false, bool ownerScan = false) =>
        VectorRerank.Finish(
            (ownerScan
                ? new CypherBuilder().WithOwnerScan("Entity", includeShared, "$embedding", "node")
                : (filteredOwner
                    // G-16: one owner key per search ($ownerKey), filtered inside the index.
                    ? new CypherBuilder().WithFilteredVectorSearch("Entity", "entity_embedding_owner_idx", "$embedding", "node", topK, "$ownerKey")
                    : new CypherBuilder().WithVectorSearch("entity_embedding_idx", "$embedding", "node", topK))
                    // R9-EXACT-VECTOR-SCORES: the exact cosine instead of the index's quantized score (Neo4jOptions.ExactVectorScores); the scan is exact already.
                    .WithExactScore("node", "$embedding", exactScore))
                .Where("score >= $minScore")
                .And("node.invalidated_at IS NULL")
                // RVW-FALLBACK-FORGOTTEN: a merge sets merged_into, not invalidated_at, so a merged-away entity was recalled.
                .And("node.merged_into IS NULL")
                .And(includeShared ? "(node.owner_id = $ownerId OR node.owner_id IS NULL)" : "node.owner_id = $ownerId", when: hasOwnerFilter && !filteredOwner && !ownerScan)
                .And("(($ownerKey = '*' AND node.owner_id IS NULL) OR ($ownerKey <> '*' AND node.owner_id = $ownerId))", when: filteredOwner),
            recencyRerank, omitEmbedding);

    /// <summary>Owner-first entity search: how many entities an owner holds, counted only up to <c>$cap</c> (one seek on <c>owner_id</c>).</summary>
    public const string CountOwnerEntitiesCapped = @"
            MATCH (e:Entity {owner_id: $ownerId})
            WITH e LIMIT $cap
            RETURN count(e) AS n";

    /// <summary>Owner-first entity search: how many shared entities exist, counted only up to <c>$cap</c> (one seek on <c>owner_key</c>).</summary>
    public const string CountSharedEntitiesCapped = @"
            MATCH (e:Entity {owner_key: '*'})
            WHERE e.owner_id IS NULL
            WITH e LIMIT $cap
            RETURN count(e) AS n";

    // ── Owner key backfill (36.9) ──────────────────────────────────────

    /// <summary>Sets the owner key on up to <c>$limit</c> entities written before it existed; returns how many.</summary>
    public const string BackfillOwnerKeys = @"
            MATCH (e:Entity)
            WHERE e.owner_key IS NULL OR (e.owner_id STARTS WITH '*' AND e.owner_key = e.owner_id)
            WITH e LIMIT $limit
            SET e.owner_key = CASE WHEN e.owner_id STARTS WITH '*' THEN '*' + e.owner_id ELSE coalesce(e.owner_id, '*') END
            RETURN count(e) AS updated";

    // ── GetByTypeAsync ─────────────────────────────────────────────────

    /// <summary>
    /// Get all entities of a given type, with an optional owner/shared filter (R1). This backs entity
    /// resolution: scoping the candidate set prevents one owner's incoming entity from resolving onto
    /// (and merging into) another owner's private entity — a cross-owner write-path leak. Null owner ⇒
    /// unscoped (single-tenant / admin behavior).
    /// </summary>
    public static string GetByType(bool hasOwnerFilter, bool includeShared)
    {
        // 36.9 (G-17). The shared half by owner_key = '*', a seek: owner_id IS NULL read every entity of the type.
        var owner = !hasOwnerFilter ? string.Empty
            : includeShared ? " AND (e.owner_id = $ownerId OR (e.owner_key = '*' AND e.owner_id IS NULL))"
                            : " AND e.owner_id = $ownerId";
        // Exclude soft-invalidated/superseded entities (R6-B): this is the entity-resolution candidate set,
        // so a re-extracted entity must not resolve onto (and merge into) a tombstoned node — which would
        // make the live re-assertion invisible. Mirrors the invalidated_at guard on SearchByVector.
        return $"MATCH (e:Entity {{type: $type}}) WHERE e.invalidated_at IS NULL{owner} RETURN e";
    }

    /// <summary>
    /// <see cref="GetByType"/> returning a property map WITHOUT the vector, so the server never reads it
    /// and the driver never transfers it (4 KB per entity at 1,024 dimensions). The projected keys are the
    /// ones <c>Neo4jEntityRepository.MapToEntity</c> reads (keep the two in step); list properties are
    /// coalesced because a projected missing property is a null value, not a missing key.
    /// </summary>
    /// <summary>
    /// The owner's live entity by name or alias (I-7): not merged away, not invalidated; case-insensitive
    /// on the stored name and aliases; an exact name first, then the most mentioned, then the id. The first two rows,
    /// each with its rank (<c>tier</c>: 0 for an exact name, 1 for an alias): two at the same rank are ambiguous and the
    /// repository resolves neither (#251).
    /// </summary>
    public const string FindLiveByName = @"
            MATCH (e:Entity {owner_id: $ownerId})
            WHERE e.merged_into IS NULL AND e.invalidated_at IS NULL
              AND ($type IS NULL OR toLower(e.type) = toLower($type))
              AND (toLower(e.name) = $nameLower OR any(a IN coalesce(e.aliases, []) WHERE toLower(a) = $nameLower))
            RETURN e, CASE WHEN toLower(e.name) = $nameLower THEN 0 ELSE 1 END AS tier
            ORDER BY tier, coalesce(e.mention_count, 1) DESC, e.id
            LIMIT 2";

    /// <summary>
    /// IDENTITY-CONFIRMED-ALIAS: the owner's live entities identity has seen under a name besides their own name and aliases
    /// (identity_surfaces: the names bound facts used, and the short forms confirmed references gave), case-insensitive.
    /// Not the observation of a decision confirmed as another entity (as the people reads leave it out). Owned only: no
    /// owner's spelling is kept on a shared node.
    /// </summary>
    public const string FindLiveBySeenName = @"
            MATCH (e:Entity {owner_id: $ownerId})
            WHERE e.merged_into IS NULL AND e.invalidated_at IS NULL AND e.identity_surfaces IS NOT NULL
              AND any(s IN e.identity_surfaces WHERE toLower(s) = $nameLower)
              AND NOT EXISTS {
                MATCH (o:IdentityDecision)-[:RESOLVES_TO]->(t:Entity)
                WHERE e.identity_observation_key IS NOT NULL AND o.identity_observation_key = e.identity_observation_key
                  AND o.owner_scope = 'owned:' + e.owner_id AND t.id <> e.id AND NOT EXISTS { (o)-[:POSSIBLE_SAME_AS]->() } }
            RETURN e
            ORDER BY coalesce(e.mention_count, 1) DESC, toLower(e.name), e.type, e.created_at, e.id
            LIMIT $limit";

    /// <summary>
    /// R9-RECORD: the owner's live entities a said name fits, best first. Tier 0 the pointer itself (a refused reference's
    /// entity), 1 the exact name, 2 an alias or a name identity saw it under, 3 a shared name word, 4 a person whose name
    /// word starts with the said words (three characters or more). Ties fall to content; the id decides only between entities
    /// of identical content (R9-DETERMINISTIC-ORDER). Owned only: an unresolved-mention record never names another owner's.
    /// </summary>
    public const string FindFitting = @"
            MATCH (e:Entity {owner_id: $ownerId})
            WHERE e.merged_into IS NULL AND e.invalidated_at IS NULL
              AND ($types IS NULL OR e.id = $pointer OR toUpper(e.type) IN $types)
            WITH e, split(toLower(e.name), ' ') AS words,
                 [a IN coalesce(e.aliases, []) + coalesce(e.identity_surfaces, []) | toLower(a)] AS others
            WITH e, CASE WHEN e.id = $pointer THEN 0 WHEN toLower(e.name) = $said THEN 1 WHEN $said IN others THEN 2
                         WHEN any(w IN $nameWords WHERE w IN words) THEN 3
                         WHEN toUpper(e.type) = 'PERSON' AND size($said) >= 3 AND any(w IN words WHERE w STARTS WITH $said) THEN 4 END AS tier
            WHERE tier IS NOT NULL
            RETURN e, tier
            ORDER BY tier, coalesce(e.mention_count, 1) DESC, toLower(e.name), e.type, e.created_at, e.id
            LIMIT $limit";

    /// <summary>
    /// <see cref="FindLiveByName"/> for a scope that includes shared memory: the owner's entity, else a shared one
    /// (owner_key '*', a seek). 38.6 review: a write without an owner reads shared-only, and the owner-only read found
    /// nothing, so a closed fact's edge never ended in a single-tenant store.
    /// </summary>
    public const string FindLiveByNameOrShared = @"
            CALL {
                MATCH (e:Entity {owner_id: $ownerId}) RETURN e
                UNION
                MATCH (e:Entity {owner_key: '*'}) WHERE e.owner_id IS NULL RETURN e
            }
            WITH e
            WHERE e.merged_into IS NULL AND e.invalidated_at IS NULL
              AND ($type IS NULL OR toLower(e.type) = toLower($type))
              AND (toLower(e.name) = $nameLower OR any(a IN coalesce(e.aliases, []) WHERE toLower(a) = $nameLower))
            RETURN e, CASE WHEN e.owner_id = $ownerId THEN 0 ELSE 2 END
                      + CASE WHEN toLower(e.name) = $nameLower THEN 0 ELSE 1 END AS tier
            ORDER BY tier, coalesce(e.mention_count, 1) DESC, e.id
            LIMIT 2";

    public static string GetByTypeWithoutEmbedding(bool hasOwnerFilter, bool includeShared)
    {
        // 36.9 (G-17). Same shared half as GetByType: the two back the same resolution and must agree.
        var owner = !hasOwnerFilter ? string.Empty
            : includeShared ? " AND (e.owner_id = $ownerId OR (e.owner_key = '*' AND e.owner_id IS NULL))"
                            : " AND e.owner_id = $ownerId";
        return $"MATCH (e:Entity {{type: $type}}) WHERE e.invalidated_at IS NULL{owner} "
            + "RETURN e {.id, .owner_id, .name, .canonical_name, .type, .subtype, .description, .confidence, "
            + ".location, aliases: coalesce(e.aliases, []), .attributes, "
            + "source_message_ids: coalesce(e.source_message_ids, []), .created_at, .updated_at, .metadata} AS e";
    }

    // ── SearchByNameAsync ──────────────────────────────────────────────

    /// <summary>
    /// Builds a case-insensitive name search query, optionally filtered by entity type and by an
    /// owner/shared scope (R1). When <paramref name="type"/> is non-null a WHERE condition on
    /// <c>e.type</c> is prepended. The name/canonical-name OR is parenthesized so the type and owner
    /// predicates AND correctly across it. Null owner ⇒ unscoped.
    /// </summary>
    public static string SearchByNameFiltered(string? type, bool hasOwnerFilter, bool includeShared) =>
        CypherBuilder.Match("(e:Entity)")
            .Where("e.type = $type", when: type is not null)
            .And("(toLower(e.name) CONTAINS toLower($name) OR toLower(e.canonical_name) CONTAINS toLower($name))")
            .And(includeShared ? "(e.owner_id = $ownerId OR e.owner_id IS NULL)" : "e.owner_id = $ownerId", when: hasOwnerFilter)
            .Return("e")
            .Build();

    // ── AddMentionAsync ────────────────────────────────────────────────

    /// <summary>Create MENTIONS relationship from Message to Entity.</summary>
    public const string AddMention = @"
            MATCH (m:Message {id: $messageId})
            MATCH (e:Entity {id: $entityId})
            MERGE (m)-[r:MENTIONS]->(e)
            ON CREATE SET r.confidence = $confidence, r.start_pos = $startPos, r.end_pos = $endPos, r.context = $context, r.created_at = datetime()";

    // ── AddMentionsBatchAsync ──────────────────────────────────────────

    /// <summary>Batch create MENTIONS relationships from a Message to multiple Entities.</summary>
    public const string AddMentionsBatch = @"
            MATCH (m:Message {id: $messageId})
            UNWIND $entityIds AS eid
            MATCH (e:Entity {id: eid})
            MERGE (m)-[r:MENTIONS]->(e)
            ON CREATE SET r.confidence = $confidence, r.created_at = datetime()";

    // ── AddSameAsRelationshipAsync ─────────────────────────────────────

    /// <summary>Merge SAME_AS relationship between two entities with confidence tracking.</summary>
    public const string AddSameAs = @"
            MATCH (e1:Entity {id: $entityId1})
            MATCH (e2:Entity {id: $entityId2})
            MERGE (e1)-[r:SAME_AS]->(e2)
            ON CREATE SET r.confidence = $confidence, r.match_type = $matchType, r.created_at = datetime(), r.status = $status
            ON MATCH SET r.confidence = CASE WHEN $confidence > r.confidence THEN $confidence ELSE r.confidence END, r.updated_at = datetime()";

    // ── GetSameAsEntitiesAsync ──────────────────────────────────────────

    /// <summary>Get all entities linked by SAME_AS to a given entity.</summary>
    public const string GetSameAsEntities = @"
            MATCH (e:Entity {id: $entityId})-[r:SAME_AS]-(other:Entity)
            RETURN other, r.confidence AS confidence, r.match_type AS matchType";

    // ── UpsertBatchAsync ───────────────────────────────────────────────

    /// <summary>Batch merge entities by id via UNWIND.</summary>
    public const string UpsertBatch = @"
            UNWIND $items AS item
            MERGE (e:Entity {id: item.id})
            ON CREATE SET
                e.owner_id           = item.owner_id,
                e.owner_key          = CASE WHEN item.owner_id STARTS WITH '*' THEN '*' + item.owner_id ELSE coalesce(item.owner_id, '*') END,
                e.name               = item.name,
                e.canonical_name     = item.canonical_name,
                e.type               = item.type,
                e.subtype            = item.subtype,
                e.description        = item.description,
                e.confidence         = item.confidence,
                e.aliases            = item.aliases,
                e.attributes         = item.attributes,
                e.source_message_ids = item.source_message_ids,
                e.created_at         = datetime(item.created_at),
                e.metadata           = item.metadata
            ON MATCH SET
                e.owner_key          = CASE WHEN e.owner_id STARTS WITH '*' THEN '*' + e.owner_id ELSE coalesce(e.owner_id, '*') END,
                e.name               = item.name,
                e.canonical_name     = item.canonical_name,
                e.type               = item.type,
                e.subtype            = item.subtype,
                e.description        = item.description,
                e.confidence         = item.confidence,
                e.aliases            = item.aliases,
                e.attributes         = item.attributes,
                e.source_message_ids = item.source_message_ids,
                e.metadata           = item.metadata,
                e.updated_at         = datetime()
            RETURN e";

    // ── CreateExtractedFromRelationshipAsync ────────────────────────────

    /// <summary>Merge EXTRACTED_FROM with optional confidence/position metadata.</summary>
    public const string CreateExtractedFrom = @"
                MATCH (e:Entity {id: $entityId}), (m:Message {id: $messageId})
                MERGE (e)-[r:EXTRACTED_FROM]->(m)
                ON CREATE SET r.confidence = $confidence, r.start_pos = $startPos, r.end_pos = $endPos, r.context = $context, r.created_at = datetime()
                ON MATCH SET r.confidence = CASE WHEN $confidence IS NOT NULL AND ($confidence > r.confidence OR r.confidence IS NULL) THEN $confidence ELSE r.confidence END";

    // ── MergeEntitiesAsync ─────────────────────────────────────────────

    /// <summary>
    /// Merge a source entity into a target entity, transferring relationships and aliases. Moves MENTIONS
    /// (message provenance), SAME_AS (dedup links), facts' <c>ABOUT</c> links, and all typed <c>RELATED_TO</c> relationships — both
    /// outgoing and incoming, with every property (incl. the stable relationship id) preserved — from the
    /// source onto the target. The merge is non-destructive: only edges that would collapse into a
    /// target→target self-loop are dropped; every real relationship is re-pointed, never discarded (duplicate
    /// same-typed edges are left for the consolidation layer, so temporally-distinct facts survive). When
    /// scoped (R1) BOTH source and target must be the owner's own (or shared), and only the owner's own (or
    /// shared) RELATED_TO edges are moved — so a merge can never reach across the isolation boundary into
    /// another owner's entity or relationship. Null scope ⇒ unscoped (admin). A self-merge
    /// (source id == target id) is guarded as a no-op by the repository.
    /// </summary>
    public static string MergeEntities(bool hasOwnerFilter, bool includeShared)
    {
        var guard = !hasOwnerFilter ? string.Empty
            : includeShared
                ? "WHERE (source.owner_id = $ownerId OR source.owner_id IS NULL) AND (target.owner_id = $ownerId OR target.owner_id IS NULL)\n            "
                : "WHERE source.owner_id = $ownerId AND target.owner_id = $ownerId\n            ";
        // Owner/shared filter for the RELATED_TO EDGE itself (edges carry their own owner_id). A scoped merge
        // must only move/delete IN-SCOPE edges, so another owner's relationship on a shared entity is left
        // untouched — consistent with RelationshipQueries applying the owner filter to scoped relationship reads.
        var edgeGuard = !hasOwnerFilter ? string.Empty
            : includeShared
                ? "WHERE (r.owner_id = $ownerId OR r.owner_id IS NULL)\n                "
                : "WHERE r.owner_id = $ownerId\n                ";
        // F8 (40.60). The same rule for the facts whose ABOUT link moves: only the owner's own (or shared) ones.
        var factGuard = !hasOwnerFilter ? string.Empty
            : includeShared
                ? "WHERE (f.owner_id = $ownerId OR f.owner_id IS NULL)\n                "
                : "WHERE f.owner_id = $ownerId\n                ";
        // WIRING-AUDIT W5. Unresolved-mention records are always owned: a scoped merge moves only the owner's own.
        var recordGuard = !hasOwnerFilter ? string.Empty
            : "AND u.owner_scope = 'owned:' + $ownerId AND u.owner_id = $ownerId\n                ";
        return @"
            MATCH (source:Entity {id: $sourceEntityId})
            MATCH (target:Entity {id: $targetEntityId})
            " + guard + @"CALL (source, target) {
                MATCH (source)<-[:MENTIONS]-(m:Message)
                WHERE NOT (m)-[:MENTIONS]->(target)
                MERGE (m)-[:MENTIONS]->(target)
                RETURN count(*) AS mentionsTransferred
            }
            CALL (source, target) {
                MATCH (source)-[r:SAME_AS]-(other:Entity)
                WHERE other <> target AND NOT (target)-[:SAME_AS]-(other)
                MERGE (target)-[:SAME_AS {confidence: r.confidence, match_type: r.match_type, created_at: datetime()}]-(other)
                RETURN count(*) AS sameAsTransferred
            }
            // Re-point OUTGOING typed relationships: (source)-[RELATED_TO]->(x) ⇒ (target)-[RELATED_TO]->(x).
            // RELATED_TO is a single fixed edge type carrying the semantic relation as the relation_type
            // property, so every typed rel moves in pure Cypher (no APOC): recreate on target preserving every
            // property (incl. the stable id) via properties(r), then delete the source edge. The ONLY edges
            // dropped are those that would collapse into a self-loop (other end is target or source) — every
            // real relationship is re-pointed, never discarded, so no fact/provenance/temporal history is lost.
            // Duplicate same-typed edges are intentionally left for the dedup/consolidation layer: the merge is
            // deliberately NON-DESTRUCTIVE (matching the library's soft-invalidate model — it never hard-deletes
            // a real relationship, so temporally-distinct facts and their ids survive).
            CALL (source, target) {
                MATCH (source)-[r:RELATED_TO]->(x:Entity)
                " + edgeGuard + @"FOREACH (_ IN CASE WHEN x <> target AND x <> source THEN [1] ELSE [] END |
                    CREATE (target)-[nr:RELATED_TO]->(x)
                    SET nr = properties(r), nr.source_entity_id = target.id, nr.updated_at = datetime()
                )
                DELETE r
                RETURN count(r) AS relatedOutgoingMoved
            }
            // Re-point INCOMING typed relationships: (y)-[RELATED_TO]->(source) ⇒ (y)-[RELATED_TO]->(target).
            CALL (source, target) {
                MATCH (y:Entity)-[r:RELATED_TO]->(source)
                " + edgeGuard + @"FOREACH (_ IN CASE WHEN y <> target AND y <> source THEN [1] ELSE [] END |
                    CREATE (y)-[nr:RELATED_TO]->(target)
                    SET nr = properties(r), nr.target_entity_id = target.id, nr.updated_at = datetime()
                )
                DELETE r
                RETURN count(r) AS relatedIncomingMoved
            }
            // F8 (40.60). Facts linked to the source (LinkFactsToEntities writes (:Fact)-[:ABOUT]->(:Entity)) follow it.
            // Left behind, they hung from an entity every live read skips (merged_into), so identity expansion and the
            // structural re-ranker lost them, and a module linking to the person would too.
            CALL (source, target) {
                MATCH (f:Fact)-[r:ABOUT]->(source)
                " + factGuard + @"MERGE (f)-[:ABOUT]->(target)
                DELETE r
                RETURN count(r) AS aboutMoved
            }
            // P231-A F1. What identity resolved to the merged person follows it, as its facts do: the fact bindings (left behind,
            // their facts dropped out of person details) and the decisions (identity keeps a connection between two decisions,
            // so left behind, the survivor lost every connection identity had observed: F1b). Only in-scope ones move, by the
            // facts' rule.
            CALL (source, target) {
                MATCH (b)-[r:RESOLVES_TO]->(source)
                WHERE (b:IdentityFactBinding OR b:IdentityDecision)
                " + factGuard.Replace("WHERE ", "AND ").Replace("f.owner_id", "b.owner_id") + @"MERGE (b)-[:RESOLVES_TO]->(target)
                DELETE r
                RETURN count(r) AS resolvedMoved
            }
            // WIRING-AUDIT W5. The unresolved-mention records that hold the merged person as a candidate or a pointer hold the
            // survivor, as its decisions and bindings do. Left behind, a dispute recorded against the merged id no longer
            // reached the survivor, and a reader of the record was offered an entity every live read skips. A candidate the
            // survivor already is stays listed once. No record, no write (records are opt-in).
            CALL (source, target) {
                MATCH (u:UnresolvedMention)
                WHERE (source.id IN coalesce(u.identity_candidate_ids, []) OR u.identity_pointer_id = source.id)
                " + recordGuard + @"SET u.identity_candidate_ids = CASE WHEN u.identity_candidate_ids IS NULL THEN null ELSE
                        reduce(ids = [], c IN u.identity_candidate_ids |
                            CASE WHEN (CASE c WHEN source.id THEN target.id ELSE c END) IN ids THEN ids
                                 ELSE ids + (CASE c WHEN source.id THEN target.id ELSE c END) END) END,
                    u.identity_pointer_id = CASE u.identity_pointer_id WHEN source.id THEN target.id ELSE u.identity_pointer_id END
                RETURN count(u) AS recordsMoved
            }
            // P231-A F1. Every name the merged person was known by becomes a name of the survivor, or a
            // namesake could hide behind a name nobody live has. As Bind keeps them: only on a survivor owned by the merged
            // person's owner, starting, when it kept none, from its own bindings (the moved ones now among them).
            FOREACH (_ IN CASE WHEN target.owner_id IS NOT NULL AND source.owner_id = target.owner_id
                    AND (source.identity_surfaces IS NOT NULL OR target.identity_surfaces IS NOT NULL) THEN [1] ELSE [] END |
                SET target.identity_surfaces = reduce(names = [], s IN
                    coalesce(target.identity_surfaces,
                        [(target)<-[:RESOLVES_TO]-(o:IdentityFactBinding) WHERE o.owner_id = target.owner_id AND o.identity_observed_surface IS NOT NULL
                         | o.identity_observed_surface])
                    + coalesce(source.identity_surfaces, [])
                    + [(target)<-[:RESOLVES_TO]-(o:IdentityFactBinding) WHERE o.owner_id = target.owner_id AND o.identity_observed_surface IS NOT NULL
                       | o.identity_observed_surface] |
                    CASE WHEN s IN names THEN names ELSE names + s END))
            SET source.merged_into = target.id, source.merged_at = datetime()
            WITH source, target,
                 coalesce(target.aliases, []) +
                 [x IN ([source.name] + coalesce(source.aliases, []))
                  WHERE NOT x IN coalesce(target.aliases, [])] AS mergedAliases
            SET target.aliases = mergedAliases,
                target.description = CASE
                    WHEN target.description IS NULL THEN source.description
                    WHEN source.description IS NULL OR target.description CONTAINS source.description THEN target.description
                    ELSE target.description + ' ' + source.description
                END,
                target.embedding = null,
                target.updated_at = datetime()
            RETURN source, target";
    }

    // ── RefreshEntitySearchFieldsAsync ──────────────────────────────────

    /// <summary>Refresh search-relevant fields (aliases cleanup, updated_at).</summary>
    public const string RefreshSearchFields = @"
            MATCH (e:Entity {id: $entityId})
            SET e.updated_at = datetime($updatedAt),
                e.aliases    = [x IN coalesce(e.aliases, []) WHERE x IS NOT NULL AND size(toString(x)) > 0]
            RETURN e";

    // ── SearchByLocationAsync ──────────────────────────────────────────

    /// <summary>
    /// Spatial proximity search within a radius (km converted to meters by caller), with an optional
    /// owner/shared filter (R1) so one user cannot enumerate another's locations by sweeping coordinates.
    /// </summary>
    public static string SearchByLocation(bool hasOwnerFilter, bool includeShared)
    {
        var owner = OwnerAndClause(hasOwnerFilter, includeShared);
        return @"
            MATCH (e:Entity)
            WHERE e.location IS NOT NULL
              AND point.distance(e.location, point({latitude: $lat, longitude: $lon})) < $radiusMeters" + owner + @"
            RETURN e
            ORDER BY point.distance(e.location, point({latitude: $lat, longitude: $lon}))
            LIMIT $limit";
    }

    // ── SearchInBoundingBoxAsync ────────────────────────────────────────

    /// <summary>Spatial bounding-box search, with an optional owner/shared filter (R1).</summary>
    public static string SearchInBoundingBox(bool hasOwnerFilter, bool includeShared)
    {
        var owner = OwnerAndClause(hasOwnerFilter, includeShared);
        return @"
            MATCH (e:Entity)
            WHERE e.location IS NOT NULL
              AND point.withinBBox(
                    e.location,
                    point({longitude: $minLon, latitude: $minLat}),
                    point({longitude: $maxLon, latitude: $maxLat}))" + owner + @"
            RETURN e
            LIMIT $limit";
    }

    /// <summary>The owner/shared AND-clause for entity alias <c>e</c> (R1), or empty when unscoped.</summary>
    private static string OwnerAndClause(bool hasOwnerFilter, bool includeShared) =>
        !hasOwnerFilter ? string.Empty
        : includeShared ? " AND (e.owner_id = $ownerId OR e.owner_id IS NULL)"
                        : " AND e.owner_id = $ownerId";

    // ── GetPageWithoutEmbeddingAsync ────────────────────────────────────

    /// <summary>Get entities that have no embedding yet (for background embedding jobs).</summary>
    public const string GetPageWithoutEmbedding =
        "MATCH (e:Entity) WHERE e.embedding IS NULL RETURN e LIMIT $limit";

    // ── UpdateEmbeddingAsync ───────────────────────────────────────────

    /// <summary>Update embedding for a single entity (same as SharedFragments.SetEntityEmbedding).</summary>
    public const string UpdateEmbedding =
        "MATCH (e:Entity {id: $id}) SET e.embedding = $embedding";

    // ── DeleteAsync ────────────────────────────────────────────────────

    /// <summary>
    /// Detach-delete an entity by id and report whether it existed. When scoped (R1) the delete only
    /// affects the owner's <b>own</b> entities — never another owner's, and never shared/global ones
    /// (deleting shared data on one user's behalf would affect everyone). Null scope ⇒ unscoped (admin).
    /// </summary>
    public static string Delete(bool hasOwnerFilter)
    {
        var owner = hasOwnerFilter ? " AND e.owner_id = $ownerId" : string.Empty;
        return @"
            MATCH (e:Entity {id: $entityId})
            WHERE true" + owner + @"
            DETACH DELETE e
            RETURN count(e) > 0 AS deleted";
    }

    // ── InvalidateAsync (D5 — transaction clock) ───────────────────────

    /// <summary>
    /// Soft-invalidate an entity by id: stamp <c>invalidated_at</c> so it drops out of live recall but is
    /// kept (auditable, recoverable, visible to as-of recall before invalidation). Owner-scoped (R1);
    /// idempotent (<c>coalesce</c> preserves the first invalidation time).
    /// </summary>
    public static string Invalidate(bool hasOwnerFilter)
    {
        var owner = hasOwnerFilter ? " AND e.owner_id = $ownerId" : string.Empty;
        return @"
            MATCH (e:Entity {id: $id})
            WHERE true" + owner + @"
            SET e.invalidated_at = coalesce(e.invalidated_at, datetime($now))
            RETURN count(e) > 0 AS invalidated";
    }

    // ── FindSimilarByEmbeddingAsync ─────────────────────────────────

    /// <summary>
    /// Vector search for potential duplicate entities, excluding self, with an optional owner/shared
    /// filter (R1) so a "find duplicates of my entity" surface cannot surface another owner's private
    /// entities. Null owner ⇒ unscoped (admin/maintenance).
    /// </summary>
    public static string FindSimilarByEmbedding(bool hasOwnerFilter, bool includeShared)
    {
        var owner = !hasOwnerFilter ? string.Empty
            : includeShared ? " AND (node.owner_id = $ownerId OR node.owner_id IS NULL)"
                            : " AND node.owner_id = $ownerId";
        // Exclude soft-invalidated/superseded entities (R6-B) so a "find duplicates of my entity" surface
        // does not present tombstoned nodes as live duplicate candidates. Mirrors FactQueries.FindDuplicate.
        return $@"
            MATCH (source:Entity {{id: $entityId}}) WHERE source.embedding IS NOT NULL
            CALL db.index.vector.queryNodes('entity_embedding_idx', $topK, source.embedding)
            YIELD node, score
            WHERE node.id <> $entityId AND score >= $minSimilarity AND node.invalidated_at IS NULL{owner}
            RETURN node, score
            ORDER BY score DESC
            LIMIT $limit";
    }

    // ── GetPendingDuplicatesAsync ───────────────────────────────────

    /// <summary>Get pending SAME_AS pairs for manual review.</summary>
    public const string GetPendingDuplicates = @"
            MATCH (a:Entity)-[s:SAME_AS {status: 'pending'}]->(b:Entity)
            RETURN a, b, s.confidence AS similarity, s.status
            ORDER BY s.confidence DESC
            LIMIT $limit";

    // ── GetDeduplicationStatsAsync ──────────────────────────────────

    /// <summary>SAME_AS relationship counts by status for deduplication monitoring.</summary>
    public const string GetDeduplicationStats = @"
            OPTIONAL MATCH ()-[s:SAME_AS]->()
            WITH s.status AS status, COUNT(s) AS cnt
            RETURN
              SUM(CASE WHEN status = 'pending' THEN cnt ELSE 0 END) AS pending,
              SUM(CASE WHEN status = 'confirmed' THEN cnt ELSE 0 END) AS confirmed,
              SUM(CASE WHEN status = 'rejected' THEN cnt ELSE 0 END) AS rejected,
              SUM(CASE WHEN status = 'merged' THEN cnt ELSE 0 END) AS merged";

    // ── GetEntitiesFromMessageAsync ────────────────────────────────────

    /// <summary>Get all entities extracted from a specific message.</summary>
    public const string GetEntitiesFromMessage = @"
            MATCH (m:Message {id: $messageId})<-[:EXTRACTED_FROM]-(e:Entity)
            RETURN e ORDER BY e.name";
    /// <summary>
    /// Last-resort owner-scoped similarity search that does NOT use the global vector index.
    /// </summary>
    /// <remarks>
    /// Mirrors <c>FactQueries.SearchByVectorOwnerScopedFallback</c>. The indexed path takes a GLOBAL
    /// top-K then filters to the owner, and widening rescues that only up to <c>MaxTopK</c> = 2,000 —
    /// measured on facts, the owner received 4 of 4 at 3,000 competing rows and <b>0 of 4 at
    /// 4,000</b>, against a production corpus of 36,489. This scores the owner's own rows directly:
    /// a scan, but bounded by ONE owner's data rather than by the corpus, and reached only when the
    /// indexed path and its escalation have both returned nothing.
    /// </remarks>
    public static string SearchByVectorOwnerScopedFallback(bool includeShared)
    {
        // G-14 as in the fact fallback: shared rows by owner_key = '*' (indexed); `owner_id IS NULL` cannot be seeked.
        var owner = includeShared
            ? "(n.owner_id = $ownerId OR (n.owner_key = '*' AND n.owner_id IS NULL))"
            : "n.owner_id = $ownerId";
        // RVW-FALLBACK-FORGOTTEN: what the fact fallback applies. Without it a forgotten, superseded or merged entity
        // came back whenever the indexed search found nothing, and one row embedded at another width made it fail.
        return $@"
            MATCH (n:Entity)
            WHERE {owner}
              AND n.embedding IS NOT NULL
              AND size(n.embedding) = size($embedding)
              AND n.invalidated_at IS NULL
              AND n.merged_into IS NULL
            WITH n, vector.similarity.cosine(n.embedding, $embedding) AS score
            WHERE score >= $minScore
            RETURN n AS node, score
            ORDER BY score DESC
            LIMIT $limit";
    }


    // ── Delta recall (30.5) ────────────────────────────────────────────

    /// <summary>
    /// Entities the system newly knows in <c>(since, until]</c>.
    /// </summary>
    /// <remarks>
    /// Creation is the only change an entity has on this path -- there is no entity supersession or
    /// invalidation to diff -- so this is one bucket rather than five.
    /// </remarks>
    public static string DeltaNewEntities(bool hasOwnerFilter, bool includeShared)
    {
        var owner = !hasOwnerFilter ? string.Empty
            : includeShared ? " AND (e.owner_id = $ownerId OR e.owner_id IS NULL)"
                            : " AND e.owner_id = $ownerId";
        return @"
            MATCH (e:Entity)
            WHERE e.created_at > datetime($since) AND e.created_at <= datetime($until)
              AND e.invalidated_at IS NULL" + owner + @"
            RETURN e ORDER BY e.created_at ASC LIMIT $limit";
    }}
