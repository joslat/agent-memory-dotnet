using AgentMemory.Neo4j.Infrastructure;

namespace AgentMemory.Neo4j.Queries;

/// <summary>
/// Centralized Cypher queries for Preference operations.
/// </summary>
internal static class PreferenceQueries
{
    /// <summary>Upsert a Preference node by id.</summary>
    public const string Upsert = @"
            MERGE (p:Preference {id: $id})
            ON CREATE SET
                p.owner_id           = $ownerId,
                p.category           = $category,
                p.preference         = $preferenceText,
                p.context            = $context,
                p.confidence         = $confidence,
                p.source_message_ids = $sourceMessageIds,
                p.created_at         = datetime($createdAtUtc),
                p.metadata           = $metadata
            ON MATCH SET
                p.category           = $category,
                p.preference         = $preferenceText,
                p.context            = $context,
                p.confidence         = $confidence,
                p.source_message_ids = $sourceMessageIds,
                p.metadata           = $metadata
            RETURN p";

    /// <summary>Batch upsert preferences by id via UNWIND.</summary>
    public const string UpsertBatch = @"
            UNWIND $items AS item
            MERGE (p:Preference {id: item.id})
            ON CREATE SET
                p.owner_id           = item.owner_id,
                p.category           = item.category,
                p.preference         = item.preference,
                p.context            = item.context,
                p.confidence         = item.confidence,
                p.source_message_ids = item.source_message_ids,
                p.created_at         = datetime(item.created_at),
                p.metadata           = item.metadata
            ON MATCH SET
                p.category           = item.category,
                p.preference         = item.preference,
                p.context            = item.context,
                p.confidence         = item.confidence,
                p.source_message_ids = item.source_message_ids,
                p.metadata           = item.metadata
            RETURN p";
    /// <summary>Set the embedding vector on a Preference node.</summary>
    public const string SetEmbedding = "MATCH (p:Preference {id: $id}) SET p.embedding = $embedding";

    /// <summary>Create EXTRACTED_FROM relationships between a Preference and its source Messages.</summary>
    public const string CreateExtractedFromMessages = @"
                    MATCH (p:Preference {id: $id})
                    UNWIND $sourceMessageIds AS msgId
                    MATCH (m:Message {id: msgId})
                    MERGE (p)-[:EXTRACTED_FROM]->(m)";

    /// <summary>Get a Preference by id.</summary>
    public const string GetById = "MATCH (p:Preference {id: $id}) RETURN p";

    /// <summary>Get all Preferences by category, with an optional owner/shared filter (R1).</summary>
    /// <summary>
    /// The live preferences whose text contains one of <c>$names</c> (lower-cased by the caller), oldest first:
    /// what the store-aware writer is shown about the people and things a turn names.
    /// </summary>
    public static string FindMentioning(bool hasOwnerFilter, bool includeShared)
    {
        var owner = !hasOwnerFilter ? string.Empty
            : includeShared ? " AND (p.owner_id = $ownerId OR p.owner_id IS NULL)"
                            : " AND p.owner_id = $ownerId";
        return "MATCH (p:Preference) WHERE p.invalidated_at IS NULL AND p.merged_into IS NULL" + owner
            // RVW-REST-STORAGE (the review's storage-5): a preference's text is `preference`; `preference_text`, which no
            // preference has, made this always empty.
            + " AND any(n IN $names WHERE toLower(p.preference) CONTAINS n)"
            + " RETURN p ORDER BY p.created_at, toLower(p.preference), p.category, p.id LIMIT $limit";
    }

    public static string GetByCategory(bool hasOwnerFilter, bool includeShared)
    {
        var owner = !hasOwnerFilter ? string.Empty
            : includeShared ? " AND (p.owner_id = $ownerId OR p.owner_id IS NULL)"
                            : " AND p.owner_id = $ownerId";
        return $"MATCH (p:Preference) WHERE p.category = $category{owner} RETURN p";
    }

