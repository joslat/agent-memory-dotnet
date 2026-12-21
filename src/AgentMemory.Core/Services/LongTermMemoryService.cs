using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Exceptions;
using AgentMemory.Core.Memory;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;

namespace AgentMemory.Core.Services;

/// <summary>
/// Service for long-term (structured knowledge) memory operations.
/// </summary>
internal sealed partial class LongTermMemoryService : ILongTermMemoryService, IScoredLongTermSearch
{
    private const int FactDedupLockStripeCount = 256;
    private static readonly SemaphoreSlim[] FactDedupLockStripes =
        Enumerable.Range(0, FactDedupLockStripeCount).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private readonly IEntityRepository _entityRepo;
    private readonly IFactRepository _factRepo;
    private readonly IPreferenceRepository _prefRepo;
    private readonly IRelationshipRepository _relRepo;
    private readonly IEmbeddingOrchestrator _embeddingOrchestrator;
    private readonly LongTermMemoryOptions _options;
    private readonly ILogger<LongTermMemoryService> _logger;
    private readonly IMemoryIsolationPolicy _isolationPolicy;
    private readonly WorkingMemoryRebuilder _rebuilder;
    private readonly int? _sharedRecallBudget;

    /// <summary>
    /// Initializes a new instance of the <see cref="LongTermMemoryService"/> class.
    /// </summary>
    public LongTermMemoryService(
        IEntityRepository entityRepo,
        IFactRepository factRepo,
        IPreferenceRepository prefRepo,
        IRelationshipRepository relRepo,
        IEmbeddingOrchestrator embeddingOrchestrator,
        IOptions<LongTermMemoryOptions> options,
        ILogger<LongTermMemoryService> logger,
        IMemoryIsolationPolicy isolationPolicy,
        // 30.4. Optional, mirroring the assembler's nullable IGraphRagContextSource: a host that has
        // not registered the working-memory tier keeps the exact previous construction shape.
        IWorkingMemoryService? workingMemory = null,
        IOptions<MemoryOptions>? memoryOptions = null,
        ISharedCorpusProbe? sharedCorpus = null)
    {
        _sharedCorpus = sharedCorpus;
        ArgumentNullException.ThrowIfNull(entityRepo);
        ArgumentNullException.ThrowIfNull(factRepo);
        ArgumentNullException.ThrowIfNull(prefRepo);
        ArgumentNullException.ThrowIfNull(relRepo);
        ArgumentNullException.ThrowIfNull(embeddingOrchestrator);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(isolationPolicy);

        _entityRepo = entityRepo;
        _factRepo = factRepo;
        _prefRepo = prefRepo;
        _relRepo = relRepo;
        _embeddingOrchestrator = embeddingOrchestrator;
        _options = options.Value;
        _logger = logger;
        _isolationPolicy = isolationPolicy;
        _rebuilder = new WorkingMemoryRebuilder(
            workingMemory,
            memoryOptions?.Value.WorkingMemory ?? new WorkingMemoryOptions(),
            _logger);
        _sharedRecallBudget = memoryOptions?.Value.SharedRecallBudget;
    }

    private readonly ISharedCorpusProbe? _sharedCorpus;

    /// <summary>
    /// 36.3. Whether a recall under <paramref name="resolved"/> takes shared memory under its own budget
    /// (<see cref="MemoryOptions.SharedRecallBudget"/>): only an owner's read that includes shared rows. The
    /// assembler asks the same question to label what it recalled, so the two cannot disagree.
    /// </summary>
    internal static bool SplitsShared(int? sharedRecallBudget, MemoryScope? resolved) =>
        sharedRecallBudget is not null &&
        resolved is { HasOwnerFilter: true, IncludeShared: true } &&
        !SharedScopes.IsSharedOnly(resolved);

    /// <summary>
    /// 36.3. The scope the reads beside the vector search (predicate expansion, derived facts) use: the owner's own
    /// rows when shared memory has its own budget, so they cannot hand the shared corpus back the slots the budget
    /// took from it; otherwise the scope as it is.
    /// </summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(resolved))]
    private MemoryScope? OwnRowsWhenSplit(MemoryScope? resolved) =>
        SplitsShared(_sharedRecallBudget, resolved) ? resolved! with { IncludeShared = false } : resolved;

    /// <summary>
    /// 36.3. One vector search, run as two when shared memory has its own budget: the owner's own rows at
    /// <paramref name="limit"/>, the shared rows at the shared budget, own first. Otherwise the search as it
    /// always was. Every vector search in this service goes through here, live and point-in-time, so no path
    /// keeps the single budget by being missed.
    /// </summary>
    private async Task<IReadOnlyList<(T Item, double Score)>> SearchWithSharedBudgetAsync<T>(
        MemoryScope resolved,
        int limit,
        SharedKind kind,
        Func<MemoryScope, int, Task<IReadOnlyList<(T Item, double Score)>>> search)
    {
        if (!SplitsShared(_sharedRecallBudget, resolved))
            return await search(resolved, limit).ConfigureAwait(false);

        var ownTask = search(resolved with { IncludeShared = false }, limit);
        // 37.1b. A store without shared memory of this kind has nothing for the second search to find.
        var anyShared = _sharedCorpus is null || await HasSharedAsync(kind).ConfigureAwait(false);
        var sharedTask = anyShared && _sharedRecallBudget > 0
            ? search(SharedScopes.SharedOnly, _sharedRecallBudget.Value)
            : Task.FromResult<IReadOnlyList<(T Item, double Score)>>(Array.Empty<(T, double)>());
        await Task.WhenAll(ownTask, sharedTask).ConfigureAwait(false);
        var own = await ownTask.ConfigureAwait(false);
        var shared = await sharedTask.ConfigureAwait(false);
        if (shared.Count == 0) return own;
        var combined = new List<(T Item, double Score)>(own.Count + shared.Count);
        combined.AddRange(own);
        combined.AddRange(shared);
        return combined;
    }

