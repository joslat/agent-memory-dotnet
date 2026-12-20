namespace AgentMemory.Neo4j.Queries;

/// <summary>
/// Centralized Cypher queries for Relationship operations.
/// Each constant corresponds to exactly one repository method in
/// <see cref="AgentMemory.Neo4j.Repositories.Neo4jRelationshipRepository"/>.
/// </summary>
internal static class RelationshipQueries
{
    // ── UpsertAsync ────────────────────────────────────────────────────

    /// <summary>Merge a RELATED_TO relationship between two entities with full property set.</summary>
    public const string Upsert = @"
            MERGE (s:Entity {id: $sourceEntityId})
            MERGE (t:Entity {id: $targetEntityId})
            MERGE (s)-[r:RELATED_TO {id: $id}]->(t)
            ON CREATE SET
                r.relation_type      = $relationType,
                r.owner_id           = $ownerId,
                r.source_entity_id   = $sourceEntityId,
                r.target_entity_id   = $targetEntityId,
                r.confidence         = $confidence,
                r.description        = $description,
                r.valid_from         = CASE WHEN $validFrom IS NOT NULL THEN datetime($validFrom) ELSE null END,
                r.valid_until        = CASE WHEN $validUntil IS NOT NULL THEN datetime($validUntil) ELSE null END,
                r.attributes         = $attributes,
                r.source_message_ids = $sourceMessageIds,
                r.created_at         = datetime($createdAt),
                r.updated_at         = datetime($updatedAt),
                r.metadata           = $metadata
            ON MATCH SET
                r.relation_type      = $relationType,
                r.confidence         = $confidence,
                r.description        = $description,
                r.valid_from         = CASE WHEN $validFrom IS NOT NULL THEN datetime($validFrom) ELSE null END,
                r.valid_until        = CASE WHEN $validUntil IS NOT NULL THEN datetime($validUntil) ELSE null END,
                r.attributes         = $attributes,
                r.source_message_ids = $sourceMessageIds,
                r.updated_at         = datetime($updatedAt),
                r.metadata           = $metadata
            RETURN r";

    /// <summary>Batch merge RELATED_TO relationships by id via UNWIND.</summary>
    public const string UpsertBatch = @"
            UNWIND $items AS item
            MERGE (s:Entity {id: item.source_entity_id})
            MERGE (t:Entity {id: item.target_entity_id})
            MERGE (s)-[r:RELATED_TO {id: item.id}]->(t)
            ON CREATE SET
                r.relation_type      = item.relation_type,
                r.owner_id           = item.owner_id,
                r.source_entity_id   = item.source_entity_id,
                r.target_entity_id   = item.target_entity_id,
                r.confidence         = item.confidence,
                r.description        = item.description,
                r.valid_from         = CASE WHEN item.valid_from IS NOT NULL THEN datetime(item.valid_from) ELSE null END,
                r.valid_until        = CASE WHEN item.valid_until IS NOT NULL THEN datetime(item.valid_until) ELSE null END,
                r.attributes         = item.attributes,
                r.source_message_ids = item.source_message_ids,
                r.created_at         = datetime(item.created_at),
                r.updated_at         = datetime(item.updated_at),
                r.metadata           = item.metadata
            ON MATCH SET
                r.relation_type      = item.relation_type,
                r.confidence         = item.confidence,
                r.description        = item.description,
                r.valid_from         = CASE WHEN item.valid_from IS NOT NULL THEN datetime(item.valid_from) ELSE null END,
                r.valid_until        = CASE WHEN item.valid_until IS NOT NULL THEN datetime(item.valid_until) ELSE null END,
                r.attributes         = item.attributes,
                r.source_message_ids = item.source_message_ids,
                r.updated_at         = datetime(item.updated_at),
                r.metadata           = item.metadata
            RETURN r";
    // ── GetByIdAsync ───────────────────────────────────────────────────

    /// <summary>Get a single RELATED_TO relationship by id.</summary>
    public const string GetById = "MATCH ()-[r:RELATED_TO {id: $id}]->() RETURN r";

    // ── owner/shared filter on the RELATED_TO edge (R1) ─────────────────

    /// <summary>The owner/shared AND-clause for relationship edge <c>r</c>, or empty when unscoped.</summary>
    private static string OwnerAnd(bool hasOwnerFilter, bool includeShared) =>
        !hasOwnerFilter ? string.Empty
        : includeShared ? " AND (r.owner_id = $ownerId OR r.owner_id IS NULL)"
                        : " AND r.owner_id = $ownerId";

    // ── GetByEntityAsync ───────────────────────────────────────────────