    /// <summary>
    /// Vector similarity search over Preference embeddings, with an optional owner/shared filter (R1).
    /// Over-fetches <paramref name="topK"/> candidates then LIMITs to <c>$limit</c> after filtering. When
    /// <paramref name="recencyRerank"/> is set (D1) the clamped ACT-R retention score is blended into the
    /// order key; when unset the query is byte-for-byte today's semantic-only ranking.
    /// </summary>
    /// <param name="ownerScan">
    /// <c>OwnerFirstEntityAndPreferenceSearch</c> (G-14 for preferences): score this owner's own (and shared)
    /// preferences directly instead of asking the global index; every clause after the head is the indexed query's.
    /// A preference carries no <c>owner_key</c>, so the shared half reads <c>owner_id IS NULL</c>. Requires
    /// <c>$ownerId</c>. False leaves the query byte-for-byte what it was.
    /// </param>
    public static string SearchByVector(
        bool hasOwnerFilter, bool includeShared, int topK, bool recencyRerank = false, bool omitEmbedding = false,
        bool exactScore = false, bool ownerScan = false) =>
        VectorRerank.Finish(
            (ownerScan
                ? new CypherBuilder().WithOwnerScan("Preference", includeShared, "$embedding", "node", sharedPredicate: "node.owner_id IS NULL")
                : new CypherBuilder()
                    .WithVectorSearch("preference_embedding_idx", "$embedding", "node", topK)
                    // R9-EXACT-VECTOR-SCORES: the exact cosine instead of the index's quantized score (Neo4jOptions.ExactVectorScores); the scan is exact already.
                    .WithExactScore("node", "$embedding", exactScore))
                .Where("score >= $minScore")
                .And("node.invalidated_at IS NULL")
                .And(includeShared ? "(node.owner_id = $ownerId OR node.owner_id IS NULL)" : "node.owner_id = $ownerId", when: hasOwnerFilter && !ownerScan),
            recencyRerank, omitEmbedding);

    /// <summary>Owner-first preference search: how many preferences an owner holds, counted only up to <c>$cap</c> (one seek on <c>owner_id</c>).</summary>
    public const string CountOwnerPreferencesCapped = @"
            MATCH (p:Preference {owner_id: $ownerId})
            WITH p LIMIT $cap
            RETURN count(p) AS n";

    /// <summary>Owner-first preference search: how many shared preferences exist, counted only up to <c>$cap</c> (no <c>owner_key</c> on this label, so a label walk that stops at the cap).</summary>
    public const string CountSharedPreferencesCapped = @"
            MATCH (p:Preference)
            WHERE p.owner_id IS NULL
            WITH p LIMIT $cap
            RETURN count(p) AS n";

    // ── Dedup-on-create ────────────────────────────────────────────────

    /// <summary>
    /// Finds the most-similar existing preference in the same category within the same owner whose
    /// cosine score ≥ <c>$threshold</c> — used to reinforce instead of creating a near-duplicate node.
    /// Over-fetches <paramref name="topK"/> candidates, returns top 1.
    /// </summary>
    public static string FindDuplicate(int topK, bool ownerIsShared)
    {
        var ownerClause = ownerIsShared ? "node.owner_id IS NULL" : "node.owner_id = $ownerId";
        return $@"
            CALL db.index.vector.queryNodes('preference_embedding_idx', {topK}, $embedding)
            YIELD node, score
            WHERE score >= $threshold
              AND node.invalidated_at IS NULL
              AND node.category = $category
              AND {ownerClause}
            RETURN node, score
            ORDER BY score DESC
            LIMIT 1";
    }

    /// <summary>
    /// Reinforce an existing preference reached by dedup (or said again, the writer's confirm): bump its confidence and count
    /// the mention, as the fact's MarkDeduplicated does.
    /// </summary>
    public const string MarkDeduplicated =
        "MATCH (p:Preference {id: $id}) SET p.confidence = $confidence, p.mention_count = coalesce(p.mention_count, 1) + 1 RETURN p";

    /// <summary>
    /// Delete a Preference and all its relationships. When scoped (R1) the delete only affects the
    /// owner's own preferences — never another owner's, and never shared/global ones. Null ⇒ unscoped.
    /// </summary>
    public static string Delete(bool hasOwnerFilter)
    {
        var owner = hasOwnerFilter ? " AND p.owner_id = $ownerId" : string.Empty;
        return "MATCH (p:Preference {id: $id}) WHERE true" + owner + " DETACH DELETE p";
    }

    // ── InvalidateAsync (D5 — transaction clock) ───────────────────────

    /// <summary>
    /// Soft-invalidate a preference by id: stamp <c>invalidated_at</c> so it drops out of live recall but
    /// is kept (auditable, recoverable, visible to as-of recall before invalidation). Owner-scoped (R1);
    /// idempotent (<c>coalesce</c> preserves the first invalidation time).
    /// </summary>
    public static string Invalidate(bool hasOwnerFilter)
    {
        var owner = hasOwnerFilter ? " AND p.owner_id = $ownerId" : string.Empty;
        return @"
            MATCH (p:Preference {id: $id})
            WHERE true" + owner + @"
            SET p.invalidated_at = coalesce(p.invalidated_at, datetime($now))
            RETURN count(p) > 0 AS invalidated";
    }

    // ── SupersedeAsync (D7 — supersession) ─────────────────────────────