    /// <summary>The probe's answer; when it cannot answer, the shared search runs, as it always did.</summary>
    private async ValueTask<bool> HasSharedAsync(SharedKind kind)
    {
        try
        {
            return await _sharedCorpus!.HasSharedAsync(kind, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not tell whether the store holds shared {Kind} memory; searching it.", kind);
            return true;
        }
    }

    /// <summary>
    /// Rebuilds the owner's working-memory block after a write that changed long-term memory.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Awaited inline, not fire-and-forget.</b> The contract the staleness canary tests is "after
    /// the write call returns, the block is current" — a fire-and-forget rebuild would trade that
    /// contract for a few milliseconds on a write that already cost about a second of extraction.
    /// </para>
    /// <para>
    /// <b>Never fails the write.</b> A rebuild is derived bookkeeping; a caller who successfully stored
    /// a fact must not see an exception because a projection of it could not be recompiled. On failure
    /// the stored block is CLEARED rather than left stale, because absence degrades to today's
    /// behaviour while staleness manufactures knowledge-update errors.
    /// </para>
    /// <para>
    /// <b>GUARD G3 lives at the other end</b> (<c>Neo4jWorkingMemoryService.ShouldSkip</c>): an
    /// ownerless write — which is what every TCK bridge write is — must not reach a MERGE on a null
    /// identity key.
    /// </para>
    /// </remarks>
    private Task RebuildWorkingMemoryAsync(string? ownerId, CancellationToken cancellationToken) =>
        _rebuilder.RebuildAsync(ownerId, "a long-term memory write", cancellationToken);

    /// <inheritdoc/>
    public Task<Entity?> RecordEntityFeedbackAsync(
        string entityId,
        bool positive,
        double? delta = null,
        AgentMemory.Abstractions.Options.MemoryScope? scope = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(entityId))
            throw new ArgumentException("Entity id must be provided.", nameof(entityId));

        var resolvedScope = Resolve(scope, nameof(RecordEntityFeedbackAsync));

        var magnitude = Math.Abs(delta ?? _options.FeedbackConfidenceDelta);
        var signed = positive ? magnitude : -magnitude;

        _logger.LogDebug(
            "Recording {Kind} feedback ({Delta}) for entity {EntityId}, owner={Owner}",
            positive ? "positive" : "negative", signed, entityId, resolvedScope.OwnerId);
        return _entityRepo.ApplyConfidenceDeltaAsync(entityId, signed, resolvedScope, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Entity> AddEntityAsync(
        Entity entity,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        entity = entity with { OwnerId = ResolveOwner(entity.OwnerId, nameof(AddEntityAsync)) };

        if (entity.Confidence < _options.MinConfidenceThreshold)
        {
            _logger.LogDebug(
                "Skipping entity '{Id}' — confidence {Confidence} below LongTerm.MinConfidenceThreshold {Threshold}; not persisted.",
                entity.EntityId, entity.Confidence, _options.MinConfidenceThreshold);
            return Task.FromResult(entity);
        }

        return AddThenRebuildAsync();

        async Task<Entity> AddThenRebuildAsync()
        {
            var saved = await EnsureEmbeddingThenUpsertAsync(
                entity,
                shouldEmbed: _options.GenerateEntityEmbeddings && entity.Embedding is null,
                embed: cancellationToken =>
                {
                    var text = string.IsNullOrEmpty(entity.Description) ? entity.Name : $"{entity.Name}: {entity.Description}";
                    _logger.LogDebug("Generating embedding for entity {EntityId}", entity.EntityId);
                    return _embeddingOrchestrator.EmbedTextAsync(text, cancellationToken);
                },
                withEmbedding: (e, emb) => e with { Embedding = emb },
                upsert: _entityRepo.UpsertAsync,
                cancellationToken).ConfigureAwait(false);

            // 30.4b, last of the family. The block carries a top-entities section
            // (WorkingMemoryQueries.SelectTopEntities), so adding an entity can change it -- yet this
            // was the one write on this service that did not rebuild, while its fact, preference,
            // supersede, invalidate, delete and merge siblings all do.
            //
            // The window is small but real: entities are ordered by access_count DESC, so a brand-new
            // entity usually sorts last and falls outside the cap. "Usually" stops being true for an
            // owner with fewer entities than MaxTopEntities, where the new one genuinely belongs in the
            // block and would not appear until some unrelated write happened to trigger a rebuild.
            await RebuildWorkingMemoryAsync(saved.OwnerId, cancellationToken).ConfigureAwait(false);
            return saved;
        }
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<Entity>> GetEntitiesByNameAsync(
        string name,
        bool includeAliases = true,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default)
    {
        return _entityRepo.GetByNameAsync(name, includeAliases, Resolve(scope, nameof(GetEntitiesByNameAsync)), cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<Entity>> SearchEntitiesAsync(
        float[] queryEmbedding,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default)
    {
        var scored = await SearchEntitiesWithScoresAsync(queryEmbedding, limit, minScore, scope, cancellationToken).ConfigureAwait(false);
        return scored.Select(r => r.Entity).ToList();
    }

    /// <summary>
    /// Returns the repository's already-ranked entity results without a second query — see
    /// <see cref="IScoredLongTermSearch"/> for why this is a separate internal contract.
    /// </summary>
    /// <remarks>
    /// The isolation-policy operation name stays <c>SearchEntitiesAsync</c>: the policy logs and (in
    /// StrictMultiTenant) throws with that name, and asking for scores must not change what an operator
    /// sees in the audit trail.
    /// </remarks>
    public Task<IReadOnlyList<(Entity Entity, double Score)>> SearchEntitiesWithScoresAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        CancellationToken cancellationToken) =>
        SearchWithSharedBudgetAsync(Resolve(scope, nameof(SearchEntitiesAsync)), limit, SharedKind.Entity,
            (s, l) => _entityRepo.SearchByVectorAsync(queryEmbedding, l, minScore, s, cancellationToken));

    /// <inheritdoc/>
    public async Task<Preference> AddPreferenceAsync(
        Preference preference,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preference);
        preference = preference with { OwnerId = ResolveOwner(preference.OwnerId, nameof(AddPreferenceAsync)) };

        if (preference.Confidence < _options.MinConfidenceThreshold)
        {
            _logger.LogDebug(
                "Skipping preference '{Id}' — confidence {Confidence} below LongTerm.MinConfidenceThreshold {Threshold}; not persisted.",
                preference.PreferenceId, preference.Confidence, _options.MinConfidenceThreshold);
            return preference;
        }

        var embedding = preference.Embedding;
        if (_options.GeneratePreferenceEmbeddings && embedding is null)
        {
            _logger.LogDebug("Generating embedding for preference {PreferenceId}", preference.PreferenceId);
            embedding = await _embeddingOrchestrator.EmbedPreferenceAsync(preference.PreferenceText, cancellationToken).ConfigureAwait(false);
        }

        // Dedup-on-create: reinforce an existing same-category, same-owner near-duplicate instead of
        // creating a new node (preferences MERGE on id, so every add would otherwise be a fresh node).
        // Length-check (not just non-null): EmbeddingOrchestrator degrades a generation failure to an EMPTY
        // (zero-dimension) vector, which would otherwise be handed to db.index.vector.queryNodes and throw a
        // dimension mismatch — aborting the whole add. An empty embedding has no semantic signal, so skip
        // dedup and fall through to a plain create (the node persists with a NULL, re-queueable embedding).
        if (_options.DeduplicateOnCreate && embedding is { Length: > 0 })
        {
            var dup = await _prefRepo.FindDuplicateAsync(
                preference.Category, embedding, preference.OwnerId,
                _options.DeduplicationSimilarityThreshold, cancellationToken).ConfigureAwait(false);
            if (dup is not null)
            {
                var reinforced = BumpConfidence(dup.Confidence, preference.Confidence);
                var marked = await _prefRepo.MarkDeduplicatedAsync(dup.PreferenceId, reinforced, cancellationToken).ConfigureAwait(false);
                if (marked is not null)
                {
                    _logger.LogDebug("Deduplicated preference in '{Category}' onto {Id} (confidence→{C}).",
                        preference.Category, dup.PreferenceId, reinforced);
                    return marked;
                }
                // The duplicate was concurrently hard-deleted between find and reinforce — fall through and
                // create the new node instead of failing the add.
                _logger.LogDebug("Dedup target preference {Id} vanished before reinforce; creating new node.", dup.PreferenceId);
            }
        }

        var toSave = embedding is null ? preference : preference with { Embedding = embedding };
        var saved = await _prefRepo.UpsertAsync(toSave, cancellationToken).ConfigureAwait(false);
        await RebuildWorkingMemoryAsync(saved.OwnerId, cancellationToken).ConfigureAwait(false);
        return saved;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<Preference>> GetPreferencesByCategoryAsync(
        string category,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default)
    {
        return _prefRepo.GetByCategoryAsync(category, Resolve(scope, nameof(GetPreferencesByCategoryAsync)), cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<Preference>> SearchPreferencesAsync(
        float[] queryEmbedding,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default)
    {
        var scored = await SearchPreferencesWithScoresAsync(queryEmbedding, limit, minScore, scope, cancellationToken).ConfigureAwait(false);
        return scored.Select(r => r.Preference).ToList();
    }

    /// <summary>
    /// Returns the repository's already-ranked preference results without a second query. Operation name
    /// pinned to <c>SearchPreferencesAsync</c> for the same reason as
    /// <see cref="SearchEntitiesWithScoresAsync"/>.
    /// </summary>
    public Task<IReadOnlyList<(Preference Preference, double Score)>> SearchPreferencesWithScoresAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        CancellationToken cancellationToken) =>
        SearchWithSharedBudgetAsync(Resolve(scope, nameof(SearchPreferencesAsync)), limit, SharedKind.Preference,
            (s, l) => _prefRepo.SearchByVectorAsync(queryEmbedding, l, minScore, s, cancellationToken));

    /// <inheritdoc/>
    /// <remarks>
    /// A thin epilogue wrapper. The core below has three separate return branches (below-threshold,
    /// plain upsert, dedup-reinforce), and hanging the working-memory rebuild off each of them is how
    /// one branch quietly stops rebuilding — the design's own instruction was to route them all
    /// through a single epilogue.
    /// </remarks>
    public async Task<Fact> AddFactAsync(
        Fact fact,
        CancellationToken cancellationToken = default)
    {
        var saved = await AddFactCoreAsync(fact, cancellationToken).ConfigureAwait(false);
        await RebuildWorkingMemoryAsync(saved.OwnerId, cancellationToken).ConfigureAwait(false);
        return saved;
    }

    private async Task<Fact> AddFactCoreAsync(
        Fact fact,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fact);
        fact = fact with { OwnerId = ResolveOwner(fact.OwnerId, nameof(AddFactAsync)) };

        if (fact.Confidence < _options.MinConfidenceThreshold)
        {
            _logger.LogDebug(
                "Skipping fact '{Id}' ({S} {P} {O}) — confidence {Confidence} below LongTerm.MinConfidenceThreshold {Threshold}; not persisted.",
                fact.FactId, fact.Subject, fact.Predicate, fact.Object, fact.Confidence, _options.MinConfidenceThreshold);
            return fact;
        }

        var embedding = fact.Embedding;
        if (_options.GenerateFactEmbeddings && embedding is null)
        {
            _logger.LogDebug("Generating embedding for fact {FactId}", fact.FactId);
            embedding = await _embeddingOrchestrator.EmbedFactAsync(fact.Subject, fact.Predicate, fact.Object, cancellationToken).ConfigureAwait(false);
        }

        // Dedup-on-create: reinforce an existing same-subject+predicate, same-owner near-duplicate
        // (e.g. the same fact phrased differently across sessions) instead of creating a new node.
        // Exact triples already collapse via the owner_key MERGE; this catches the near-duplicate case.
        // Length-check (not just non-null): EmbeddingOrchestrator degrades a generation failure to an EMPTY
        // (zero-dimension) vector, which would otherwise be handed to db.index.vector.queryNodes and throw a
        // dimension mismatch — aborting the whole add. An empty embedding has no semantic signal, so skip
        // dedup and fall through to a plain create (the node persists with a NULL, re-queueable embedding).
        var toSave = embedding is null ? fact : fact with { Embedding = embedding };
        if (!_options.DeduplicateOnCreate || embedding is not { Length: > 0 })
            return await _factRepo.UpsertAsync(toSave, cancellationToken).ConfigureAwait(false);

        // Find + reinforce/create is otherwise a TOCTOU race across concurrent request scopes. A bounded
        // process-wide stripe set serializes the same owner + case-insensitive subject/predicate key without
        // retaining one lock per memory forever. This deliberately provides in-process session correctness;
        // it does not claim distributed coordination between separate application instances.
        var dedupLock = FactDedupLock(toSave);
        await dedupLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var dup = await _factRepo.FindDuplicateAsync(
                fact.Subject, fact.Predicate, embedding, fact.OwnerId,
                _options.DeduplicationSimilarityThreshold, cancellationToken).ConfigureAwait(false);
            if (dup is not null)
            {
                var reinforced = BumpConfidence(dup.Confidence, fact.Confidence);
                var marked = await _factRepo.MarkDeduplicatedAsync(dup.FactId, reinforced, cancellationToken).ConfigureAwait(false);
                if (marked is not null)
                {
                    _logger.LogDebug("Deduplicated fact '{S} {P}' onto {Id} (confidence→{C}).",
                        fact.Subject, fact.Predicate, dup.FactId, reinforced);
                    return marked;
                }
                // The duplicate was concurrently hard-deleted between find and reinforce — fall through and
                // create the new node instead of failing the add.
                _logger.LogDebug("Dedup target fact {Id} vanished before reinforce; creating new node.", dup.FactId);
            }

            return await _factRepo.UpsertAsync(toSave, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            dedupLock.Release();
        }
    }

    private static SemaphoreSlim FactDedupLock(Fact fact)
    {
        var hash = new HashCode();
        hash.Add(fact.OwnerId, StringComparer.Ordinal);
        hash.Add(fact.Subject, StringComparer.OrdinalIgnoreCase);
        hash.Add(fact.Predicate, StringComparer.OrdinalIgnoreCase);
        return FactDedupLockStripes[(uint)hash.ToHashCode() % FactDedupLockStripeCount];
    }

    /// <summary>Reinforced confidence on a dedup hit: max(existing, incoming) + configured bump, capped at 1.0.</summary>
    private double BumpConfidence(double existing, double incoming) =>
        Math.Min(1.0, Math.Max(existing, incoming) + _options.DeduplicationConfidenceBump);

    /// <summary>
    /// Shared helper implementing the "generate an embedding when missing, then upsert" pattern
    /// used by <see cref="AddEntityAsync"/>, <see cref="AddPreferenceAsync"/> and <see cref="AddFactAsync"/>.
    /// </summary>
    private static async Task<T> EnsureEmbeddingThenUpsertAsync<T>(
        T item,
        bool shouldEmbed,
        Func<CancellationToken, Task<float[]>> embed,
        Func<T, float[], T> withEmbedding,
        Func<T, CancellationToken, Task<T>> upsert,
        CancellationToken cancellationToken)
    {
        var final = item;
        if (shouldEmbed)
        {
            var embedding = await embed(cancellationToken).ConfigureAwait(false);
            final = withEmbedding(item, embedding);
        }
        return await upsert(final, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<Fact>> GetFactsBySubjectAsync(
        string subject,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default)
    {
        return _factRepo.GetBySubjectAsync(subject, Resolve(scope, nameof(GetFactsBySubjectAsync)), cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<Fact>> SearchFactsAsync(
        float[] queryEmbedding,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default) =>
        SearchFactsAsync(
            queryEmbedding, limit, minScore, scope, false, 0, cancellationToken);

    /// <summary>
    /// Fact recall with optional canonical-predicate expansion (G5 "hard" tier).
    /// </summary>
    /// <remarks>
    /// A separate overload rather than optional parameters on the interface method: adding optional
    /// parameters to a published interface breaks every implementor, and the interface is locked
    /// under SemVer.
    /// </remarks>
    public Task<IReadOnlyList<Fact>> SearchFactsAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        bool expandByPredicate,
        int expansionLimit,
        CancellationToken cancellationToken) =>
        SearchFactsAsync(
            queryEmbedding, limit, minScore, scope, expandByPredicate, expansionLimit,
            Array.Empty<string>(), cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<Fact>> SearchFactsAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        bool expandByPredicate,
        int expansionLimit,
        IReadOnlyList<string> questionRelations,
        CancellationToken cancellationToken) =>
        SearchFactsCoreAsync(
            queryEmbedding, limit, minScore, scope, expandByPredicate, expansionLimit,
            questionRelations, scoreSink: null, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<Fact>> SearchFactsAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        bool expandByPredicate,
        int expansionLimit,
        IReadOnlyList<string> questionRelations,
        int? maxDerivedFacts,
        CancellationToken cancellationToken) =>
        SearchFactsCoreAsync(
            queryEmbedding, limit, minScore, scope, expandByPredicate, expansionLimit,
            questionRelations, scoreSink: null, cancellationToken,
            maxDerivedFacts: maxDerivedFacts);

    /// <inheritdoc/>
    /// <remarks>
    /// E-1. A straight forward to the repository with the owner scope resolved as every other read
    /// here is. Relaxing the scope would be the one thing this must never do: an alias is a join, and
    /// a join that crosses the owner boundary makes one tenant's facts answer another's question.
    /// </remarks>
    public Task<IReadOnlyList<Fact>> GetFactsSharingAliasedEntitiesAsync(
        IReadOnlyList<string> seedFactIds,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        var resolved = _isolationPolicy.ResolveReadScope(
            scope, ownerId: null, nameof(GetFactsSharingAliasedEntitiesAsync), MemoryOperationAccess.Tenant);
        return _factRepo.GetFactsSharingAliasedEntitiesAsync(seedFactIds, limit, resolved, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>E-1's point-in-time twin. Same isolation resolution, both clocks forwarded unchanged.</remarks>
    public Task<IReadOnlyList<Fact>> GetFactsSharingAliasedEntitiesAsOfAsync(
        IReadOnlyList<string> seedFactIds,
        DateTimeOffset validAsOf,
        DateTimeOffset systemAsOf,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        var resolved = _isolationPolicy.ResolveReadScope(
            scope, ownerId: null, nameof(GetFactsSharingAliasedEntitiesAsOfAsync),
            MemoryOperationAccess.Tenant);
        return _factRepo.GetFactsSharingAliasedEntitiesAsOfAsync(
            seedFactIds, validAsOf, systemAsOf, limit, resolved, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// D2. The point-in-time twin, with the owner scope resolved through the same isolation policy.
    /// Both clocks are forwarded unchanged: narrowing one here would make the repository's contract
    /// untrue at the only layer that could still tell.
    /// </remarks>
    public Task<ProspectiveDueResult> GetDueFactsAsOfAsync(
        DateTimeOffset since,
        DateTimeOffset validAsOf,
        DateTimeOffset systemAsOf,
        TimeSpan expiringWindow,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        var resolved = _isolationPolicy.ResolveReadScope(
            scope, ownerId: null, nameof(GetDueFactsAsOfAsync), MemoryOperationAccess.Tenant);
        return _factRepo.GetDueFactsAsOfAsync(
            since, validAsOf, systemAsOf, expiringWindow, limit, resolved, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A straight forward to the repository, with the owner scope resolved through the isolation policy
    /// exactly as every other read here is. Note what this method does <b>not</b> do: it takes no query
    /// embedding and applies no score floor, because firing selects by time. A reminder is off-topic by
    /// definition, and a similarity-scoped version could never surface the ones that matter most.
    /// </remarks>
    public Task<ProspectiveDueResult> GetDueFactsAsync(
        DateTimeOffset since,
        DateTimeOffset now,
        TimeSpan expiringWindow,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        var resolved = _isolationPolicy.ResolveReadScope(
            scope, ownerId: null, nameof(GetDueFactsAsync), MemoryOperationAccess.Tenant);
        return _factRepo.GetDueFactsAsync(
            since, now, expiringWindow, limit, resolved, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<Fact>> GetUpcomingFactsAsync(
        DateTimeOffset now, DateTimeOffset until, int limit, MemoryScope? scope, CancellationToken cancellationToken = default)
    {
        var resolved = _isolationPolicy.ResolveReadScope(
            scope, ownerId: null, nameof(GetUpcomingFactsAsync), MemoryOperationAccess.Tenant);
        return _factRepo.GetUpcomingFactsAsync(now, until, limit, resolved, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<Fact>> GetFactsInWindowAsync(
        DateTimeOffset start, DateTimeOffset end, int limit, MemoryScope? scope, CancellationToken cancellationToken = default)
    {
        var resolved = _isolationPolicy.ResolveReadScope(
            scope, ownerId: null, nameof(GetFactsInWindowAsync), MemoryOperationAccess.Tenant);
        return _factRepo.GetFactsInWindowAsync(start, end, limit, resolved, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Fact?> FindAnchorFactAsync(
        string anchor, DateTimeOffset now, MemoryScope? scope, CancellationToken cancellationToken = default)
    {
        var resolved = _isolationPolicy.ResolveReadScope(
            scope, ownerId: null, nameof(FindAnchorFactAsync), MemoryOperationAccess.Tenant);
        return _factRepo.FindAnchorFactAsync(anchor, now, resolved, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<Fact>> GetOverlappingFactsAsync(
        IReadOnlyList<TimeWindow> windows, IReadOnlyCollection<string> excludeFactIds, int limit, MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        var resolved = _isolationPolicy.ResolveReadScope(
            scope, ownerId: null, nameof(GetOverlappingFactsAsync), MemoryOperationAccess.Tenant);
        return _factRepo.GetOverlappingFactsAsync(windows, excludeFactIds, limit, resolved, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Scope resolved through the isolation policy like every other read. The <paramref name="minScore"/>
    /// arrives from the caller unchanged and deliberately: a tombstone must clear the same similarity
    /// bar a live fact would have, or it is a confident claim about having forgotten something on an
    /// unrelated topic.
    /// </remarks>
    public Task<IReadOnlyList<Fact>> SearchDecayedFactsAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        var resolved = _isolationPolicy.ResolveReadScope(
            scope, ownerId: null, nameof(SearchDecayedFactsAsync), MemoryOperationAccess.Tenant);
        return _factRepo.SearchDecayedFactsAsync(
            queryEmbedding, limit, minScore, resolved, cancellationToken);
    }

    /// <summary>
    /// Fact recall that also hands back the similarity scores the vector index already produced — see
    /// <see cref="IScoredLongTermSearch"/>. Operation name pinned to <c>SearchFactsAsync</c> for the same
    /// reason as <see cref="SearchEntitiesWithScoresAsync"/>.
    /// </summary>
    public async Task<ScoredFactSearchResult> SearchFactsWithScoresAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        bool expandByPredicate,
        int expansionLimit,
        IReadOnlyList<string> questionRelations,
        CancellationToken cancellationToken)
    {
        var scoreSink = new List<(Fact Fact, double Score)>();
        var facts = await SearchFactsCoreAsync(
            queryEmbedding, limit, minScore, scope, expandByPredicate, expansionLimit,
            questionRelations, scoreSink, cancellationToken).ConfigureAwait(false);
        return new ScoredFactSearchResult(facts, scoreSink);
    }

    public async Task<ScoredFactSearchResult> SearchCurrentFactsWithScoresAsync(
        float[] queryEmbedding, int limit, double minScore, MemoryScope? scope,
        RecallOptions options, IReadOnlyList<string> questionRelations, CancellationToken cancellationToken)
    {
        var scores = new List<(Fact Fact, double Score)>();
        var derivedBudget = options.ExpandFactsByPredicate ? options.MaxDerivedFacts : null;
        // A separate derived budget needs the derived-mode repository overload. The assembler
        // checks its results alongside predicate expansion before anything can consume them.
        var facts = await SearchFactsCoreAsync(
            queryEmbedding, limit, minScore, scope, options.ExpandFactsByPredicate, options.MaxExpandedFacts,
            questionRelations, scores, cancellationToken,
            derivedBudget is null ? ValidTimeMode.Current : ValidTimeMode.Ignore, derivedBudget).ConfigureAwait(false);
        return new ScoredFactSearchResult(facts, scores);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<Fact>> SearchFactsAsync(
        float[] queryEmbedding,
        ValidTimeMode validTime,
        int limit,
        double minScore,
        MemoryScope? scope,
        CancellationToken cancellationToken) =>
        SearchFactsCoreAsync(
            queryEmbedding, limit, minScore, scope, expandByPredicate: false, expansionLimit: 0,
            questionRelations: Array.Empty<string>(), scoreSink: null, cancellationToken, validTime);

    /// <summary>
    /// The single fact-recall implementation. <paramref name="scoreSink"/> is a sink rather than a second
    /// return value so the ordinary (diagnostics-off) call keeps exactly its previous allocations: null
    /// sink ⇒ one null check and nothing else.
    /// </summary>
    private async Task<IReadOnlyList<Fact>> SearchFactsCoreAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        bool expandByPredicate,
        int expansionLimit,
        IReadOnlyList<string> questionRelations,
        List<(Fact Fact, double Score)>? scoreSink,
        CancellationToken cancellationToken,
        ValidTimeMode validTime = ValidTimeMode.Ignore,
        int? maxDerivedFacts = null)
    {
        ArgumentNullException.ThrowIfNull(questionRelations);
        var resolved = Resolve(scope, nameof(SearchFactsAsync));
        // Take the pre-existing overload unless the gate is actually on, so an ungated recall emits the
        // exact repository call it always did -- byte-identical rather than merely equivalent. It also
        // means a third-party IFactRepository that never implements the valid-time overload is only
        // reached through it when a caller explicitly asked for gating.
        // Null leaves the call byte-identical: derived facts compete in the ordinary pool exactly as
        // they always have. Any value segregates them, so the accountant's output stops consuming the
        // budget belonging to the source facts it was computed FROM -- the displacement measured at
        // 16 points on the arithmetic vertical.
        var derivedMode = maxDerivedFacts is null ? DerivedFactMode.Include : DerivedFactMode.Exclude;
        IReadOnlyList<(Fact Fact, double Score)> scored = await SearchWithSharedBudgetAsync(resolved, limit, SharedKind.Fact, (s, l) =>
                validTime == ValidTimeMode.Ignore
                    ? (derivedMode == DerivedFactMode.Include
                        ? _factRepo.SearchByVectorAsync(queryEmbedding, l, minScore, s, cancellationToken)
                        : _factRepo.SearchByVectorAsync(queryEmbedding, l, minScore, s, derivedMode, cancellationToken))
                    : _factRepo.SearchByVectorAsync(queryEmbedding, validTime, l, minScore, s, cancellationToken))
            .ConfigureAwait(false);
        // Only the similarity search scores anything. Expansion below appends facts fetched by predicate,
        // which carry no comparable score and are deliberately left out of the sink rather than given a
        // stand-in one.
        scoreSink?.AddRange(scored);
        var top = scored.Select(r => r.Fact).ToList();
        // A question that names its relations outright does not need the top-K to nominate them, so an
        // empty top-K is only a dead end when there is nothing else to expand on.
        //
        // Routed through the derived budget rather than returning directly: the two features are
        // independent, and returning here skipped it entirely whenever expansion was off — so the
        // derived budget would have done nothing on every non-expansion recall, silently. Caught by
        // APositiveBudgetFetchesDerivedFactsSeparatelyAndAppendsThem, which is exactly the shape of
        // reachable-but-not-fed this codebase keeps finding.
        if (!expandByPredicate || (top.Count == 0 && questionRelations.Count == 0))
            return await AppendDerivedAsync(
                top, queryEmbedding, minScore, resolved, maxDerivedFacts, cancellationToken)
                .ConfigureAwait(false);

        // G5 "hard" tier. Similarity decides *which* relation matters; this returns that relation
        // whole. Top-K is a relevance cutoff and carries no completeness guarantee, so a question
        // like "how many babies were born" is unanswerable from it - miss one of five and the count
        // is four. Expansion is additive: the similarity-ranked facts stay, in order, at the front.
        var predicates = ExpansionPredicates(top, questionRelations);
        // J3.1. The predicate set above deliberately mixes two very different things: relations the
        // QUESTION named, and predicates BORROWED from whatever top-K happened to return. They share
        // one budget ordered by confidence, so a borrowed predicate with high-confidence facts can
        // exhaust it before the named relation is complete - which defeats the completeness guarantee
        // this method exists to provide. Measured before fixing: a question holding 49 facts under
        // planned/plans, with a 60-row budget, received 22.
        //
        // Passing the named relations as priority makes them a tiebreak ahead of the borrowed ones.
        // Empty when the question named nothing, so the ordering is unchanged for every other path.
        var priorityPredicates = PriorityPredicates(questionRelations);
        // The derived budget covers BOTH retrieval paths or neither. Filtering only the vector
        // search left expansion free to fill its 60 slots with the accountant's own output --
        // measured as the read side under-delivering by 8 facts/question, and as the accountant
        // still costing 10 points against not using it at all.
        var expanded = await _factRepo.SearchByCanonicalPredicatesAsync(
            predicates, expansionLimit, OwnRowsWhenSplit(resolved), cancellationToken, priorityPredicates,
            excludeDerived: maxDerivedFacts is not null)
            .ConfigureAwait(false);

        var seen = top.Select(fact => fact.FactId).ToHashSet(StringComparer.Ordinal);
        foreach (var fact in expanded)
        {
            if (!seen.Add(fact.FactId))
                continue;

            // Marked because expansion returns a relation across the whole owner, so a fact may
            // legitimately carry provenance outside the current query's window. A consumer
            // resolving provenance must be able to tell that apart from a source that genuinely
            // cannot be resolved, which is corruption — marking the former keeps the latter
            // detectable rather than silencing both.
            var metadata = new Dictionary<string, object>(fact.Metadata, StringComparer.Ordinal)
            {
                [Fact.RetrievalSourceMetadataKey] = Fact.RetrievalSourcePredicateExpansion
            };
            top.Add(fact with { Metadata = metadata });
        }

        return await AppendDerivedAsync(
            top, queryEmbedding, minScore, resolved, maxDerivedFacts, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Gives derived facts their OWN budget, appended after the source facts rather than competing
    /// with them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The accountant writes counts and sums and marks them with <c>derivation_key</c>; until now
    /// <b>nothing at recall read that mark</b>, so its output entered the same similarity pool as
    /// everything else. Measured on the arithmetic vertical: <b>30% to 14%</b>, because ~2,560
    /// derived facts displaced the source values they were computed FROM, and facts-per-question
    /// fell 35.4 to 27.6. A feature that writes answers into memory made the inputs harder to find.
    /// </para>
    /// <para>
    /// A separate budget is what lets a count reach the prompt <i>without</i> costing a source fact
    /// its slot -- and it is the state in which the accountant can finally be shown to help or not,
    /// which today's evidence does NOT establish either way.
    /// </para>
    /// <para>
    /// Null and zero both skip the second search: null because that is the pre-existing path, zero
    /// because excluding derived facts is already done by the main query's filter and a round trip
    /// returning nothing is pure cost.
    /// </para>
    /// </remarks>
    private async Task<List<Fact>> AppendDerivedAsync(
        List<Fact> facts,
        float[] queryEmbedding,
        double minScore,
        MemoryScope? resolved,
        int? maxDerivedFacts,
        CancellationToken cancellationToken)
    {
        if (maxDerivedFacts is not > 0) return facts;

        var derived = await _factRepo.SearchByVectorAsync(
                queryEmbedding, maxDerivedFacts.Value, minScore, OwnRowsWhenSplit(resolved),
                DerivedFactMode.Only, cancellationToken)
            .ConfigureAwait(false);

        var seen = facts.Select(fact => fact.FactId).ToHashSet(StringComparer.Ordinal);
        foreach (var (fact, _) in derived)
            if (seen.Add(fact.FactId))
                facts.Add(fact);

        return facts;
    }

    /// <inheritdoc/>
    public Task<Relationship> AddRelationshipAsync(
        Relationship relationship,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(relationship);
        relationship = relationship with { OwnerId = ResolveOwner(relationship.OwnerId, nameof(AddRelationshipAsync)) };
        return _relRepo.UpsertAsync(relationship, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<Relationship>> GetEntityRelationshipsAsync(
        string entityId,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default)
    {
        return _relRepo.GetByEntityAsync(entityId, Resolve(scope, nameof(GetEntityRelationshipsAsync)), cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<RecalledRelationship>> GetRelationshipsAmongAsync(
        IReadOnlyList<string> entityIds,
        int limit,
        DateTimeOffset now,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default) =>
        _relRepo.GetLiveAmongAsync(entityIds, limit, now, Resolve(scope, nameof(GetRelationshipsAmongAsync)), cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<RecalledRelationship>> GetRelationshipsAroundAsync(
        IReadOnlyList<string> entityIds,
        IReadOnlyList<string> names,
        int limit,
        DateTimeOffset now,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default) =>
        _relRepo.GetLiveAroundAsync(entityIds, names, limit, now, Resolve(scope, nameof(GetRelationshipsAroundAsync)), cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<RecalledRelationship>> GetOwnerRelationshipsAsync(
        int limit,
        DateTimeOffset now,
        MemoryScope scope,
        CancellationToken cancellationToken = default) =>
        _relRepo.GetLiveOfOwnerAsync(limit, now, Resolve(scope, nameof(GetOwnerRelationshipsAsync)), cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<Fact>> FindOwnerFactsMentioningAsync(
        IReadOnlyCollection<string> names,
        float[]? queryEmbedding,
        IReadOnlyCollection<string> excludeFactIds,
        int limit,
        DateTimeOffset now,
        MemoryScope scope,
        CancellationToken cancellationToken = default) =>
        _factRepo.FindOwnerMentioningAsync(names, queryEmbedding, excludeFactIds, limit, now,
            Resolve(scope, nameof(FindOwnerFactsMentioningAsync)), cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<Fact>> FindOwnerFactsClosestAsync(
        float[]? queryEmbedding,
        IReadOnlyCollection<string> excludeFactIds,
        int limit,
        DateTimeOffset now,
        MemoryScope scope,
        CancellationToken cancellationToken = default) =>
        _factRepo.FindOwnerClosestAsync(queryEmbedding, excludeFactIds, limit, now,
            Resolve(scope, nameof(FindOwnerFactsClosestAsync)), cancellationToken);

    /// <inheritdoc/>
    public Task DeletePreferenceAsync(
        string preferenceId,
        AgentMemory.Abstractions.Options.MemoryScope? scope = null,
        CancellationToken cancellationToken = default)
    {
        var resolvedScope = Resolve(scope, nameof(DeletePreferenceAsync));
        _logger.LogDebug("Deleting preference {PreferenceId}, owner={Owner}", preferenceId, resolvedScope.OwnerId);

        // 30.4b: same staleness shape as invalidation — a deleted preference must leave the block.
        //
        // Rebuilt UNCONDITIONALLY, unlike the invalidate family, and the asymmetry is forced rather
        // than chosen: IPreferenceRepository.DeleteAsync returns Task, not Task<bool>, so there is no
        // way to learn whether the delete matched anything. The invalidate paths skip the rebuild on a
        // no-op precisely because they CAN tell. Here the choice is between a wasted rebuild on a
        // no-op delete and a stale block on a real one, and staleness is the failure this design
        // exists to prevent. Widening the repository signature would be the real fix; it is a public
        // interface locked under SemVer since 1.0, so it is not worth a break for a bookkeeping win.
        return DeleteThenRebuildAsync();

        async Task DeleteThenRebuildAsync()
        {
            await _prefRepo.DeleteAsync(preferenceId, resolvedScope, cancellationToken)
                .ConfigureAwait(false);
            await _rebuilder
                .RebuildAsync(resolvedScope.OwnerId, "a preference delete", cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<Entity>> SearchEntitiesAsOfAsync(
        float[] queryEmbedding,
        DateTimeOffset asOf,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default)
    {
        var scored = await SearchEntitiesAsOfWithScoresAsync(queryEmbedding, asOf, limit, minScore, scope, cancellationToken).ConfigureAwait(false);
        return scored.Select(r => r.Entity).ToList();
    }

    /// <summary>
    /// Point-in-time entity search that keeps its scores. Operation name pinned to
    /// <c>SearchEntitiesAsOfAsync</c> for the same reason as <see cref="SearchEntitiesWithScoresAsync"/>.
    /// </summary>
    public Task<IReadOnlyList<(Entity Entity, double Score)>> SearchEntitiesAsOfWithScoresAsync(
        float[] queryEmbedding,
        DateTimeOffset asOf,
        int limit,
        double minScore,
        MemoryScope? scope,
        CancellationToken cancellationToken) =>
        SearchWithSharedBudgetAsync(Resolve(scope, nameof(SearchEntitiesAsOfAsync)), limit, SharedKind.Entity,
            (s, l) => _entityRepo.SearchByVectorAsOfAsync(queryEmbedding, asOf, l, minScore, s, cancellationToken));

    /// <summary>
    /// Which predicates expansion should return whole: those the top-K nominated, plus every stored
    /// form of the relations the question named.
    /// </summary>
    /// <remarks>
    /// Shared by the live and point-in-time paths so the two cannot drift. They have already
    /// diverged once on a single option, and a difference in WHICH relations get expanded would be
    /// invisible in both outputs while changing what each can answer.
    /// </remarks>
    private static string[] ExpansionPredicates(
        IReadOnlyList<Fact> top, IReadOnlyList<string> questionRelations) =>
        top
            .Select(fact => MemoryTripleCanonicalizer.Canonical(fact.Predicate))
            // J2.2. Relations the question named, each widened to every form it could be stored under:
            // the write-side canonicalizer never folds morphology, so one relation lives under several
            // keys and expanding only the canonical name would miss the smaller buckets.
            .Concat(questionRelations.SelectMany(
                relation => MemoryRelationLexicon.Default.StoredFormsOf(relation)))
            .Where(predicate => predicate.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    /// <summary>Relations the question named, as a tiebreak ahead of predicates borrowed from top-K.</summary>
    private static string[] PriorityPredicates(IReadOnlyList<string> questionRelations) =>
        questionRelations
            .SelectMany(MemoryRelationLexicon.Default.StoredFormsOf)
            .Where(predicate => predicate.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// W1c. Point-in-time fact search WITH predicate expansion, both clocks carried into the
    /// expanded lookup.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The similarity search and the expansion are bounded by the same two instants. Expansion adds
    /// facts that similarity never nominated, so it is the half where a dropped clock would not show
    /// up as a missing result but as an EXTRA one — a present-day fact inside an answer about March.
    /// </para>
    /// <para>
    /// Expanded facts are marked with the same retrieval-source metadata as the live path: expansion
    /// returns a relation across the whole owner, so a consumer resolving provenance must be able to
    /// tell "legitimately outside this query's window" from "unresolvable", which is corruption.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<Fact>> SearchFactsAsOfAsync(
        float[] queryEmbedding,
        DateTimeOffset asOf,
        int limit,
        double minScore,
        MemoryScope? scope,
        DateTimeOffset? systemAsOf,
        bool expandByPredicate,
        int expansionLimit,
        IReadOnlyList<string> questionRelations,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(questionRelations);

        var resolved = Resolve(scope, nameof(SearchFactsAsOfAsync));
        var systemClock = systemAsOf ?? asOf;
        IReadOnlyList<(Fact Fact, double Score)> scored = await SearchWithSharedBudgetAsync(resolved, limit, SharedKind.Fact,
                (s, l) => _factRepo.SearchByVectorAsOfAsync(queryEmbedding, asOf, l, minScore, s, systemClock, cancellationToken))
            .ConfigureAwait(false);
        var top = scored.Select(r => r.Fact).ToList();

        // A question naming its relations outright does not need top-K to nominate them, so an empty
        // top-K is only a dead end when there is nothing else to expand on.
        if (!expandByPredicate || (top.Count == 0 && questionRelations.Count == 0))
            return top;

        var expanded = await _factRepo.SearchByCanonicalPredicatesAsOfAsync(
                ExpansionPredicates(top, questionRelations),
                expansionLimit,
                OwnRowsWhenSplit(resolved),
                asOf,
                systemClock,
                cancellationToken,
                PriorityPredicates(questionRelations))
            .ConfigureAwait(false);

        var seen = top.Select(fact => fact.FactId).ToHashSet(StringComparer.Ordinal);
        foreach (var fact in expanded)
        {
            if (!seen.Add(fact.FactId)) continue;
            var metadata = new Dictionary<string, object>(fact.Metadata, StringComparer.Ordinal)
            {
                [Fact.RetrievalSourceMetadataKey] = Fact.RetrievalSourcePredicateExpansion
            };
            top.Add(fact with { Metadata = metadata });
        }

        return top;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<Fact>> SearchFactsAsOfAsync(
        float[] queryEmbedding,
        DateTimeOffset asOf,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        DateTimeOffset? systemAsOf = null,
        CancellationToken cancellationToken = default)
    {
        var scored = await SearchFactsAsOfWithScoresAsync(queryEmbedding, asOf, limit, minScore, scope, systemAsOf, cancellationToken).ConfigureAwait(false);
        return scored.Select(r => r.Fact).ToList();
    }

    /// <summary>
    /// Point-in-time fact search that keeps its scores. Unlike the live path this has no predicate
    /// expansion, so every returned fact is scored and a plain scored list suffices. Operation name pinned
    /// to <c>SearchFactsAsOfAsync</c> for the same reason as <see cref="SearchEntitiesWithScoresAsync"/>.
    /// </summary>
    public Task<IReadOnlyList<(Fact Fact, double Score)>> SearchFactsAsOfWithScoresAsync(
        float[] queryEmbedding,
        DateTimeOffset asOf,
        int limit,
        double minScore,
        MemoryScope? scope,
        DateTimeOffset? systemAsOf,
        CancellationToken cancellationToken) =>
        SearchWithSharedBudgetAsync(Resolve(scope, nameof(SearchFactsAsOfAsync)), limit, SharedKind.Fact,
            (s, l) => _factRepo.SearchByVectorAsOfAsync(queryEmbedding, asOf, l, minScore, s, systemAsOf, cancellationToken));

    /// <inheritdoc/>
    public async Task<IReadOnlyList<Preference>> SearchPreferencesAsOfAsync(
        float[] queryEmbedding,
        DateTimeOffset asOf,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default)
    {
        var scored = await SearchPreferencesAsOfWithScoresAsync(queryEmbedding, asOf, limit, minScore, scope, cancellationToken).ConfigureAwait(false);
        return scored.Select(r => r.Preference).ToList();
    }

    /// <summary>
    /// Point-in-time preference search that keeps its scores. Operation name pinned to
    /// <c>SearchPreferencesAsOfAsync</c> for the same reason as
    /// <see cref="SearchEntitiesWithScoresAsync"/>.
    /// </summary>
    public Task<IReadOnlyList<(Preference Preference, double Score)>> SearchPreferencesAsOfWithScoresAsync(
        float[] queryEmbedding,
        DateTimeOffset asOf,
        int limit,
        double minScore,
        MemoryScope? scope,
        CancellationToken cancellationToken) =>
        SearchWithSharedBudgetAsync(Resolve(scope, nameof(SearchPreferencesAsOfAsync)), limit, SharedKind.Preference,
            (s, l) => _prefRepo.SearchByVectorAsOfAsync(queryEmbedding, asOf, l, minScore, s, cancellationToken));

    // ── Invalidation & supersession (D5 / D7) — thin owner-scoped delegations, gated through the
    // central isolation policy (#100): these never had a fallback derivation of their own, so this adds
    // a warn/fail-closed gate on top of the existing pass-through rather than replacing anything. ──

    /// <summary>
    /// Shared epilogue for the invalidate/delete family (30.4b): perform the write, and recompile the
    /// owner's working-memory block when it actually removed something.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why these needed hooking at all.</b> Every working-memory block query filters
    /// <c>invalidated_at IS NULL</c>. Retracting a fact therefore changes what the block should say —
    /// but nothing recompiled it, so the block kept asserting the retracted value until some unrelated
    /// write happened to trigger a rebuild. That is precisely the staleness this design calls
    /// "manufactures knowledge-update failures", and it is the reason supersession is hooked.
    /// <b>Supersede was hooked and its exact twin was not.</b>
    /// </para>
    /// <para>
    /// Only on a <c>true</c> result: a scoped call that matched nothing changed nothing, and rebuilding
    /// there would spend reads on exactly the calls the isolation guard exists to make free.
    /// </para>
    /// </remarks>
    private async Task<bool> InvalidateThenRebuildAsync(
        Func<MemoryScope, Task<bool>> invalidate,
        Func<CancellationToken, Task<string?>> ownerOfRecord,
        MemoryScope? scope,
        string caller,
        CancellationToken cancellationToken)
    {
        var resolvedScope = Resolve(scope, caller);
        var changed = await invalidate(resolvedScope).ConfigureAwait(false);
        if (!changed) return false;

        // S1. The block to recompile belongs to the RECORD's owner, not to the caller's scope, and
        // under the shipped SingleTenant default those differ on exactly the path that matters: an
        // unscoped or admin call (the MCP maintenance tools permit omitting userId) invalidates
        // alice's fact, the Cypher matches by id with no owner filter and returns true, and a rebuild
        // keyed on the caller's null scope is then skipped entirely -- leaving alice's block asserting
        // the value that was just retracted. That is the staleness this seam exists to prevent,
        // reintroduced through the back door.
        //
        // The extra read is charged to the ADMIN path only. A scoped call already knows the owner, so
        // the ordinary invalidation pays nothing for a rare case.
        var owner = resolvedScope.OwnerId;
        if (string.IsNullOrEmpty(owner))
        {
            owner = await ownerOfRecord(cancellationToken).ConfigureAwait(false);
        }

        await _rebuilder
            .RebuildAsync(owner, "an invalidation", cancellationToken)
            .ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc/>
    public Task<bool> InvalidateFactAsync(string factId, MemoryScope? scope = null, CancellationToken cancellationToken = default)
        => InvalidateThenRebuildAsync(
            resolved => _factRepo.InvalidateAsync(factId, resolved, cancellationToken),
            async ct => (await _factRepo.GetByIdAsync(factId, ct).ConfigureAwait(false))?.OwnerId,
            scope, nameof(InvalidateFactAsync), cancellationToken);

    /// <inheritdoc/>
    public Task<bool> InvalidateEntityAsync(string entityId, MemoryScope? scope = null, CancellationToken cancellationToken = default)
        => InvalidateThenRebuildAsync(
            resolved => _entityRepo.InvalidateAsync(entityId, resolved, cancellationToken),
            async ct => (await _entityRepo.GetByIdAsync(entityId, ct).ConfigureAwait(false))?.OwnerId,
            scope, nameof(InvalidateEntityAsync), cancellationToken);

    /// <inheritdoc/>
    public Task<bool> InvalidatePreferenceAsync(string preferenceId, MemoryScope? scope = null, CancellationToken cancellationToken = default)
        => InvalidateThenRebuildAsync(
            resolved => _prefRepo.InvalidateAsync(preferenceId, resolved, cancellationToken),
            async ct => (await _prefRepo.GetByIdAsync(preferenceId, ct).ConfigureAwait(false))?.OwnerId,
            scope, nameof(InvalidatePreferenceAsync), cancellationToken);

    /// <inheritdoc/>
    /// <remarks>
    /// Rebuilds the working-memory block on success. THIS is the call the staleness canary exercises:
    /// supersession is the write that makes a block wrong, and a block asserting a superseded value
    /// would manufacture failures in the weakest measured question type.
    /// </remarks>
    public async Task<bool> SupersedeFactAsync(string loserFactId, string winnerFactId, MemoryScope? scope = null, CancellationToken cancellationToken = default)
    {
        var resolved = Resolve(scope, nameof(SupersedeFactAsync));
        var loser = await _factRepo.GetByIdAsync(loserFactId, cancellationToken).ConfigureAwait(false);
        var winner = await _factRepo.GetByIdAsync(winnerFactId, cancellationToken).ConfigureAwait(false);
        if (loser is not null && winner is not null && SupersedablePair(resolved, loser.OwnerId, winner.OwnerId))
            EnsureMayReplace(loserFactId, winnerFactId, loser.Confidence, loser.SourceMessageIds, winner.Confidence, winner.SourceMessageIds);
        var superseded = await _factRepo
            .SupersedeAsync(loserFactId, winnerFactId, resolved, cancellationToken).ConfigureAwait(false);
        if (superseded)
            await RebuildWorkingMemoryAsync(resolved?.OwnerId, cancellationToken).ConfigureAwait(false);

        return superseded;
    }

    /// <inheritdoc/>
    public async Task<bool> SupersedePreferenceAsync(string loserPreferenceId, string winnerPreferenceId, MemoryScope? scope = null, CancellationToken cancellationToken = default)
    {
        var resolved = Resolve(scope, nameof(SupersedePreferenceAsync));
        var loser = await _prefRepo.GetByIdAsync(loserPreferenceId, cancellationToken).ConfigureAwait(false);
        var winner = await _prefRepo.GetByIdAsync(winnerPreferenceId, cancellationToken).ConfigureAwait(false);
        if (loser is not null && winner is not null && SupersedablePair(resolved, loser.OwnerId, winner.OwnerId))
            EnsureMayReplace(loserPreferenceId, winnerPreferenceId, loser.Confidence, loser.SourceMessageIds, winner.Confidence, winner.SourceMessageIds);
        var superseded = await _prefRepo
            .SupersedeAsync(loserPreferenceId, winnerPreferenceId, resolved, cancellationToken).ConfigureAwait(false);
        if (superseded)
            await RebuildWorkingMemoryAsync(resolved?.OwnerId, cancellationToken).ConfigureAwait(false);

        return superseded;
    }

    /// <summary>
    /// TT-13: the bar is judged only for a pair the store would supersede in this scope (both the scope owner's, or on
    /// the unscoped path both one owner's): anything else is left to the repository's own refusal, so a refusal never
    /// tells a caller about another owner's memory.
    /// </summary>
    private static bool SupersedablePair(MemoryScope? scope, string? loserOwner, string? winnerOwner) =>
        scope?.OwnerId is { } owner
            ? string.Equals(loserOwner, owner, StringComparison.Ordinal) && string.Equals(winnerOwner, owner, StringComparison.Ordinal)
            : string.Equals(loserOwner, winnerOwner, StringComparison.Ordinal);

    /// <summary>
    /// TT-13: an explicit supersession needs a winner that meets the bar (<see cref="LongTermMemoryOptions.SupersessionConfidenceFloor"/>,
    /// <see cref="LongTermMemoryOptions.RequireSourcedWinnerForSourcedLoser"/>); otherwise nothing changes and the caller is told why.
    /// </summary>
    private void EnsureMayReplace(string loserId, string winnerId, double loserConfidence, IReadOnlyCollection<string> loserSources,
        double winnerConfidence, IReadOnlyCollection<string> winnerSources)
    {
        if (_options.RequireSourcedWinnerForSourcedLoser && loserSources.Count > 0 && winnerSources.Count == 0)
            throw new MemorySupersessionRefusedException(loserId, winnerId,
                "the winner has no source message, and the memory it would replace was extracted from a conversation.");
        var floor = _options.SupersessionConfidenceFloor;
        if (winnerConfidence < floor && winnerConfidence < loserConfidence)
            throw new MemorySupersessionRefusedException(loserId, winnerId, string.Create(CultureInfo.InvariantCulture,
                $"the winner's confidence {winnerConfidence:0.##} is below {floor:0.##} and below that of the memory it would replace ({loserConfidence:0.##})."));
    }

    // ── #100 Stage 2: every remaining read/write in this service now goes through the central policy
    // too, not just invalidate/supersede — a write with no owner (or a read with no scope) fails closed
    // under StrictMultiTenant instead of silently persisting as shared / reading global. ──

    /// <summary>Resolves the scope a read (or scope-shaped delete) should actually use.</summary>
    private MemoryScope Resolve(MemoryScope? scope, string operationName) =>
        _isolationPolicy.ResolveReadScope(scope, ownerId: null, operationName, MemoryOperationAccess.Tenant);

    /// <summary>Resolves the owner id a write should actually stamp onto the new/updated record.</summary>
    private string? ResolveOwner(string? ownerId, string operationName) =>
        _isolationPolicy.ResolveWriteOwner(ownerId, operationName, MemoryOperationAccess.Tenant);
}

/// <summary>
/// Internal scored-search capability implemented by the built-in long-term memory service. Every one of
/// these searches is scored by the vector index and the score is then dropped on the way out of
/// <see cref="ILongTermMemoryService"/>; this contract recovers it <b>without issuing a second query</b>,
/// so <c>MemoryContextSection.RankedItems</c> can be populated for facts, entities and preferences.
/// Kept separate from the public interface for the same reason as <see cref="IScoredMessageSearch"/>:
/// the interface is SemVer-locked and adding members would break every external implementor.
/// </summary>
internal interface IScoredLongTermSearch
{
    Task<IReadOnlyList<(Entity Entity, double Score)>> SearchEntitiesWithScoresAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<(Preference Preference, double Score)>> SearchPreferencesWithScoresAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        CancellationToken cancellationToken);

    Task<ScoredFactSearchResult> SearchFactsWithScoresAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        bool expandByPredicate,
        int expansionLimit,
        IReadOnlyList<string> questionRelations,
        CancellationToken cancellationToken);

    Task<ScoredFactSearchResult> SearchCurrentFactsWithScoresAsync(
        float[] queryEmbedding, int limit, double minScore, MemoryScope? scope,
        RecallOptions options, IReadOnlyList<string> questionRelations, CancellationToken cancellationToken);

    // Point-in-time siblings. Bitemporal recall assembles the same five sections from a second code path,
    // so leaving these out would have shipped the instrument to only one of the two recall paths.

    Task<IReadOnlyList<(Entity Entity, double Score)>> SearchEntitiesAsOfWithScoresAsync(
        float[] queryEmbedding,
        DateTimeOffset asOf,
        int limit,
        double minScore,
        MemoryScope? scope,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<(Preference Preference, double Score)>> SearchPreferencesAsOfWithScoresAsync(
        float[] queryEmbedding,
        DateTimeOffset asOf,
        int limit,
        double minScore,
        MemoryScope? scope,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<(Fact Fact, double Score)>> SearchFactsAsOfWithScoresAsync(
        float[] queryEmbedding,
        DateTimeOffset asOf,
        int limit,
        double minScore,
        MemoryScope? scope,
        DateTimeOffset? systemAsOf,
        CancellationToken cancellationToken);
}

/// <summary>
/// Fact recall split into the two things a diagnostics-enabled caller needs.
/// </summary>
/// <param name="Facts">
/// Every fact that goes into the context, predicate expansion included — identical, in content and order,
/// to what <c>SearchFactsAsync</c> returns for the same arguments.
/// </param>
/// <param name="Scored">
/// The subset the vector index actually scored. Expansion facts are retrieved by predicate, not by
/// similarity, so they have no score and are absent here rather than carrying a fabricated one — which is
/// what lets a reader tell "retrieved weakly" apart from "not ranked at all".
/// </param>
internal sealed record ScoredFactSearchResult(
    IReadOnlyList<Fact> Facts,
    IReadOnlyList<(Fact Fact, double Score)> Scored);