    /// <summary>Get all RELATED_TO relationships involving a specific entity (source or target).</summary>
    public static string GetByEntity(bool hasOwnerFilter, bool includeShared) => $@"
            MATCH (s:Entity)-[r:RELATED_TO]->(t:Entity)
            WHERE (s.id = $entityId OR t.id = $entityId){OwnerAnd(hasOwnerFilter, includeShared)}
            RETURN r";

    // ── GetLiveAmongAsync (36.7) ───────────────────────────────────────

    /// <summary>
    /// Live relationships touching any of the given entities, or any entity called one of <c>$names</c> (lower case; by
    /// name or alias: J-7, the people recalled facts name), with both names, most confident first. <c>$names</c> empty:
    /// by id only.
    /// </summary>
    public static string GetLiveAmong(bool hasOwnerFilter, bool includeShared) => $@"
            MATCH (s:Entity)-[r:RELATED_TO]->(t:Entity)
            WHERE (s.id IN $entityIds OR t.id IN $entityIds
                   OR (size($names) > 0 AND (toLower(s.name) IN $names OR toLower(t.name) IN $names
                       OR any(a IN coalesce(s.aliases, []) WHERE toLower(a) IN $names)
                       OR any(a IN coalesce(t.aliases, []) WHERE toLower(a) IN $names))))
              AND (r.valid_until IS NULL OR r.valid_until > datetime($now)){OwnerAnd(hasOwnerFilter, includeShared)}
              // P231-A G1: both ends live, as the identity read requires (IdentityRelationshipReadQueries.EndpointOwners): a
              // forgotten or merged entity's connections are not recalled.
              AND s.invalidated_at IS NULL AND s.merged_into IS NULL AND t.invalidated_at IS NULL AND t.merged_into IS NULL
            // 40.91. Most relevant first: by the rank of its best end among the recalled entities ($entityIds is in recall
            // order), then among the names the recalled facts give ($names, in fact order); confidence and recency only break
            // ties. Before, every recall returned the same few edges, whatever was asked.
            WITH r, s, t,
                 [i IN range(0, size($entityIds) - 1) WHERE $entityIds[i] IN [s.id, t.id]] AS byId,
                 [i IN range(0, size($names) - 1) WHERE $names[i] IN [toLower(s.name), toLower(t.name)] + [a IN coalesce(s.aliases, []) | toLower(a)] + [a IN coalesce(t.aliases, []) | toLower(a)]] AS byName
            RETURN r, s.name AS sourceName, t.name AS targetName
            ORDER BY CASE WHEN size(byId) > 0 THEN byId[0] WHEN size(byName) > 0 THEN size($entityIds) + byName[0] ELSE size($entityIds) + size($names) END,
                     r.confidence DESC, r.created_at DESC, toLower(s.name), r.relation_type, toLower(t.name), r.id
            LIMIT $limit";

    /// <summary>
    /// CHAIN-POOL. The owner's live relationships (both ends live), with both names, newest first. The owner's own only:
    /// never a shared one.
    /// </summary>
    public static string GetLiveOfOwner() => $@"
            MATCH (s:Entity)-[r:RELATED_TO]->(t:Entity)
            WHERE (r.valid_until IS NULL OR r.valid_until > datetime($now)){OwnerAnd(true, false)}
              AND s.invalidated_at IS NULL AND s.merged_into IS NULL AND t.invalidated_at IS NULL AND t.merged_into IS NULL
            RETURN r, s.name AS sourceName, t.name AS targetName
            ORDER BY r.created_at DESC, r.id
            LIMIT $limit";

    // ── EndAsync (36.4) ────────────────────────────────────────────────

    /// <summary>Ends a relationship by id, keeping the first end.</summary>
    public static string End(bool hasOwnerFilter, bool includeShared) => $@"
            MATCH ()-[r:RELATED_TO {{id: $id}}]->()
            WHERE true{OwnerAnd(hasOwnerFilter, includeShared)}
            SET r.valid_until = coalesce(r.valid_until, datetime($endedAt))
            RETURN count(r) > 0 AS ended";

    // ── GetBySourceEntityAsync ─────────────────────────────────────────

    /// <summary>Get all outgoing RELATED_TO relationships from a specific entity.</summary>
    public static string GetBySourceEntity(bool hasOwnerFilter, bool includeShared) =>
        $"MATCH (s:Entity {{id: $sourceEntityId}})-[r:RELATED_TO]->() WHERE true{OwnerAnd(hasOwnerFilter, includeShared)} RETURN r";

    // ── GetByTargetEntityAsync ─────────────────────────────────────────

    /// <summary>Get all incoming RELATED_TO relationships to a specific entity.</summary>
    public static string GetByTargetEntity(bool hasOwnerFilter, bool includeShared) =>
        $"MATCH ()-[r:RELATED_TO]->(t:Entity {{id: $targetEntityId}}) WHERE true{OwnerAnd(hasOwnerFilter, includeShared)} RETURN r";
}