    /// <summary>
    /// Supersede a loser preference with a winner: soft-invalidate the loser (stamp <c>invalidated_at</c>
    /// — the only temporal clock preferences carry in this schema — so it drops from live recall but is
    /// kept and stays visible to as-of recall before supersession) and link
    /// <c>(loser)-[:SUPERSEDED_BY]-&gt;(winner)</c>. Mirrors upstream <c>supersede_preference</c>
    /// (non-destructive, both kept). Owner-scoped (R1): both preferences must belong to the owner.
    /// Idempotent (<c>coalesce</c> + <c>MERGE</c>).
    /// </summary>
    public static string Supersede(bool hasOwnerFilter)
    {
        var loserOwner = hasOwnerFilter ? " AND loser.owner_id = $ownerId" : string.Empty;
        var winnerOwner = hasOwnerFilter ? " AND winner.owner_id = $ownerId" : string.Empty;
        // Same-owner guard (R1): loser and winner must belong to the same owner — even on the unscoped
        // (admin) path — so a cross-owner :SUPERSEDED_BY link can never be created. `loser <> winner`
        // rejects a self-supersede (same id), which would otherwise invalidate a live node and create a
        // :SUPERSEDED_BY self-loop while reporting success.
        return @"
            MATCH (loser:Preference {id: $loserId})
            WHERE true" + loserOwner + @"
            MATCH (winner:Preference {id: $winnerId})
            WHERE true" + winnerOwner + @"
              AND (loser.owner_id = winner.owner_id OR (loser.owner_id IS NULL AND winner.owner_id IS NULL))
              AND loser <> winner
            SET loser.invalidated_at = coalesce(loser.invalidated_at, datetime($now))
            MERGE (loser)-[:SUPERSEDED_BY]->(winner)
            RETURN count(loser) > 0 AS superseded";
    }

    /// <summary>Create an EXTRACTED_FROM relationship between a Preference and a Message.</summary>
    public const string CreateExtractedFromRelationship = @"
                MATCH (p:Preference {id: $preferenceId}), (m:Message {id: $messageId})
                MERGE (p)-[:EXTRACTED_FROM]->(m)";

    /// <summary>Create an ABOUT relationship between a Preference and an Entity.</summary>
    public const string CreateAboutRelationship = @"
                MATCH (p:Preference {id: $preferenceId}), (e:Entity {id: $entityId})
                MERGE (p)-[:ABOUT]->(e)";

    /// <summary>Create a HAS_PREFERENCE relationship between a Conversation and a Preference.</summary>
    public const string CreateConversationPreferenceRelationship = @"
                MATCH (c:Conversation {id: $conversationId}), (p:Preference {id: $preferenceId})
                MERGE (c)-[:HAS_PREFERENCE]->(p)";

    /// <summary>Get a page of Preferences that have no embedding.</summary>
    public const string GetPageWithoutEmbedding = "MATCH (p:Preference) WHERE p.embedding IS NULL RETURN p LIMIT $limit";

    /// <summary>Update the embedding vector on a Preference node (same as SetEmbedding).</summary>
    public const string UpdateEmbedding = SetEmbedding;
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
        var owner = includeShared
            ? "(n.owner_id = $ownerId OR n.owner_id IS NULL)"
            : "n.owner_id = $ownerId";
        // RVW-FALLBACK-FORGOTTEN: what the indexed search and the fact fallback apply. Without it a forgotten or merged
        // preference came back whenever the indexed search found nothing, and one row embedded at another width (an
        // embedding model changed) made the whole search fail.
        return $@"
            MATCH (n:Preference)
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

    private static string DeltaOwner(bool hasOwnerFilter, bool includeShared, string alias = "p") =>
        !hasOwnerFilter ? string.Empty
            : includeShared ? $" AND ({alias}.owner_id = $ownerId OR {alias}.owner_id IS NULL)"
                            : $" AND {alias}.owner_id = $ownerId";

    /// <summary>Preferences the system newly knows in <c>(since, until]</c>. Transaction clock.</summary>
    public static string DeltaNewPreferences(bool hasOwnerFilter, bool includeShared) => @"
            MATCH (p:Preference)
            WHERE p.created_at > datetime($since) AND p.created_at <= datetime($until)
              AND p.invalidated_at IS NULL" + DeltaOwner(hasOwnerFilter, includeShared) + @"
            RETURN p ORDER BY p.created_at ASC LIMIT $limit";

    /// <summary>Preferences replaced in the window, with their successor.</summary>
    public static string DeltaSupersededPreferences(bool hasOwnerFilter, bool includeShared) => @"
            MATCH (old:Preference)-[:SUPERSEDED_BY]->(new:Preference)
            WHERE old.invalidated_at > datetime($since) AND old.invalidated_at <= datetime($until)"
        + DeltaOwner(hasOwnerFilter, includeShared, "old") + @"
            RETURN old, new ORDER BY old.invalidated_at ASC LIMIT $limit";}
