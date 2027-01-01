using AgentMemory.Core.Stubs;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AgentMemory.Abstractions.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Memory;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Derivation;
using AgentMemory.Core.Services;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;
using static AgentMemory.Neo4j.Repositories.Neo4jRecordMapper;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jFactRepository : IFactRepository, IUpsertPersistsProvenance,
    IBatchMemoryRepository<Fact>, IFusedBatchMemoryRepository<Fact>
{

    // Non-null sentinel for the shared/global owner, used only as the MERGE-pattern owner_key so that
    // a shared fact (owner_id null) stays distinct from owned facts with the same S/P/O triple.
    internal const string OwnerKeyShared = "*";

    /// <summary>
    /// G1 (40.45): every time this repository stamps or compares comes from here, so a host (or a replay) that sets the
    /// clock sets all of it. Without DI, the system clock.
    /// </summary>
    private readonly TimeProvider _clock;
    private readonly INeo4jTransactionRunner _tx;
    private readonly bool _rescueShortOwnerResults;
    /// <summary>2.13: skip a futile widened probe + scan for an owner holding nothing.</summary>
    private readonly bool _skipEscalationWhenOwnerHasNoRows;
    /// <summary>Payload projection: drop the ~3 KB vector nothing on the recall path reads.</summary>
    private readonly bool _omitEmbeddingsFromRecall;
    private readonly double _reinforceAlpha;
    private readonly ILogger<Neo4jFactRepository> _logger;
    private readonly MemoryRankingOptions _ranking;
    private readonly MemoryDecayOptions _decay;
    private readonly IMemoryRankingContext? _rankingContext;
    /// <summary>Owners up to this many facts are scanned exactly instead of asking the global index.</summary>
    private readonly int _ownerFirstThreshold;
    private readonly OwnerRowCounts? _ownerRowCounts;
    private readonly ISharedCorpusProbe? _sharedCorpus;
    private readonly bool _filteredOwnerIndex;
    private readonly bool _exactVectorScores;
    private readonly bool _identityEventDetailsEnabled;

    /// <summary>37.1b: a shared (owner-less) fact is being written, so recall's shared search must not be skipped.</summary>
    private void NoteShared(IEnumerable<Fact> facts)
    {
        if (_sharedCorpus is not null && facts.Any(fact => fact.OwnerId is null)) _sharedCorpus.Saw(SharedKind.Fact);
    }

    public Neo4jFactRepository(
        INeo4jTransactionRunner tx,
        ILogger<Neo4jFactRepository> logger,
        IOptions<MemoryRankingOptions>? ranking = null,
        IOptions<MemoryDecayOptions>? decay = null,
        IMemoryRankingContext? rankingContext = null,
        IOptions<MemoryOptions>? memoryOptions = null,
        OwnerRowCounts? ownerRowCounts = null,
        ISharedCorpusProbe? sharedCorpus = null,
        IOptions<Neo4jOptions>? neo4jOptions = null,
        TimeProvider? clock = null)
    {
        _filteredOwnerIndex = neo4jOptions?.Value.FilteredVectorIndexes ?? false;
        _exactVectorScores = neo4jOptions?.Value.ExactVectorScores ?? false;
        _identityEventDetailsEnabled = neo4jOptions?.Value.Extensions.Contains("identity-evidence") ?? false;
        _ownerFirstThreshold = memoryOptions?.Value.OwnerFirstVectorThreshold ?? 0;
        _ownerRowCounts = ownerRowCounts;
        _sharedCorpus = sharedCorpus;
        _rescueShortOwnerResults = memoryOptions?.Value.RescueShortOwnerResults ?? false;
        _skipEscalationWhenOwnerHasNoRows =
            memoryOptions?.Value.SkipEscalationWhenOwnerHasNoRows ?? false;
        _omitEmbeddingsFromRecall = memoryOptions?.Value.OmitEmbeddingsFromRecall ?? false;
        _reinforceAlpha = memoryOptions?.Value.ConfidenceReinforcementAlpha ?? 0.0;
        _tx = tx;
        _logger = logger;
        _ranking = ranking?.Value ?? MemoryRankingOptions.Default;
        _decay = decay?.Value ?? MemoryDecayOptions.Default;
        _rankingContext = rankingContext;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<Fact> UpsertAsync(Fact fact, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Upserting fact {Id}", fact.FactId);
        NoteShared([fact]);

        var subjectKey = MemoryTripleCanonicalizer.CanonicalValue(fact.Subject);
        var predicateKey = MemoryTripleCanonicalizer.Canonical(fact.Predicate);
        var objectKey = MemoryTripleCanonicalizer.CanonicalValue(fact.Object);
        // L11. The fact merge key is the composite {subject_key, predicate_key, object_key,
        // owner_key}, and it is now backed by a range index — so an oversized value stops being a
        // slow scan and becomes a driver failure from inside the write. Reject it here, naming the
        // property and the fact, rather than surfacing an opaque message from mid-batch.
        IndexKeyBudget.EnsureCompositeIndexable(
            [
                ("subject_key", subjectKey),
                ("predicate_key", predicateKey),
                ("object_key", objectKey),
                ("owner_key", OwnerStorageKey.Encode(fact.OwnerId))
            ],
            fact.FactId);

        return await _tx.WriteAsync(async runner =>
        {
            var parameters = new Dictionary<string, object?>
            {
                ["id"] = fact.FactId,
                ["subject"] = fact.Subject,
                ["predicate"] = fact.Predicate,
                // Identity is the canonical trio; the raw strings above stay for display and audit.
                ["subjectKey"] = subjectKey,
                ["predicateKey"] = predicateKey,
                ["objectKey"] = objectKey,
                ["object"] = fact.Object,
                ["ownerId"] = fact.OwnerId,
                ["ownerKey"] = OwnerStorageKey.Encode(fact.OwnerId),
                ["category"] = fact.Category,
                ["confidence"] = fact.Confidence,
                ["reinforceAlpha"] = _reinforceAlpha,
                ["validFrom"] = (object?)(fact.ValidFrom?.ToString("O")),
                ["validUntil"] = (object?)(fact.ValidUntil?.ToString("O")),
                ["validFromPrecision"] = DatePrecisionProperty.ToStored(fact.ValidFromPrecision),
                ["validUntilPrecision"] = DatePrecisionProperty.ToStored(fact.ValidUntilPrecision),
                ["occurredOn"] = (object?)(fact.OccurredOn?.ToString("O")),
                ["occurredOnPrecision"] = DatePrecisionProperty.ToStored(fact.OccurredOnPrecision),
                ["sourceMessageIds"] = fact.SourceMessageIds.ToList(),
                ["createdAtUtc"] = fact.CreatedAtUtc.ToString("O"),
                ["updatedAtUtc"] = _clock.GetUtcNow().ToString("O"),
                ["metadata"] = SerializeMetadata(fact.Metadata)
            };

            var cursor = await runner.RunAsync(FactQueries.Upsert, parameters).ConfigureAwait(false);
            var record = await cursor.SingleAsync().ConfigureAwait(false);
            var node = record["f"].As<INode>();

            // The MERGE is on the {subject,predicate,object,owner_key} triple and ON MATCH deliberately never
            // rewrites f.id, so a re-extracted triple keeps its ORIGINAL node id while fact.FactId is a now-
            // orphaned guid. The follow-up by-id sub-writes MUST target the surviving node, not the discarded
            // caller id — otherwise on re-extraction they MATCH nothing and the embedding/provenance is lost.
            var mergedId = node["id"].As<string>();

            // Only persist a real (non-empty) vector so a degraded empty embedding leaves `embedding`
            // NULL and re-queueable for the back-fill (mirrors the entity/preference repos).
            if (fact.Embedding is { Length: > 0 })
            {
                await runner.RunAsync(
                    SharedFragments.SetFactEmbedding,
                    new { id = mergedId, embedding = fact.Embedding.ToList() }).ConfigureAwait(false);
            }

            // Auto-create EXTRACTED_FROM relationships for all source messages
            if (fact.SourceMessageIds.Count > 0)
            {
                await runner.RunAsync(
                    SharedFragments.LinkFactExtractedFrom,
                    new { id = mergedId, sourceMessageIds = fact.SourceMessageIds.ToList() }).ConfigureAwait(false);
            }

            return MapToFact(node, fact.Embedding);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Fact>> UpsertBatchAsync(IReadOnlyList<Fact> facts, CancellationToken cancellationToken = default)
    {
        if (facts.Count == 0) return Array.Empty<Fact>();

        _logger.LogDebug("Batch upserting {Count} facts", facts.Count);
        NoteShared(facts);

        // The query MERGEs on the {subject,predicate,object,owner_key} triple (parity with the single
        // Upsert path). Collapse same-triple inputs up front (last-writer-wins) so each surviving node is
        // fed by exactly one input: otherwise two inputs sharing a triple MERGE onto one node, leaving the
        // loser id naming nothing and silently dropping its embedding/EXTRACTED_FROM. After dedup the
        // returned list is 1:1 with distinct triples and provenance is deterministic (R5 #10).
        var deduped = facts
            .GroupBy(f => TripleKey(f.Subject, f.Predicate, f.Object, OwnerStorageKey.Encode(f.OwnerId)))
            .Select(g => g.Last())
            .ToList();

        var updatedAt = _clock.GetUtcNow().ToString("O");

        // L11. The fact merge key is the composite {subject_key, predicate_key, object_key,
        // owner_key}, and it is now backed by a range index — so an oversized value stops being a
        // slow scan and becomes a driver failure from inside the write. Reject it here, naming the
        // property and the fact, rather than surfacing an opaque message from mid-batch.
        foreach (var f in deduped)
        {
            IndexKeyBudget.EnsureCompositeIndexable(
                [
                    ("subject_key", MemoryTripleCanonicalizer.CanonicalValue(f.Subject)),
                    ("predicate_key", MemoryTripleCanonicalizer.Canonical(f.Predicate)),
                    ("object_key", MemoryTripleCanonicalizer.CanonicalValue(f.Object)),
                    ("owner_key", OwnerStorageKey.Encode(f.OwnerId))
                ],
                f.FactId);
        }

        var items = deduped.Select(f => new Dictionary<string, object?>
        {
            ["id"] = f.FactId,
            ["subject"] = f.Subject,
            ["predicate"] = f.Predicate,
            ["subject_key"] = MemoryTripleCanonicalizer.CanonicalValue(f.Subject),
            ["predicate_key"] = MemoryTripleCanonicalizer.Canonical(f.Predicate),
            ["object_key"] = MemoryTripleCanonicalizer.CanonicalValue(f.Object),
            ["object"] = f.Object,
            ["owner_id"] = f.OwnerId,
            ["owner_key"] = OwnerStorageKey.Encode(f.OwnerId),
            ["category"] = f.Category,
            ["confidence"] = f.Confidence,
            ["valid_from"] = (object?)(f.ValidFrom?.ToString("O")),
            ["valid_until"] = (object?)(f.ValidUntil?.ToString("O")),
            ["valid_from_precision"] = DatePrecisionProperty.ToStored(f.ValidFromPrecision),
            ["valid_until_precision"] = DatePrecisionProperty.ToStored(f.ValidUntilPrecision),
            ["occurred_on"] = (object?)(f.OccurredOn?.ToString("O")),
            ["occurred_on_precision"] = DatePrecisionProperty.ToStored(f.OccurredOnPrecision),
            ["source_message_ids"] = f.SourceMessageIds.ToList(),
            ["created_at"] = f.CreatedAtUtc.ToString("O"),
            ["updated_at"] = updatedAt,
            ["metadata"] = SerializeMetadata(f.Metadata)
        }).ToList();

        return await _tx.WriteAsync(async runner =>
        {
            var cursor = await runner.RunAsync(
                FactQueries.UpsertBatch,
                new { items, reinforceAlpha = _reinforceAlpha }).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            if (records.Count == 0) throw new InvalidOperationException("Fact scope-key collision; migrate reserved owner keys before writing.");

            // The MERGE returns the SURVIVING node per triple; for a pre-existing triple that id is the
            // ORIGINAL node id, not the caller's fresh FactId. Resolve the embedding/provenance sub-writes
            // by triple so they land on the real node — mirroring the single-path mergedId fix (R5-A);
            // keying them on fact.FactId would silently no-op whenever the triple already existed.
            var nodeIdByTriple = new Dictionary<(string, string, string, string), string>();
            foreach (var r in records)
            {
                var n = r["f"].As<INode>();
                nodeIdByTriple[TripleKey(n["subject"].As<string>(), n["predicate"].As<string>(),
                                         n["object"].As<string>(), n["owner_key"].As<string>())] = n["id"].As<string>();
            }

            string? NodeIdFor(Fact f) =>
                nodeIdByTriple.TryGetValue(
                    TripleKey(f.Subject, f.Predicate, f.Object, OwnerStorageKey.Encode(f.OwnerId)), out var nodeId)
                    ? nodeId : null;

            // Set embeddings individually — only for nodes with a real (non-empty) vector.
            foreach (var fact in deduped.Where(f => f.Embedding is { Length: > 0 }))
            {
                if (NodeIdFor(fact) is not { } nodeId) continue;
                await runner.RunAsync(
                    SharedFragments.SetFactEmbedding,
                    new { id = nodeId, embedding = fact.Embedding!.ToList() }).ConfigureAwait(false);
            }

            // Auto-create EXTRACTED_FROM relationships on the surviving node.
            foreach (var fact in deduped.Where(f => f.SourceMessageIds.Count > 0))
            {
                if (NodeIdFor(fact) is not { } nodeId) continue;
                await runner.RunAsync(
                    SharedFragments.LinkFactExtractedFrom,
                    new { id = nodeId, sourceMessageIds = fact.SourceMessageIds.ToList() }).ConfigureAwait(false);
            }

            var embeddingByTriple = deduped.ToDictionary(
                f => TripleKey(f.Subject, f.Predicate, f.Object, OwnerStorageKey.Encode(f.OwnerId)),
                f => f.Embedding);
            return records.Select(r =>
            {
                var node = r["f"].As<INode>();
                var key = TripleKey(node["subject"].As<string>(), node["predicate"].As<string>(),
                                     node["object"].As<string>(), node["owner_key"].As<string>());
                return MapToFact(node, embeddingByTriple.TryGetValue(key, out var emb) ? emb : null);
            }).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Fact?> GetByIdAsync(string factId, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Getting fact {Id}", factId);

        return await _tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(FactQueries.GetById, new { id = factId }).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            if (records.Count == 0) return null;
            var node = records[0]["f"].As<INode>();
            return MapToFact(node, ReadEmbedding(node));
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<Fact>> FindSupersededCandidatesAsync(
        string winnerFactId,
        string subject,
        string predicate,
        string @object,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default) =>
        FindSupersededCandidatesAsync(winnerFactId, subject, predicate, @object, _clock.GetUtcNow(), scope, cancellationToken);

    public async Task<IReadOnlyList<Fact>> FindSupersededCandidatesAsync(
        string winnerFactId,
        string subject,
        string predicate,
        string @object,
        DateTimeOffset now,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default)
    {
        bool hasOwner = scope?.HasOwnerFilter == true;
        bool includeShared = scope?.IncludeShared ?? true;

        var cypher = FactQueries.FindSupersededCandidates(hasOwner, includeShared);
        var parameters = new Dictionary<string, object?>
        {
            ["winnerId"]     = winnerFactId,
            ["subjectKey"]   = MemoryTripleCanonicalizer.CanonicalValue(subject),
            // 36.4. Every stored form of the relation, not only this predicate's own key: "works for" replaces a
            // fact stored as "works at", and "lives in" one stored as "lived in".
            ["predicateKeys"] = MemoryRelationCardinality.ReplacedKeys(predicate).ToList(),
            ["objectKey"]    = MemoryTripleCanonicalizer.CanonicalValue(@object),
            ["now"]          = now.ToUniversalTime().ToString("O"),
        };
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        return await _tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return (IReadOnlyList<Fact>)records
                .Select(r => MapToFact(r["f"].As<INode>(), embedding: null))
                .ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Fact>> GetBySubjectAsync(
        string subject, MemoryScope? scope = null, CancellationToken cancellationToken = default)
    {
        bool hasOwner = scope?.HasOwnerFilter == true;
        bool includeShared = scope?.IncludeShared ?? true;
        _logger.LogDebug("Getting facts by subject '{Subject}', owner={Owner}", subject, scope?.OwnerId);

        var cypher = FactQueries.GetBySubject(hasOwner, includeShared);
        var parameters = new Dictionary<string, object?> { ["subject"] = subject };
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        return await _tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return records.Select(r =>
            {
                var node = r["f"].As<INode>();
                return MapToFact(node, ReadEmbedding(node));
            }).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Fact>> FindMentioningAsync(
        IReadOnlyCollection<string> names, MemoryScope scope, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(scope);
        var lowered = names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim().ToLowerInvariant()).Distinct().ToList();
        if (lowered.Count == 0 || limit <= 0) return [];
        var parameters = new Dictionary<string, object?> { ["names"] = lowered, ["limit"] = limit };
        if (scope.HasOwnerFilter) parameters["ownerId"] = scope.OwnerId;
        var cypher = FactQueries.FindMentioning(scope.HasOwnerFilter, scope.IncludeShared);
        return await _tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return records.Select(r => MapToFact(r["f"].As<INode>(), embedding: null)).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Fact>> FindOwnerMentioningAsync(
        IReadOnlyCollection<string> names, float[]? queryEmbedding, IReadOnlyCollection<string> excludeFactIds, int limit,
        DateTimeOffset now, MemoryScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(excludeFactIds);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 1000);
        var lowered = names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim().ToLowerInvariant()).Distinct().ToList();
        if (lowered.Count == 0 || limit == 0 || !scope.HasOwnerFilter) return [];
        var byEmbedding = queryEmbedding is { Length: > 0 };
        var parameters = new Dictionary<string, object?>
        {
            ["names"] = lowered,
            ["excludeIds"] = excludeFactIds.ToList(),
            ["limit"] = limit,
            ["now"] = now.ToString("O"),
            ["ownerId"] = scope.OwnerId,
        };
        if (byEmbedding) parameters["embedding"] = queryEmbedding!.ToList();
        var cypher = FactQueries.FindOwnerMentioning(byEmbedding);
        return await _tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return records.Select(r => MapToFact(r["f"].As<IReadOnlyDictionary<string, object>>(), embedding: null)).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Fact>> FindOwnerClosestAsync(
        float[]? queryEmbedding, IReadOnlyCollection<string> excludeFactIds, int limit,
        DateTimeOffset now, MemoryScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(excludeFactIds);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 1000);
        if (limit == 0 || !scope.HasOwnerFilter) return [];
        var byEmbedding = queryEmbedding is { Length: > 0 };
        var parameters = new Dictionary<string, object?>
        {
            ["excludeIds"] = excludeFactIds.ToList(),
            ["limit"] = limit,
            ["now"] = now.ToString("O"),
            ["ownerId"] = scope.OwnerId,
        };
        if (byEmbedding) parameters["embedding"] = queryEmbedding!.ToList();
        var cypher = FactQueries.FindOwnerClosest(byEmbedding);
        return await _tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return records.Select(r => MapToFact(r["f"].As<IReadOnlyDictionary<string, object>>(), embedding: null)).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Fact>> GetByObjectAsync(
        string @object, MemoryScope? scope = null, CancellationToken cancellationToken = default)
    {
        bool hasOwner = scope?.HasOwnerFilter == true;
        bool includeShared = scope?.IncludeShared ?? true;
        var cypher = FactQueries.GetByObject(hasOwner, includeShared);
        var parameters = new Dictionary<string, object?> { ["object"] = @object };
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        return await _tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return records.Select(r =>
            {
                var node = r["f"].As<INode>();
                return MapToFact(node, ReadEmbedding(node));
            }).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>How a scoped vector search runs.</summary>
    private enum OwnerFirstPlan
    {
        /// <summary>The global index, filtered afterwards (a large owner, or owner-first off).</summary>
        Index,
        /// <summary>An exact scan of the owner's rows (and the shared ones, when included): nothing to crowd.</summary>
        Scan,
        /// <summary>Shared included but large: the owner's rows scanned exactly, merged with the index (for shared).</summary>
        ScanOwnerPlusIndex,
    }

    /// <summary>
    /// The owner is scanned when it holds at most the threshold of facts; shared rows ride along in the scan
    /// only while the shared corpus is small too (otherwise they come from the index and the two are merged).
    /// Counts are capped at threshold + 1 and cached briefly (<see cref="OwnerRowCounts"/>).
    /// </summary>
    private async Task<OwnerFirstPlan> PlanOwnerFirstAsync(string ownerId, bool includeShared, CancellationToken cancellationToken)
    {
        // An owner literally named like the shared key would read shared rows as its own on the scan path.
        if (_ownerFirstThreshold <= 0 || ownerId == OwnerKeyShared) return OwnerFirstPlan.Index;
        if (await CountCappedAsync(FactQueries.CountOwnerFactsCapped, $"Fact|owner|{ownerId}", ownerId, cancellationToken).ConfigureAwait(false)
            > _ownerFirstThreshold)
            return OwnerFirstPlan.Index;
        if (!includeShared) return OwnerFirstPlan.Scan;
        return await CountCappedAsync(FactQueries.CountSharedFactsCapped, "Fact|shared", null, cancellationToken).ConfigureAwait(false)
               <= _ownerFirstThreshold
            ? OwnerFirstPlan.Scan
            : OwnerFirstPlan.ScanOwnerPlusIndex;
    }

    private async Task<int> CountCappedAsync(string cypher, string key, string? ownerId, CancellationToken cancellationToken)
    {
        async Task<int> CountAsync() =>
            await _tx.ReadAsync(async runner =>
            {
                var cursor = await runner.RunAsync(cypher, new Dictionary<string, object?>
                {
                    ["ownerId"] = ownerId,
                    // Counted only up to one past the threshold; int.MaxValue must not wrap (review round 2).
                    ["cap"] = (long)_ownerFirstThreshold + 1,
                }).ConfigureAwait(false);
                var record = await cursor.SingleAsync().ConfigureAwait(false);
                return record["n"].As<int>();
            }, cancellationToken).ConfigureAwait(false);
        // DRT-PAUSE: refreshed in the background only where the runner says no write unit is open; a background read
        // must not inherit a unit's transaction (unknown counts as open).
        // R9-EXACT-VECTOR-SCORES: with exact scores the plan follows a fresh count, never the 30-second cached one, so two
        // equal stores take the same path whatever their timing (11 Dec: a replay that ran faster than its recording kept
        // the cached count past the threshold and scanned 19 searches longer, and diverged at request 2,847).
        return _ownerRowCounts is null || _exactVectorScores
            ? await CountAsync().ConfigureAwait(false)
            : await _ownerRowCounts.GetAsync(key, CountAsync,
                refreshInBackground: _tx.InWriteUnit == false && !OwnerRowCounts.CountInLine).ConfigureAwait(false);
    }

    /// <summary>Two result lists as one: each fact once, at its best score, best first, at most <paramref name="limit"/>.</summary>
    private static List<(Fact, double)> MergeByScore(List<(Fact, double)> a, List<(Fact, double)> b, int limit) =>
        ScoredMerge.ByScore(a, b, fact => fact.FactId, limit);

    /// <summary>
    /// Scores this owner's OWN facts directly, bypassing the global vector index.
    /// </summary>
    /// <remarks>
    /// Extracted because two different conditions now reach it — a totally empty scoped result, and
    /// (opt-in) a short one — and two copies of a fallback drift. Bounded by one owner's rows rather
    /// than by the corpus, which is what makes it affordable for the small tenant and effective for
    /// the crowded one.
    /// </remarks>
    private async Task<List<(Fact, double)>> OwnerScopedScanAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope scope,
        bool includeShared,
        bool currentValidTime,
        CancellationToken cancellationToken) =>
        await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(
                FactQueries.SearchByVectorOwnerScopedFallback(includeShared, currentValidTime),
                new Dictionary<string, object?>
                {
                    ["embedding"] = queryEmbedding.ToList(),
                    ["limit"] = limit,
                    ["minScore"] = minScore,
                    ["ownerId"] = scope.OwnerId,
                }).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return records.Select(r =>
            {
                var node = r["node"].As<INode>();
                var score = r["score"].As<double>();
                return (MapToFact(node, ReadEmbedding(node)), score);
            }).ToList();
        }, cancellationToken).ConfigureAwait(false) ?? [];

    public Task<IReadOnlyList<(Fact Fact, double Score)>> SearchByVectorAsync(
        float[] queryEmbedding,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default) =>
        SearchByVectorAsync(queryEmbedding, ValidTimeMode.Ignore, limit, minScore, scope, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<(Fact Fact, double Score)>> SearchByVectorAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        DerivedFactMode derivedMode,
        CancellationToken cancellationToken) =>
        SearchByVectorAsync(
            queryEmbedding, ValidTimeMode.Ignore, limit, minScore, scope, cancellationToken, derivedMode);

    // The optional derived-mode argument on the implementation changes its signature. Bind the
    // six-parameter interface method explicitly so it cannot fall back to the ungated default.
    Task<IReadOnlyList<(Fact Fact, double Score)>> IFactRepository.SearchByVectorAsync(
        float[] queryEmbedding, ValidTimeMode validTime, int limit, double minScore,
        MemoryScope? scope, CancellationToken cancellationToken) =>
        SearchByVectorAsync(queryEmbedding, validTime, limit, minScore, scope, cancellationToken, DerivedFactMode.Include);

    public async Task<IReadOnlyList<(Fact Fact, double Score)>> SearchByVectorAsync(
        float[] queryEmbedding,
        ValidTimeMode validTime,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default,
        DerivedFactMode derivedMode = DerivedFactMode.Include)
    {
        // Boundary invariant: a zero-dimension (empty/degraded) query embedding has no semantic signal and
        // would throw a dimension mismatch at db.index.vector.queryNodes — short-circuit to an empty result.
        if (queryEmbedding is not { Length: > 0 }) return Array.Empty<(Fact, double)>();
        bool hasOwner = scope?.HasOwnerFilter == true;
        bool includeShared = scope?.IncludeShared ?? true;
        int topK = OwnerVectorOverFetch.InitialTopK(limit, hasOwner);

        // Recall-yield signal. The mean-7-of-60 starvation documented on OwnerVectorOverFetch was found by
        // a one-off study; nothing in the running system reported it. This span makes it standing. Started
        // AFTER the degraded-embedding short-circuit above, so a search that never reached the index does
        // not publish a zero-yield reading it never earned.
        using var activity = MemoryTelemetry.StartRecallSpan("memory.recall.fact_vector");
        _logger.LogDebug("Vector search facts, limit={Limit}, owner={Owner}", limit, scope?.OwnerId);

        var ranking = _rankingContext?.Current ?? _ranking;   // per-request intent (D3) overrides the configured ranking
        bool recencyRerank = ranking.RecencyRerankEnabled;
        var parameters = new Dictionary<string, object?>
        {
            ["embedding"] = queryEmbedding.ToList(),
            ["limit"] = limit,
            ["minScore"] = minScore,
        };
        bool currentValidTime = validTime == ValidTimeMode.Current;
        // Both gated queries read $now; supplied only when the gate is on, so an ungated query's
        // parameter set stays byte-identical to what it has always sent.
        if (currentValidTime) parameters["now"] = _clock.GetUtcNow().ToString("O");
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;
        if (recencyRerank) RerankParameters.Add(parameters, ranking, _decay, _clock.GetUtcNow());

        // G-14: a small owner is scored exactly (it cannot be crowded out of a global top-K it never asks for).
        var plan = hasOwner
            ? await PlanOwnerFirstAsync(scope!.OwnerId!, includeShared, cancellationToken).ConfigureAwait(false)
            : OwnerFirstPlan.Index;
        var ownerFirst = plan == OwnerFirstPlan.Scan;

        async Task<List<(Fact, double)>> QueryAsync(int width, CancellationToken ct, bool scan = false, bool? shared = null, string? filteredKey = null)
        {
            var cypher = FactQueries.SearchByVector(
                hasOwner, shared ?? includeShared, width, recencyRerank, currentValidTime,
                omitEmbedding: _omitEmbeddingsFromRecall,
                // Include (the default) leaves the query byte-for-byte what it has always been.
                excludeDerived: derivedMode == DerivedFactMode.Exclude,
                onlyDerived: derivedMode == DerivedFactMode.Only,
                ownerScan: scan,
                filteredOwner: filteredKey is not null,
                exactScore: _exactVectorScores);
            if (filteredKey is not null) parameters["ownerKey"] = filteredKey;
            return await _tx.ReadSingleAsync(async runner =>
            {
                var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
                var records = await cursor.ToListAsync().ConfigureAwait(false);
                return records.Select(r =>
                {
                    var score = r["score"].As<double>();
                    // Projected recall returns a MAP, not a Node, and carries no embedding to read.
                    if (_omitEmbeddingsFromRecall)
                        return (MapToFact(r["node"].As<IReadOnlyDictionary<string, object>>(), null), score);

                    var node = r["node"].As<INode>();
                    return (MapToFact(node, ReadEmbedding(node)), score);
                }).ToList();
            }, ct).ConfigureAwait(false) ?? [];
        }

        // G-16: on a server with owner-filtered indexes the owner's search filters inside the index, so it cannot be
        // crowded out: the owner's rows, then (shared included) the shared rows, merged by score. No widening, no scan.
        if (hasOwner && _filteredOwnerIndex)
        {
            var own = await QueryAsync(topK, cancellationToken, filteredKey: OwnerStorageKey.Encode(scope!.OwnerId)).ConfigureAwait(false);
            var filtered = includeShared
                ? MergeByScore(own, await QueryAsync(topK, cancellationToken, filteredKey: OwnerKeyShared).ConfigureAwait(false), limit)
                : own;
            activity?.SetTag("memory.vector.owner_scoped", true);
            activity?.SetTag("memory.vector.owner_first", "FilteredIndex");
            activity?.SetTag("memory.vector.returned", filtered.Count);
            return filtered.Select(r => (r.Item1, r.Item2)).ToList();
        }

        var results = await QueryAsync(topK, cancellationToken, scan: ownerFirst).ConfigureAwait(false);

        // The index is global, so the owner filter runs AFTER top-K and the owner's own rows can be
        // crowded out entirely by other tenants'. Measured on a 50-owner base, the owner received a
        // mean of 7 of 60 candidates and one question received none at all from a graph holding 504
        // of its own live, embedded, above-threshold facts. Empty is total failure, so it is worth
        // one wider query; anything non-empty is left alone, because escalating on "short" would tax
        // every small tenant forever.
        int? escalatedTopK = null;
        // An exact owner scan already saw every row the owner has: nothing to widen, nothing to rescue.
        if (ownerFirst) { }
        else if (OwnerVectorOverFetch.ShouldEscalate(results.Count, hasOwner)
            && await ShouldClimbLadderAsync(scope, includeShared, cancellationToken).ConfigureAwait(false))
        {
            var widened = OwnerVectorOverFetch.EscalatedTopK(topK);
            if (widened > topK)
            {
                _logger.LogDebug(
                    "Owner-scoped fact vector search returned nothing at topK={TopK}; retrying at {Widened}.",
                    topK, widened);
                escalatedTopK = widened;
                results = await QueryAsync(widened, cancellationToken).ConfigureAwait(false);
            }

            // LAST RESORT, and it removes a ceiling the widening alone cannot. EscalatedTopK is capped
            // at MaxTopK, so once more than that many foreign rows outrank this owner's, no widening
            // reaches them: measured 4 of 4 at 3,000 competing rows and 0 of 4 at 4,000, against a
            // production corpus of 36,489 facts. This scores the owner's OWN facts directly, so it is
            // bounded by one owner's data rather than by the corpus, and it runs only when the indexed
            // path and its escalation have both returned nothing.
            if (results.Count == 0)
            {
                _logger.LogDebug(
                    "Owner-scoped fact vector search still empty after widening to {Widened}; "
                    + "falling back to a scoped similarity scan.", escalatedTopK ?? topK);
                results = await OwnerScopedScanAsync(
                    queryEmbedding, limit, minScore, scope!, includeShared, currentValidTime,
                    cancellationToken).ConfigureAwait(false);
            }
        }
        else if (_rescueShortOwnerResults
                 && OwnerVectorOverFetch.ShouldRescueShortResult(results.Count, limit, hasOwner))
        {
            // 2.11. "Short still answers the question" is true for a small tenant and false for a
            // crowded one, and the returned count cannot tell them apart: question 5d3d2817 returned
            // 2 facts from a 710-fact graph with the answer present, and was answered wrongly.
            //
            // The rescue is the SCAN, not another widening. Widening is a second draw on the same
            // global index, and a tenant losing to 50 neighbours at top-60 usually loses again at
            // top-480. The scan is bounded by one owner's rows, so the small tenant this heuristic
            // was protecting pays less than it would for a wider index query.
            //
            // Takes whichever result is larger rather than replacing outright: the scan applies the
            // same minScore and orders by the same similarity, so a shorter scan result means the
            // owner genuinely holds no more, and discarding indexed rows for it would be a loss.
            _logger.LogDebug(
                "Owner-scoped fact vector search returned {Returned} of {Limit}; rescuing with a "
                + "scoped similarity scan.", results.Count, limit);
            var scanned = await OwnerScopedScanAsync(
                queryEmbedding, limit, minScore, scope!, includeShared, currentValidTime,
                cancellationToken).ConfigureAwait(false);
            if (scanned.Count > results.Count) results = scanned;
        }

        // G-14 with a large shared corpus: the owner's own rows are scanned exactly (never crowded) and merged
        // with the index results, which carry the shared rows.
        if (plan == OwnerFirstPlan.ScanOwnerPlusIndex)
            results = MergeByScore(results, await QueryAsync(topK, cancellationToken, scan: true, shared: false).ConfigureAwait(false), limit);

        if (activity is not null)
        {
            // Explicit null check rather than `activity?.SetTag(...)` per AgentMemoryDiagnostics' remarks:
            // the tag block is the only work here that exists purely to produce telemetry, so it is skipped
            // whole (no boxing, no allocation) when nobody is listening.
            //
            // owner_scoped separates the two populations: unscoped searches have no post-filter and so no
            // starvation to report, and folding them into an aggregate would dilute the very signal this
            // exists to raise. limit is the denominator — `returned` is capped by the Cypher's LIMIT $limit,
            // so 7 rows means something different at limit 10 than at limit 7.
            //
            // Success path only: a search that threw is left untagged rather than tagged `returned = 0`,
            // because a failed query measured nothing and a false zero here reads as starvation.
            activity.SetTag("memory.vector.owner_scoped", hasOwner);
            activity.SetTag("memory.vector.owner_first", plan.ToString());
            activity.SetTag("memory.vector.limit", limit);
            // A pure scan used no index width: none is reported rather than one nobody used.
            if (!ownerFirst) activity.SetTag("memory.vector.requested_topk", topK);
            // The width that ACTUALLY produced `returned`. Without it a consumer computing
            // returned / requested_topk gets a wrong ratio whenever escalation fired, because
            // `returned` then came from the widened query and `requested_topk` is the first pass.
            // Deriving it requires knowing the escalation rule, so it is emitted rather than implied.
            if (!ownerFirst) activity.SetTag("memory.vector.effective_topk", escalatedTopK ?? topK);
            activity.SetTag("memory.vector.returned", results.Count);
            activity.SetTag("memory.vector.escalated", escalatedTopK is not null);
            // Absent, never defaulted, when no second pass was issued: a width nobody asked for is not a
            // measurement. Same rule as LimitBinding, which is null rather than false when unmeasured.
            if (escalatedTopK is { } widenedTopK)
                activity.SetTag("memory.vector.escalated_topk", widenedTopK);
        }

        return results.Select(r => (r.Item1, r.Item2)).ToList();
    }

    public async Task<Fact?> FindDuplicateAsync(
        string subject, string predicate, float[] embedding, string? ownerId, double threshold,
        CancellationToken cancellationToken = default)
    {
        // Boundary invariant: a zero-dimension (empty/degraded) embedding can't address the vector index;
        // there is no duplicate to find, so short-circuit (caller then creates a new node).
        if (embedding is not { Length: > 0 }) return null;
        var cypher = FactQueries.FindDuplicate();
        var parameters = new Dictionary<string, object?>
        {
            ["embedding"] = embedding.ToList(),
            ["threshold"] = threshold,
            ["subject"] = subject,
            ["predicate"] = predicate,
            ["ownerKey"] = OwnerStorageKey.Encode(ownerId),
            ["ownerId"] = ownerId,
        };

        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            if (records.Count == 0) return null;
            var node = records[0]["node"].As<INode>();
            return MapToFact(node, ReadEmbedding(node));
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Fact?> MarkDeduplicatedAsync(string factId, double confidence, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Reinforcing fact {FactId} via dedup (confidence={Confidence}).", factId, confidence);
        return await _tx.WriteAsync(async runner =>
        {
            var cursor = await runner.RunAsync(FactQueries.MarkDeduplicated, new { id = factId, confidence }).ConfigureAwait(false);
            // 0/1-row read (not SingleAsync): the node can be concurrently hard-deleted between the dedup
            // lookup and this write (e.g. a destructive decay prune), leaving an empty result.
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            if (records.Count == 0) return null;
            var node = records[0]["f"].As<INode>();
            return MapToFact(node, ReadEmbedding(node));
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task CreateExtractedFromRelationshipAsync(string factId, string messageId, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Creating EXTRACTED_FROM: Fact {FactId} -> Message {MessageId}", factId, messageId);

        await _tx.WriteAsync(async runner =>
        {
            await runner.RunAsync(
                FactQueries.CreateExtractedFrom,
                new { factId, messageId }).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task CreateAboutRelationshipAsync(string factId, string entityId, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Creating ABOUT: Fact {FactId} -> Entity {EntityId}", factId, entityId);

        await _tx.WriteAsync(async runner =>
        {
            await runner.RunAsync(
                FactQueries.CreateAbout,
                new { factId, entityId }).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task CreateConversationFactRelationshipAsync(string conversationId, string factId, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Creating HAS_FACT: Conversation {ConversationId} -> Fact {FactId}", conversationId, factId);

        await _tx.WriteAsync(async runner =>
        {
            await runner.RunAsync(
                FactQueries.CreateConversationFact,
                new { conversationId, factId }).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    // The Fact idempotency key: the SPO triple scoped by owner_key (shared vs owned facts stay distinct, R1).
    // String components compare ordinally — matching Neo4j's exact-string MERGE — so the same triple maps to
    // the same surviving node both in the database and in the repository's by-triple lookups.
    private static (string, string, string, string) TripleKey(
        string subject, string predicate, string @object, string ownerKey)
        => (subject, predicate, @object, ownerKey);

    /// <summary>Maps from properties, so a projected MAP maps identically to a Node.</summary>
    /// <remarks>
    /// Recall payload projection returns <c>node {.*, embedding: NULL}</c> — a MAP, not a Node.
    /// Both paths share this body so the same stored row cannot map differently depending on
    /// which query fetched it.
    /// </remarks>
    private static Fact MapToFact(IReadOnlyDictionary<string, object> properties, float[]? embedding) =>
        new()
        {
            FactId = properties["id"].As<string>(),
            Subject = properties["subject"].As<string>(),
            Predicate = properties["predicate"].As<string>(),
            Object = properties["object"].As<string>(),
            OwnerId = properties.TryGetValue("owner_id", out var oid) ? oid.As<string>() : null,
            Category = properties.TryGetValue("category", out var cat) ? cat.As<string>() : null,
            Confidence = properties["confidence"].As<double>(),
            ValidFrom = properties.TryGetValue("valid_from", out var vf)
                                ? Neo4jDateTimeHelper.ReadNullableDateTimeOffset(vf)
                                : null,
            ValidUntil = properties.TryGetValue("valid_until", out var vu)
                                ? Neo4jDateTimeHelper.ReadNullableDateTimeOffset(vu)
                                : null,
            ValidFromPrecision = DatePrecisionProperty.Read(properties, "valid_from_precision"),
            ValidUntilPrecision = DatePrecisionProperty.Read(properties, "valid_until_precision"),
            OccurredOn = properties.TryGetValue("occurred_on", out var occurred)
                                ? Neo4jDateTimeHelper.ReadNullableDateTimeOffset(occurred)
                                : null,
            OccurredOnPrecision = DatePrecisionProperty.Read(properties, "occurred_on_precision"),
            InvalidatedAtUtc = properties.TryGetValue("invalidated_at", out var iat)
                                ? Neo4jDateTimeHelper.ReadNullableDateTimeOffset(iat)
                                : null,
            // 30.8. Null for everything except a prune-decayed node -- including every node
            // invalidated before this property existed, whose reason is genuinely unknowable and is
            // therefore left unknown rather than backfilled with a guess.
            InvalidatedReason = properties.TryGetValue("invalidated_reason", out var ir)
                                ? ir?.As<string>()
                                : null,
            Embedding = embedding,
            SourceMessageIds = properties.TryGetValue("source_message_ids", out var sm)
                                ? sm.As<IList<object>>().Select(v => v.ToString()!).ToList()
                                : Array.Empty<string>(),
            CreatedAtUtc = Neo4jDateTimeHelper.ReadDateTimeOffset(properties["created_at"]),
            Metadata = DeserializeMetadata(properties.TryGetValue("metadata", out var md) ? md.As<string>() : null)
        };

    internal static Fact MapToFact(INode node, float[]? embedding) =>
        MapToFact(node.Properties, embedding);

    private static float[]? ReadEmbedding(INode node)
    {
        if (!node.Properties.TryGetValue("embedding", out var ev) || ev is null) return null;
        return ev.As<IList<object>>().Select(v => Convert.ToSingle(v)).ToArray();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Five bounded range queries over clocks that already exist. The exactly-once invariant is a
    /// property of the predicates, not of post-processing: every bucket is disjoint by construction,
    /// which is what lets the feature be verified without a judge.
    /// </remarks>
    public async Task<FactDeltaRows> ListChangedInWindowAsync(
        DateTimeOffset since,
        DateTimeOffset until,
        MemoryScope? scope,
        int maxPerBucket,
        CancellationToken cancellationToken = default)
    {
        var hasOwner = scope?.OwnerId is not null;
        var includeShared = scope?.IncludeShared ?? false;
        var parameters = new Dictionary<string, object?>
        {
            ["since"] = since.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ["until"] = until.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ["limit"] = maxPerBucket,
        };
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        return await _tx.ReadAsync(async runner =>
        {
            async Task<List<Fact>> BucketAsync(string cypher)
            {
                var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
                var records = await cursor.ToListAsync().ConfigureAwait(false);
                return records.Select(r => MapToFact(r["f"].As<INode>(), embedding: null)).ToList();
            }

            var pairsCursor = await runner.RunAsync(
                FactQueries.DeltaSupersededPairs(hasOwner, includeShared), parameters).ConfigureAwait(false);
            var pairRecords = await pairsCursor.ToListAsync().ConfigureAwait(false);
            var pairs = pairRecords
                .Select(r => new SupersededFactPair(
                    MapToFact(r["old"].As<INode>(), embedding: null),
                    MapToFact(r["new"].As<INode>(), embedding: null)))
                .ToList();

            return new FactDeltaRows
            {
                NewFacts = await BucketAsync(FactQueries.DeltaNewFacts(hasOwner, includeShared)).ConfigureAwait(false),
                SupersededPairs = pairs,
                InvalidatedFacts = await BucketAsync(FactQueries.DeltaInvalidatedFacts(hasOwner, includeShared)).ConfigureAwait(false),
                ExpiredValidity = await BucketAsync(FactQueries.DeltaExpiredValidity(hasOwner, includeShared)).ConfigureAwait(false),
                NewlyDueProspective = await BucketAsync(FactQueries.DeltaNewlyDueProspective(hasOwner, includeShared)).ConfigureAwait(false),
            };
        }, cancellationToken).ConfigureAwait(false) ?? new FactDeltaRows();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// Both halves run against the <c>fact_valid_from_idx</c> / <c>fact_valid_until_idx</c> range
    /// indexes when the <c>delta-recall</c> extension is active — the same clocks, so the same indexes
    /// serve both features and firing adds no schema of its own. Without that extension the query is
    /// still <b>correct</b>, just planned as an owner seek plus a property filter, which is a disclosed
    /// cost rather than a hidden one.
    /// </para>
    /// <para>
    /// The expiry horizon is computed here, in C#, and passed as ISO-8601 — no Cypher duration
    /// arithmetic, matching how <c>$now</c> already travels and keeping one clock authority.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<Fact>> SearchDecayedFactsAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        // The same boundary invariant as every other vector search here: a zero-dimension embedding has
        // no semantic signal and would throw a dimension mismatch inside the index call.
        if (queryEmbedding is not { Length: > 0 }) return [];

        var hasOwner = scope?.HasOwnerFilter == true;
        var includeShared = scope?.IncludeShared ?? true;
        var parameters = new Dictionary<string, object?>
        {
            ["embedding"] = queryEmbedding.ToList(),
            ["limit"] = limit,
            ["minScore"] = minScore,
        };
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        // NO escalation ladder, deliberately. SearchByVectorAsync widens its top-K when an owner is
        // starved by the global index; this probe does not. If the global top-K starves, the tombstone
        // silently does not render -- the correct failure direction for a line whose entire job is
        // honesty about absence, and the wrong place to spend a second and third query.
        var cypher = FactQueries.SearchDecayedByVector(hasOwner, includeShared, limit);
        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return (IReadOnlyList<Fact>)records
                .Select(r => MapToFact(r["node"].As<IReadOnlyDictionary<string, object>>(), null))
                .ToList();
        }, cancellationToken).ConfigureAwait(false) ?? [];
    }

    /// <inheritdoc/>
    public async Task<ProspectiveDueResult> GetDueFactsAsOfAsync(
        DateTimeOffset since,
        DateTimeOffset validAsOf,
        DateTimeOffset systemAsOf,
        TimeSpan expiringWindow,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        var hasOwner = scope?.OwnerId is not null;
        var includeShared = scope?.IncludeShared ?? false;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var parameters = new Dictionary<string, object?>
        {
            ["since"] = since.ToString("O", culture),
            // The horizon hangs off the VALID-time clock, not the machine's: an as-of read asks what
            // was about to expire THEN, and measuring the window from now would answer a question
            // nobody asked.
            ["validAsOf"] = validAsOf.ToString("O", culture),
            ["systemAsOf"] = systemAsOf.ToString("O", culture),
            ["expiryHorizon"] = (validAsOf + expiringWindow).ToString("O", culture),
            ["limit"] = limit,
        };
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        return await _tx.ReadSingleAsync(async runner =>
        {
            async Task<List<Fact>> SectionAsync(string cypher)
            {
                var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
                var records = await cursor.ToListAsync().ConfigureAwait(false);
                return records.Select(r => MapToFact(r["f"].As<INode>(), embedding: null)).ToList();
            }

            return new ProspectiveDueResult
            {
                Due = await SectionAsync(TemporalQueries.GetDueFactsAsOf(hasOwner, includeShared))
                    .ConfigureAwait(false),
                Expiring = await SectionAsync(TemporalQueries.GetExpiringFactsAsOf(hasOwner, includeShared))
                    .ConfigureAwait(false),
            };
        }, cancellationToken).ConfigureAwait(false) ?? ProspectiveDueResult.Empty;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<Fact>> GetFactsSharingAliasedEntitiesAsync(
        IReadOnlyList<string> seedFactIds,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(seedFactIds);

        // No seeds is not an empty traversal, it is no traversal: the query would match every aliased
        // entity's facts with nothing anchoring them to the question.
        if (seedFactIds.Count == 0 || limit <= 0) return Array.Empty<Fact>();

        var hasOwner = scope?.OwnerId is not null;
        var includeShared = scope?.IncludeShared ?? false;
        var parameters = new Dictionary<string, object?>
        {
            ["seedFactIds"] = seedFactIds.ToList(),
            ["limit"] = limit,
        };
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        return await RunAliasHopAsync(
            FactQueries.GetFactsSharingAliasedEntities(hasOwner, includeShared),
            parameters, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<Fact>> GetFactsSharingAliasedEntitiesAsOfAsync(
        IReadOnlyList<string> seedFactIds,
        DateTimeOffset validAsOf,
        DateTimeOffset systemAsOf,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(seedFactIds);
        if (seedFactIds.Count == 0 || limit <= 0) return Array.Empty<Fact>();

        var hasOwner = scope?.OwnerId is not null;
        var includeShared = scope?.IncludeShared ?? false;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var parameters = new Dictionary<string, object?>
        {
            ["seedFactIds"] = seedFactIds.ToList(),
            ["limit"] = limit,
            ["validAsOf"] = validAsOf.ToString("O", culture),
            ["systemAsOf"] = systemAsOf.ToString("O", culture),
        };
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        return await RunAliasHopAsync(
            FactQueries.GetFactsSharingAliasedEntitiesAsOf(hasOwner, includeShared),
            parameters, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Shared execution for the two alias-hop overloads, which differ only in their Cypher.</summary>
    private async Task<IReadOnlyList<Fact>> RunAliasHopAsync(
        string cypher, Dictionary<string, object?> parameters, CancellationToken cancellationToken)
    {
        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            // Embeddings are not fetched: these facts arrive by traversal rather than by similarity,
            // so there is no score to carry and nothing downstream re-ranks them.
            return (IReadOnlyList<Fact>)records
                .Select(r => MapToFact(r["f"].As<INode>(), embedding: null)).ToList();
        }, cancellationToken).ConfigureAwait(false) ?? Array.Empty<Fact>();
    }

    /// <inheritdoc/>
    public async Task<ProspectiveDueResult> GetDueFactsAsync(
        DateTimeOffset since,
        DateTimeOffset now,
        TimeSpan expiringWindow,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        var hasOwner = scope?.OwnerId is not null;
        var includeShared = scope?.IncludeShared ?? false;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var parameters = new Dictionary<string, object?>
        {
            ["since"] = since.ToString("O", culture),
            ["now"] = now.ToString("O", culture),
            ["expiryHorizon"] = (now + expiringWindow).ToString("O", culture),
            ["limit"] = limit,
        };
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        return await _tx.ReadSingleAsync(async runner =>
        {
            async Task<List<Fact>> SectionAsync(string cypher)
            {
                var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
                var records = await cursor.ToListAsync().ConfigureAwait(false);
                return records.Select(r => MapToFact(r["f"].As<INode>(), embedding: null)).ToList();
            }

            return new ProspectiveDueResult
            {
                Due = await SectionAsync(FactQueries.GetDueFacts(hasOwner, includeShared))
                    .ConfigureAwait(false),
                Expiring = await SectionAsync(FactQueries.GetExpiringFacts(hasOwner, includeShared))
                    .ConfigureAwait(false),
            };
        }, cancellationToken).ConfigureAwait(false) ?? ProspectiveDueResult.Empty;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<Fact>> GetUpcomingFactsAsync(
        DateTimeOffset now, DateTimeOffset until, int limit, MemoryScope? scope, CancellationToken cancellationToken = default)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        return ReadDatedFactsAsync(
            FactQueries.GetUpcomingFacts(scope?.OwnerId is not null, scope?.IncludeShared ?? false),
            new Dictionary<string, object?>
            {
                ["now"] = now.ToString("O", culture),
                ["until"] = until.ToString("O", culture),
                ["limit"] = limit,
            },
            scope, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<Fact>> GetFactsInWindowAsync(
        DateTimeOffset start, DateTimeOffset end, int limit, MemoryScope? scope, CancellationToken cancellationToken = default)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        return ReadDatedFactsAsync(
            FactQueries.GetFactsInWindow(scope?.OwnerId is not null, scope?.IncludeShared ?? false),
            new Dictionary<string, object?>
            {
                ["start"] = start.ToString("O", culture),
                ["end"] = end.ToString("O", culture),
                ["limit"] = limit,
            },
            scope, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<Fact?> FindAnchorFactAsync(
        string anchor, DateTimeOffset now, MemoryScope? scope, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(anchor);
        // "go-live" is also written "go live" and "golive": hyphens read as spaces on both sides, and the joined form too.
        var spaced = anchor.Trim().ToLowerInvariant().Replace('-', ' ');
        var anchors = new[] { spaced, spaced.Replace(" ", "", StringComparison.Ordinal) }
            .Distinct(StringComparer.Ordinal).ToArray();
        var candidates = await ReadDatedFactsAsync(
            FactQueries.FindAnchorCandidates(scope?.OwnerId is not null, scope?.IncludeShared ?? false),
            new Dictionary<string, object?> { ["anchors"] = anchors, ["limit"] = MaxAnchorCandidates, ["datedWords"] = DatedWords },
            scope, cancellationToken).ConfigureAwait(false);
        return ChooseAnchor(candidates, now);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<Fact>> GetOverlappingFactsAsync(
        IReadOnlyList<TimeWindow> windows, IReadOnlyCollection<string> excludeFactIds, int limit, MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(excludeFactIds);
        if (windows.Count == 0 || limit <= 0) return Task.FromResult<IReadOnlyList<Fact>>(Array.Empty<Fact>());
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        return ReadDatedFactsAsync(
            FactQueries.GetOverlappingFacts(scope?.OwnerId is not null, scope?.IncludeShared ?? false),
            new Dictionary<string, object?>
            {
                ["windows"] = windows.Select(w => new Dictionary<string, object?>
                {
                    ["start"] = w.StartUtc.ToString("O", culture),
                    ["end"] = w.EndUtc.ToString("O", culture),
                }).ToList(),
                ["exclude"] = excludeFactIds.ToList(),
                ["limit"] = limit,
            },
            scope, cancellationToken);
    }

    /// <summary>
    /// Words shaped like a date, as Cypher reads them (Java regex, no backslashes): an ISO date, a month name and a day,
    /// a day and a month name. A candidate anchor without a date field must match it.
    /// </summary>
    private const string DatedWords =
        "(?i).*([0-9]{4}-[0-9]{2}-[0-9]{2}|(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*[.]?[ ]+[0-9]|[0-9]+(st|nd|rd|th)?[ ]+(of[ ]+)?(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)).*";

    /// <summary>How many facts naming an anchor are weighed for its date.</summary>
    private const int MaxAnchorCandidates = 25;

    /// <summary>
    /// The candidate that states the anchor's own date, carrying that date as <see cref="Fact.OccurredOn"/> (or its
    /// <see cref="Fact.ValidFrom"/>): its date fields, or else the date its words state. A date that is only the day the
    /// fact was learned ("Diego will open the office on go-live day", stamped the day it was said) is no date of the
    /// anchor's, so it is never chosen: no window is better than a wrong one. Nor is a date stored only to the month or the
    /// year. A date still ahead wins, then the nearest.
    /// </summary>
    internal static Fact? ChooseAnchor(IReadOnlyList<Fact> candidates, DateTimeOffset now)
    {
        Fact? best = null;
        DateTimeOffset bestDate = default;
        foreach (var fact in candidates)
        {
            var date = fact.OccurredOn ?? fact.ValidFrom;
            var fromWords = false;
            // A month or a year ("the launch in December", stored at December 1) is no day to centre a week on: only the
            // words can still give one.
            var coarse = (fact.OccurredOn is not null ? fact.OccurredOnPrecision : fact.ValidFromPrecision)
                is DatePrecision.Month or DatePrecision.Year;
            if (date is null || coarse || date.Value.UtcDateTime.Date == fact.CreatedAtUtc.UtcDateTime.Date)
            {
                var read = AgentMemory.Core.Memory.FactDateReader.Read($"{fact.Subject} {fact.Predicate} {fact.Object}", fact.CreatedAtUtc);
                date = read?.OccurredOn ?? read?.ValidFrom;
                fromWords = date is not null;
            }

            if (date is not { } stated || (!fromWords && stated.UtcDateTime.Date == fact.CreatedAtUtc.UtcDateTime.Date)) continue;
            if (best is null || Better(stated, bestDate, now))
            {
                best = fromWords ? fact with { OccurredOn = stated, OccurredOnPrecision = DatePrecision.Day } : fact;
                bestDate = stated;
            }
        }

        return best;

        static bool Better(DateTimeOffset candidate, DateTimeOffset current, DateTimeOffset now)
        {
            var today = now.UtcDateTime.Date;
            var candidateAhead = candidate.UtcDateTime.Date >= today;
            var currentAhead = current.UtcDateTime.Date >= today;
            if (candidateAhead != currentAhead) return candidateAhead;
            return (candidate - now).Duration() < (current - now).Duration();
        }
    }

    /// <summary>One read of facts by time, mapped without embeddings: these reads never score by similarity.</summary>
    private async Task<IReadOnlyList<Fact>> ReadDatedFactsAsync(
        string cypher, Dictionary<string, object?> parameters, MemoryScope? scope, CancellationToken cancellationToken)
    {
        if (scope?.OwnerId is not null) parameters["ownerId"] = scope.OwnerId;
        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return (IReadOnlyList<Fact>)records.Select(r => MapToFact(r["f"].As<INode>(), embedding: null)).ToList();
        }, cancellationToken).ConfigureAwait(false) ?? Array.Empty<Fact>();
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<Fact>> GetGroupFactsAsync(
        string subjectKey,
        string predicateKey,
        MemoryScope? scope,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var hasOwner = scope?.OwnerId is not null;
        var includeShared = scope?.IncludeShared ?? false;
        var parameters = new Dictionary<string, object?>
        {
            ["subjectKey"] = subjectKey,
            ["predicateKey"] = predicateKey,
            ["limit"] = limit,
        };
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        return await _tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(
                DerivedFactQueries.GetGroupFacts(hasOwner, includeShared), parameters)
                .ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return (IReadOnlyList<Fact>)records
                .Select(r => MapToFact(r["f"].As<INode>(), embedding: null))
                .ToList();
        }, cancellationToken).ConfigureAwait(false) ?? [];
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The embedding is written in the same statement rather than through the follow-up sub-write
    /// <see cref="UpsertAsync"/> uses, because a derived fact's whole purpose is to be <i>retrievable</i>
    /// — an aggregate with a null embedding is invisible to the vector recall it was materialised for,
    /// and would leave the feature's "flag on, zero derived facts surfaced" void witness pointing at
    /// retrieval when the defect was in the write.
    /// </remarks>
    public async Task<Fact> UpsertDerivedAsync(
        Fact fact,
        IReadOnlyList<string> inputFactIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fact);
        ArgumentNullException.ThrowIfNull(inputFactIds);

        var derivationKey = DerivationKey.For(fact);
        _logger.LogDebug(
            "Upserting derived fact {Id} ({Key}) from {InputCount} inputs",
            fact.FactId, derivationKey, inputFactIds.Count);
        NoteShared([fact]);

        return await _tx.WriteAsync(async runner =>
        {
            var parameters = new Dictionary<string, object?>
            {
                ["derivationKey"] = derivationKey,
                ["id"] = fact.FactId,
                ["subject"] = fact.Subject,
                ["predicate"] = fact.Predicate,
                ["object"] = fact.Object,
                ["ownerId"] = fact.OwnerId,
                ["confidence"] = fact.Confidence,
                // Empty means "no vector", the same convention every other repository uses, and the
                // boundary invariant the empty-embedding sweep pinned across all nine vector searches.
                ["embedding"] = fact.Embedding is { Length: > 0 } ? fact.Embedding.ToList() : null,
                ["operator"] = fact.Metadata.GetDerivationOperator()?.ToString(),
                ["derivation"] = fact.Metadata.GetDerivation(),
                ["now"] = _clock.GetUtcNow().ToString(
                    "O", System.Globalization.CultureInfo.InvariantCulture),
                ["metadata"] = SerializeMetadata(fact.Metadata),
                ["inputFactIds"] = inputFactIds.ToList(),
            };

            var cursor = await runner.RunAsync(DerivedFactQueries.UpsertDerived, parameters)
                .ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            // UNWIND over the inputs returns one row per edge merged. The node is the same on every
            // row; taking the first avoids a SingleAsync that would throw for any group of more than
            // one input -- which is every group, since no evaluator aggregates fewer than two.
            var node = records[0]["f"].As<INode>();
            return MapToFact(node, fact.Embedding);
        }, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"Derived fact upsert returned no row for derivation key {derivationKey}.");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// One batched query for the whole recalled fact section, anchored on ids the caller already holds.
    /// No owner clause is needed and none is added: <c>SupersedeAsync</c> guards both ends of the edge
    /// with a same-owner check even on the unscoped path, so a chain cannot cross owners — asserted by
    /// an owner-isolation integration test rather than assumed.
    /// </remarks>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<SupersededFact>>>
        GetSupersessionPredecessorsAsync(
            IReadOnlyList<string> factIds,
            int maxChainLength,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(factIds);

        // Nothing to anchor on: skip the round trip entirely rather than issue a query whose result is
        // always empty. Projection runs per recall, so this is the common case for a section with no
        // facts at all.
        if (factIds.Count == 0 || maxChainLength <= 0)
        {
            return new Dictionary<string, IReadOnlyList<SupersededFact>>(StringComparer.Ordinal);
        }

        _logger.LogDebug(
            "Reading supersession predecessors for {Count} fact(s), chain cap {Cap}",
            factIds.Count, maxChainLength);

        return await _tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(
                FactQueries.GetSupersessionPredecessors,
                new { factIds = factIds.ToArray(), maxChain = maxChainLength }).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);

            var result = new Dictionary<string, IReadOnlyList<SupersededFact>>(StringComparer.Ordinal);
            foreach (var record in records)
            {
                var factId = record["factId"].As<string>();
                if (string.IsNullOrEmpty(factId)) continue;

                var chain = record["chain"].As<IList<object>>()
                    .Select(entry => entry.As<IDictionary<string, object>>())
                    .Select(entry => new SupersededFact(
                        entry.TryGetValue("object", out var o) ? o?.ToString() ?? string.Empty : string.Empty,
                        entry.TryGetValue("invalidated_at", out var iat)
                            ? Neo4jDateTimeHelper.ReadNullableDateTimeOffset(iat)
                            : null,
                        entry.TryGetValue("valid_until", out var vu)
                            ? Neo4jDateTimeHelper.ReadNullableDateTimeOffset(vu)
                            : null)
                    {
                        ValidUntilPrecision = DatePrecisionProperty.FromStored(
                            entry.TryGetValue("valid_until_precision", out var vup) ? vup as string : null),
                    })
                    .ToList();

                if (chain.Count > 0) result[factId] = chain;
            }

            return (IReadOnlyDictionary<string, IReadOnlyList<SupersededFact>>)result;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PagedResult<Fact>> GetPageWithoutEmbeddingAsync(
        int limit,
        CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Getting up to {Limit} facts without embeddings", limit);

        return await _tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(FactQueries.GetPageWithoutEmbedding, new { limit = limit + 1 }).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            var items = records.Select(r =>
            {
                var node = r["f"].As<INode>();
                return MapToFact(node, null);
            }).ToList();
            return PaginationHelper.ApplyPagination(items, limit);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateEmbeddingAsync(
        string factId,
        float[] embedding,
        CancellationToken cancellationToken = default)
    {
        // Never overwrite with a zero-length vector — keep `embedding` NULL so the node stays
        // re-queueable for the back-fill rather than being poisoned with `[]`.
        if (embedding.Length == 0)
        {
            _logger.LogDebug("Skipping empty embedding update for fact {Id}.", factId);
            return;
        }

        _logger.LogDebug("Updating embedding for fact {Id}", factId);

        await _tx.WriteAsync(async runner =>
        {
            await runner.RunAsync(
                FactQueries.UpdateEmbedding,
                new { id = factId, embedding = embedding.ToList() }).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> DeleteAsync(string factId, MemoryScope? scope = null, CancellationToken cancellationToken = default)
    {
        bool hasOwner = scope?.HasOwnerFilter == true;
        _logger.LogDebug("Deleting fact {Id}, owner={Owner}", factId, scope?.OwnerId);

        var cypher = FactQueries.Delete(hasOwner, _identityEventDetailsEnabled);

        return await _tx.WriteAsync(async runner =>
        {
            var cursor = hasOwner
                ? await runner.RunAsync(cypher, new Dictionary<string, object> { ["factId"] = factId, ["ownerId"] = scope!.OwnerId! }).ConfigureAwait(false)
                : await runner.RunAsync(cypher, new { factId }).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return records.Count > 0 && records[0]["deleted"].As<bool>();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> InvalidateAsync(string factId, MemoryScope? scope = null, CancellationToken cancellationToken = default)
    {
        bool hasOwner = scope?.HasOwnerFilter == true;
        _logger.LogDebug("Invalidating fact {Id}, owner={Owner}", factId, scope?.OwnerId);

        var cypher = FactQueries.Invalidate(hasOwner);
        string now = _clock.GetUtcNow().ToString("O");

        return await _tx.WriteAsync(async runner =>
        {
            var parameters = new Dictionary<string, object?> { ["id"] = factId, ["now"] = now };
            if (hasOwner) parameters["ownerId"] = scope!.OwnerId;
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return records.Count > 0 && records[0]["invalidated"].As<bool>();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> SupersedeAsync(string loserFactId, string winnerFactId, MemoryScope? scope = null, CancellationToken cancellationToken = default)
    {
        bool hasOwner = scope?.HasOwnerFilter == true;
        _logger.LogDebug("Superseding fact {Loser} with {Winner}, owner={Owner}", loserFactId, winnerFactId, scope?.OwnerId);

        var cypher = FactQueries.Supersede(hasOwner);
        string now = _clock.GetUtcNow().ToString("O");

        return await _tx.WriteAsync(async runner =>
        {
            var parameters = new Dictionary<string, object?> { ["loserId"] = loserFactId, ["winnerId"] = winnerFactId, ["now"] = now, ["reinforceAlpha"] = _reinforceAlpha };
            if (hasOwner) parameters["ownerId"] = scope!.OwnerId;
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return records.Count > 0 && records[0]["superseded"].As<bool>();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> SupersedeAsync(
        string loserFactId, string winnerFactId, FactClosureReason reason, DateTimeOffset? changedAt,
        MemoryScope? scope = null, CancellationToken cancellationToken = default)
    {
        bool hasOwner = scope?.HasOwnerFilter == true;
        _logger.LogDebug("Superseding fact {Loser} with {Winner} ({Reason}), owner={Owner}", loserFactId, winnerFactId, reason, scope?.OwnerId);

        var cypher = FactQueries.SupersedeWithReason(hasOwner);
        string now = _clock.GetUtcNow().ToString("O");

        return await _tx.WriteAsync(async runner =>
        {
            var parameters = new Dictionary<string, object?>
            {
                ["loserId"] = loserFactId, ["winnerId"] = winnerFactId, ["now"] = now,
                ["reason"] = reason == FactClosureReason.Correction ? "correction" : "change",
                ["changedAt"] = changedAt?.ToString("O"),
                ["reinforceAlpha"] = _reinforceAlpha,
            };
            if (hasOwner) parameters["ownerId"] = scope!.OwnerId;
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return records.Count > 0 && records[0]["superseded"].As<bool>();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> FindLatestObjectAsync(
        IReadOnlyCollection<string> subjects, IReadOnlyCollection<string> predicates, MemoryScope scope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subjects);
        ArgumentNullException.ThrowIfNull(predicates);
        ArgumentNullException.ThrowIfNull(scope);
        if (!scope.HasOwnerFilter || subjects.Count == 0 || predicates.Count == 0) return null;

        var parameters = new Dictionary<string, object>
        {
            ["ownerId"] = scope.OwnerId!,
            ["subjectKeys"] = subjects.Select(MemoryTripleCanonicalizer.CanonicalValue).Distinct().ToList(),
            ["predicateKeys"] = predicates.Select(MemoryTripleCanonicalizer.Canonical).Distinct().ToList(),
            ["now"] = _clock.GetUtcNow().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        };
        return await _tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(
                scope.IncludeShared ? FactQueries.FindLatestObjectOrShared : FactQueries.FindLatestObject, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return records.Count == 0 ? null : records[0]["object"].As<string?>();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Fact?> FindByTripleAsync(string subject, string predicate, string @object, MemoryScope? scope = null, CancellationToken cancellationToken = default)
    {
        bool hasOwner = scope?.HasOwnerFilter == true;
        bool includeShared = scope?.IncludeShared ?? true;
        _logger.LogDebug("Finding fact by triple ({Subject}, {Predicate}, {Object}), owner={Owner}", subject, predicate, @object, scope?.OwnerId);

        var cypher = FactQueries.FindByTriple(hasOwner, includeShared);

        // Canonicalized in C#, exactly as the write path does. Cypher's toLower() and
        // ToLowerInvariant disagree on U+0130, so computing the key here is what keeps a lookup and a
        // MERGE talking about the same triple.
        // Dictionary<string, object>, matching the driver's IDictionary overload that every other
        // parameterized read here uses. A nullable value type binds to RunAsync(string, object)
        // instead and the query silently takes a different path.
        var parameters = new Dictionary<string, object>
        {
            ["subjectKey"] = MemoryTripleCanonicalizer.CanonicalValue(subject),
            ["predicateKey"] = MemoryTripleCanonicalizer.Canonical(predicate),
            ["objectKey"] = MemoryTripleCanonicalizer.CanonicalValue(@object),
        };
        if (hasOwner)
        {
            parameters["ownerKey"] = OwnerStorageKey.Encode(scope!.OwnerId);
            parameters["ownerId"] = scope.OwnerId!;
            if (includeShared) parameters["sharedOwnerKey"] = OwnerKeyShared;
        }

        return await _tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(cypher, parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            if (records.Count == 0) return null;
            var node = records[0]["f"].As<INode>();
            return MapToFact(node, ReadEmbedding(node));
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<(Fact Fact, double Score)>> SearchByVectorAsOfAsync(
        float[] queryEmbedding,
        DateTimeOffset asOf,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        DateTimeOffset? systemAsOf = null,
        CancellationToken cancellationToken = default)
    {
        // Boundary invariant: a zero-dimension (empty/degraded) query embedding short-circuits to empty.
        if (queryEmbedding is not { Length: > 0 }) return Array.Empty<(Fact, double)>();
        bool hasOwner = scope?.HasOwnerFilter == true;
        bool includeShared = scope?.IncludeShared ?? true;
        int topK = OwnerVectorOverFetch.InitialTopK(limit, hasOwner);

        // Recall-yield signal, on a span of its own. This path queries the same global vector index and
        // applies the owner filter after top-K, so it is exposed to the same starvation documented on
        // OwnerVectorOverFetch — but it is a different population from the live search: it reads a corpus
        // as it stood at a past clock reading, which was legitimately smaller. Sharing the live span name
        // would let a collapse in either be averaged away by the other, so they are named apart.
        // Started AFTER the degraded-embedding short-circuit above, so a search that never reached the
        // index does not publish a zero-yield reading it never earned.
        using var activity = MemoryTelemetry.StartRecallSpan("memory.recall.fact_vector_as_of");

        // D6 bitemporal: asOf is the valid-time clock; systemAsOf is the transaction clock (defaults to asOf
        // for ordinary single-clock recall — identical to the previous behaviour).
        _logger.LogDebug("Temporal vector search facts valid@{ValidAsOf} system@{SystemAsOf}, limit={Limit}, owner={Owner}",
            asOf, systemAsOf ?? asOf, limit, scope?.OwnerId);

        // G-14, the as-of twin of the live path: a small owner is scored exactly here too.
        var plan = hasOwner
            ? await PlanOwnerFirstAsync(scope!.OwnerId!, includeShared, cancellationToken).ConfigureAwait(false)
            : OwnerFirstPlan.Index;
        var ownerFirst = plan == OwnerFirstPlan.Scan;
        var parameters = new Dictionary<string, object?>
        {
            ["embedding"] = queryEmbedding.ToList(),
            ["limit"] = limit,
            ["minScore"] = minScore,
            ["validAsOf"] = asOf.UtcDateTime.ToString("O"),
            ["systemAsOf"] = (systemAsOf ?? asOf).UtcDateTime.ToString("O")
        };
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        async Task<List<(Fact, double)>> AsOfAsync(bool scan, bool shared) => await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(TemporalQueries.SearchFactsAsOf(hasOwner, shared, topK, ownerScan: scan), parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return records.Select(r =>
            {
                var node = r["node"].As<INode>();
                var score = r["score"].As<double>();
                return (MapToFact(node, ReadEmbedding(node)), score);
            }).ToList();
        }, cancellationToken).ConfigureAwait(false) ?? [];

        var results = await AsOfAsync(scan: ownerFirst, shared: includeShared).ConfigureAwait(false);
        if (plan == OwnerFirstPlan.ScanOwnerPlusIndex)
            results = MergeByScore(results, await AsOfAsync(scan: true, shared: false).ConfigureAwait(false), limit);

        if (activity is not null)
        {
            // Explicit null check rather than `activity?.SetTag(...)` per AgentMemoryDiagnostics' remarks:
            // the tag block is the only work here that exists purely to produce telemetry, so it is skipped
            // whole (no boxing, no allocation) when nobody is listening.
            //
            // Success path only: a search that threw measured nothing, and is left untagged rather than
            // tagged `returned = 0`, because a false zero here is indistinguishable from real starvation.
            activity.SetTag("memory.vector.owner_scoped", hasOwner);
            activity.SetTag("memory.vector.owner_first", plan.ToString());
            activity.SetTag("memory.vector.limit", limit);
            // As on the live path: a pure scan requests no top-K from any index.
            if (!ownerFirst) activity.SetTag("memory.vector.requested_topk", topK);
            activity.SetTag("memory.vector.returned", results.Count);
            // Constant false, and emitted anyway. This path issues exactly one query — the empty-result
            // widening belongs to the live search alone — so `escalated` records what happened, not a
            // choice that was weighed. It is emitted rather than omitted because omission is ambiguous:
            // an absent flag reads as an instrumentation gap, while a measured `false` lets a consumer
            // counting "total-failure recalls that got no second chance" find these rather than miss them.
            //
            // `effective_topk` is deliberately NOT emitted. On the live path it exists only because a
            // second, wider query can produce `returned` while `requested_topk` still names the first
            // pass. Here one width ever runs, so `requested_topk` IS the width that produced `returned`
            // and is a correct denominator by itself. Echoing it under a second name would publish a
            // distinction that does not exist and invite an alert on `effective_topk > requested_topk`,
            // a condition this path cannot reach. `escalated_topk` is absent for the same reason it is
            // absent on the live path's first pass: no second query was issued, so there is no width to
            // report, and a width nobody asked for is not a measurement.
            // effective_topk is emitted here too, even though it can only equal requested_topk on a
            // path that never escalates. The earlier reasoning - that a redundant tag "invites an
            // alert on effective_topk > requested_topk" - optimised for one consumer at the cost of
            // every consumer: omitting it means returned/effective_topk works on six spans and
            // silently breaks on this one, and an absent tag is indistinguishable from a site that
            // emits nothing. Uniform vocabulary across all eight spans beats a locally tidier one.
            if (!ownerFirst) activity.SetTag("memory.vector.effective_topk", topK);
            activity.SetTag("memory.vector.escalated", false);
        }

        return results;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Fact>> SearchByCanonicalPredicatesAsync(
        IReadOnlyList<string> canonicalPredicates,
        int limit,
        MemoryScope scope,
        CancellationToken cancellationToken = default,
        IReadOnlyList<string>? priorityPredicates = null,
        bool excludeDerived = false)
    {
        ArgumentNullException.ThrowIfNull(canonicalPredicates);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (canonicalPredicates.Count == 0)
            return Array.Empty<Fact>();

        // Same scope semantics as every other fact read: an owner filter only when one was asked
        // for, and shared facts included unless explicitly excluded.
        var hasOwner = scope?.HasOwnerFilter == true;
        var includeShared = scope?.IncludeShared ?? true;
        var parameters = new Dictionary<string, object?>
        {
            ["predicateKeys"] = canonicalPredicates.ToArray(),
            ["limit"] = limit
        };
        // Only bind the parameter when it is actually used, so the un-prioritised query stays
        // byte-identical and its plan cache entry is unchanged.
        var priorityKeys = priorityPredicates?.Where(p => !string.IsNullOrEmpty(p)).ToArray() ?? [];
        if (priorityKeys.Length > 0) parameters["priorityKeys"] = priorityKeys;
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(
                FactQueries.SearchByCanonicalPredicates(
                    hasOwner, includeShared, priorityKeys.Length > 0, excludeDerived),
                parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return (IReadOnlyList<Fact>)records
                .Select(record =>
                {
                    var node = record["f"].As<INode>();
                    return MapToFact(node, ReadEmbedding(node));
                })
                .ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The point-in-time twin of <see cref="SearchByCanonicalPredicatesAsync"/>. Identical in every
    /// respect except the four clock predicates, which are the whole reason it is a separate method:
    /// expansion returns a relation WHOLE, so a dropped clock here does not lose a row, it adds one —
    /// a present-day fact inside an answer about an earlier instant.
    /// </remarks>
    public async Task<IReadOnlyList<Fact>> SearchByCanonicalPredicatesAsOfAsync(
        IReadOnlyList<string> canonicalPredicates,
        int limit,
        MemoryScope scope,
        DateTimeOffset asOf,
        DateTimeOffset systemAsOf,
        CancellationToken cancellationToken = default,
        IReadOnlyList<string>? priorityPredicates = null)
    {
        ArgumentNullException.ThrowIfNull(canonicalPredicates);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (canonicalPredicates.Count == 0)
            return Array.Empty<Fact>();

        var hasOwner = scope?.HasOwnerFilter == true;
        var includeShared = scope?.IncludeShared ?? true;
        var parameters = new Dictionary<string, object?>
        {
            ["predicateKeys"] = canonicalPredicates.ToArray(),
            ["limit"] = limit,
            // Bound unconditionally: unlike the owner and priority parameters, a missing clock is
            // not a narrower query, it is a query that cannot run. Better to fail loudly here than
            // to have a caller discover it as a wrong answer.
            // Same "O" round-trip format as SearchByVectorAsOfAsync above; the two halves of one
            // recall must serialise their clocks identically or they filter on different instants.
            ["validAsOf"] = asOf.UtcDateTime.ToString("O"),
            ["systemAsOf"] = systemAsOf.UtcDateTime.ToString("O")
        };
        var priorityKeys = priorityPredicates?.Where(p => !string.IsNullOrEmpty(p)).ToArray() ?? [];
        if (priorityKeys.Length > 0) parameters["priorityKeys"] = priorityKeys;
        if (hasOwner) parameters["ownerId"] = scope!.OwnerId;

        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(
                TemporalQueries.SearchFactsByCanonicalPredicatesAsOf(
                    hasOwner, includeShared, priorityKeys.Length > 0),
                parameters).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            return (IReadOnlyList<Fact>)records
                .Select(record =>
                {
                    var node = record["f"].As<INode>();
                    return MapToFact(node, ReadEmbedding(node));
                })
                .ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the escalation ladder can possibly help this owner (2.13).
    /// </summary>
    /// <remarks>
    /// Returns <see langword="true"/> unless the option is on AND the owner provably holds no rows of
    /// this label. Defaulting to "escalate" is the safe direction: a probe that wrongly reported empty
    /// would skip a rescue that would have worked, and a silent recall loss costs far more than one
    /// avoided query.
    /// </remarks>
    private async Task<bool> ShouldClimbLadderAsync(
        MemoryScope? scope, bool includeShared, CancellationToken cancellationToken)
    {
        if (!_skipEscalationWhenOwnerHasNoRows || scope?.OwnerId is null) return true;

        var present = await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(
                OwnerRowExistence.Any("Fact", includeShared),
                new { ownerId = scope.OwnerId }).ConfigureAwait(false);
            return (await cursor.ToListAsync().ConfigureAwait(false)).Count > 0;
        }, cancellationToken).ConfigureAwait(false);

        if (!present)
        {
            _logger.LogDebug(
                "Owner {Owner} holds no Fact rows; skipping the escalation ladder (2.13).",
                scope.OwnerId);
        }

        return present;
    }
}
