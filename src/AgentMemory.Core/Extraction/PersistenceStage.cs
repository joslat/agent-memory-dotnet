using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AgentMemory.Abstractions.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Exceptions;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Services;

namespace AgentMemory.Core.Extraction;

/// <summary>
/// Coordinates embedding preparation, typed writes and their consequences.
/// Owns the storage transaction and confirmed-rollback replay boundaries.
/// </summary>
internal sealed class PersistenceStage : IPersistenceStage
{
    private readonly IdentityIngestion? _identity;
    private readonly TimeProvider _clock;
    private readonly ExtractionOptions _options;
    private readonly IMemoryPersistenceTransaction _persistenceTransaction;
    private readonly ILogger<PersistenceStage> _logger;
    private readonly WorkingMemoryRebuilder _rebuilder;
    private readonly ConfirmedMemoryReinforcement _reinforcement;
    private readonly MemoryEmbeddingPreparation _embeddingPreparation;
    private readonly EntityPersistence _entityPersistence;
    private readonly RelationshipPersistence _relationshipPersistence;
    private readonly PreferencePersistence _preferencePersistence;
    private readonly FactPersistence _factPersistence;
    private readonly JudgedMemoryClosings _judgedClosings;
    private readonly CorrectedNamePropagation _namePropagation;
    private readonly EdgeEnding _edgeEnding;
    private readonly IMemoryOperationReceiptStore? _receipts;

    public PersistenceStage(
        IEmbeddingOrchestrator embeddingOrchestrator,
        IEntityRepository entityRepository,
        IFactRepository factRepository,
        IPreferenceRepository preferenceRepository,
        IRelationshipRepository relationshipRepository,
        TimeProvider clock,
        IIdGenerator idGenerator,
        ILogger<PersistenceStage> logger,
        IMemoryPersistenceTransaction persistenceTransaction,
        IOptions<ExtractionOptions>? extractionOptions = null,
        // 30.4. Optional and last, mirroring LongTermMemoryService: a host that has not registered the
        // working-memory tier keeps the exact previous construction shape.
        IWorkingMemoryService? workingMemory = null,
        IOptions<MemoryOptions>? memoryOptions = null,
        // 41.06. Optional and last for the same reason: without a judge the write path is exactly what it was.
        IMemoryUpdateJudge? updateJudge = null,
        // Optional and last: asked for the writer's named closings only when the judge above is
        // missing, off or fails.
        IMemoryUpdateJudgeFallback? fallbackJudge = null,
        IdentityIngestion? identity = null,
        // R2. Optional and last: only an applied-once write (ExtractionRequest.OperationId) reads or writes receipts.
        IMemoryOperationReceiptStore? receipts = null)
    {
        _identity = identity;
        _receipts = receipts;
        _reinforcement = new ConfirmedMemoryReinforcement(factRepository, preferenceRepository,
            memoryOptions?.Value.ConfidenceReinforcementAlpha ?? 0.0, logger);
        _clock = clock;
        _logger = logger;
        _persistenceTransaction = persistenceTransaction ?? throw new ArgumentNullException(nameof(persistenceTransaction));
        _options = extractionOptions?.Value ?? new ExtractionOptions();
        _embeddingPreparation = new MemoryEmbeddingPreparation(embeddingOrchestrator, _options, logger);
        _entityPersistence = new EntityPersistence(entityRepository, factRepository, embeddingOrchestrator, _options, logger);
        var closings = new ClosingPipeline(factRepository, preferenceRepository, relationshipRepository, entityRepository, _options);
        _relationshipPersistence = new RelationshipPersistence(entityRepository, relationshipRepository, clock, idGenerator, _options, logger, closings, requireResolvedIdentity: _identity?.Enabled == true);
        _preferencePersistence = new PreferencePersistence(preferenceRepository, clock, idGenerator, _options, logger, closings);
        var factPreparation = new FactPreparation(factRepository, idGenerator, clock, logger);
        _factPersistence = new FactPersistence(factRepository, clock, _options, logger, factPreparation, closings, preserveIdentity: _identity?.Enabled == true);
        _judgedClosings = new JudgedMemoryClosings(embeddingOrchestrator, entityRepository, factRepository,
            preferenceRepository, relationshipRepository, clock, _options, logger,
            new ClosingPolicy(_options, updateJudge, fallbackJudge, logger), closings, structuredFactKeys: _identity?.Enabled == true);
        _namePropagation = new CorrectedNamePropagation(entityRepository, factRepository, embeddingOrchestrator,
            clock, idGenerator, _options, logger, closings);
        _edgeEnding = new EdgeEnding(entityRepository, factRepository, relationshipRepository, clock, _options, logger, closings);
        // 40.65. The same "on and inert" signal supersession gives: the option only says how a closing is recorded.
        if (_options.BitemporalChanges && !_options.SupersedeReplacedFacts && Interlocked.Exchange(ref s_warnedInertBitemporal, 1) == 0)
            _logger.LogWarning(
                "ExtractionOptions.BitemporalChanges is ENABLED but SupersedeReplacedFacts is off, so nothing is closed and "
                + "the option is on and inert. Turn SupersedeReplacedFacts on for changes and corrections to be recorded.");
        _rebuilder = new WorkingMemoryRebuilder(
            workingMemory,
            memoryOptions?.Value.WorkingMemory ?? new WorkingMemoryOptions(),
            _logger);
    }

    private static int s_warnedInertBitemporal;

    /// <summary>
    /// R2. An applied-once write needs every effect inside one store transaction that rolls back atomically, a receipt
    /// store, and no external call while the transaction is open; options whose effects cannot meet that are refused.
    /// </summary>
    public string? AppliedOnceRefusal() =>
        _receipts is null ? "a store that keeps operation receipts"
        : !_persistenceTransaction.SupportsAtomicRollback ? "a store whose persistence transaction rolls back atomically"
        : _identity?.Enabled == true ? "evidence-based identity off (its transaction boundary is its own)"
        : _options.RenameOnCorrectedName ? "RenameOnCorrectedName off (renaming re-embeds after the write)"
        : _options.DerivedMemory.Enabled ? "derived memory off (aggregates are recomputed after the write)"
        : _options.FallBackToExtractorsWhenWriterFails && _judgedClosings.IsEnabled
            ? "FallBackToExtractorsWhenWriterFails off while an update judge is registered (its similarity judging calls a model during the write)"
        : null;

    public Task<MemoryOperationReceipt?> FindReceiptAsync(string messageId, CancellationToken cancellationToken = default) =>
        _receipts?.GetAsync(messageId, cancellationToken) ?? Task.FromResult<MemoryOperationReceipt?>(null);

    public async Task<PersistenceResult> PersistAsync(
        ExtractionStageResult extraction,
        string? ownerId = null,
        MemoryTrustLevel trustLevel = MemoryTrustLevel.Untrusted,
        CancellationToken cancellationToken = default)
    {
        var started = _clock.GetUtcNow();
        var result = await PersistCoreAsync(extraction, ownerId, trustLevel, cancellationToken)
            .ConfigureAwait(false);

        if (result.DeferredNamedClosings is { } followup)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var closed = await followup(cancellationToken).ConfigureAwait(false);
            var byWinner = closed.GroupBy(item => item.Winner, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Select(item => item.Loser).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
            result = result with
            {
                DeferredNamedClosings = null,
                Outcomes = result.Outcomes.Select(outcome => outcome.PersistedId is { } id &&
                    outcome.Kind is MemoryItemKind.Fact or MemoryItemKind.Preference && byWinner.TryGetValue(id, out var losers)
                    ? outcome with { Closed = outcome.Closed.Concat(losers).Distinct(StringComparer.Ordinal).ToArray() } : outcome).ToArray()
            };
        }

        // J-11. After the write (whichever path produced it), outside its transaction: a name that replaced another
        // renames what it named. Before the rebuild below, so the working-memory block is compiled from the result.
        if (_identity?.Enabled != true && extraction.AppliedOnce is null)
            await _namePropagation.ApplyAsync(extraction, ownerId, started, cancellationToken).ConfigureAwait(false);

        // What the writer said the turn says again is counted again, as a repeated write is; nothing is rewritten.
        // An applied-once write counted it inside its transaction already, so a replay never counts it twice.
        if (extraction.AppliedOnce is null)
            await _reinforcement.ApplyAsync(extraction, ownerId, cancellationToken).ConfigureAwait(false);

        // Once per persist, and here rather than inside the core so it happens exactly once whichever
        // of the three return paths (atomic / best-effort / replay) produced the result, and outside
        // the storage transaction either way. A throw from the core skips it, which is right: nothing
        // was persisted, so there is nothing to recompile.
        await RebuildWorkingMemoryAsync(ownerId, result, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// Rebuilds working memory once after successful core persistence and post-write consequences.
    /// Runs outside the transaction; the rebuilder handles best-effort failure without undoing stored memories.
    /// </summary>
    private Task RebuildWorkingMemoryAsync(
        string? ownerId, PersistenceResult result, CancellationToken cancellationToken)
    {
        if (_rebuilder.IsDisabled) return Task.CompletedTask;

        // Nothing landed, nothing to recompile. Relationships are excluded on purpose: the block is
        // compiled from facts, preferences and entities, so a relationship-only persist cannot change it.
        if (result.EntityCount + result.FactCount + result.PreferenceCount == 0) return Task.CompletedTask;

        return _rebuilder.RebuildAsync(ownerId, "a persist", cancellationToken);
    }

    private async Task<PersistenceResult> PersistCoreAsync(
        ExtractionStageResult extraction,
        string? ownerId,
        MemoryTrustLevel trustLevel,
        CancellationToken cancellationToken)
    {
        // External embedding work is deliberately completed before the storage transaction opens.
        // Holding a database transaction while waiting on a model/provider would amplify contention
        // and make provider latency part of the database failure surface.
        using var activity = AgentMemoryDiagnostics.Source.StartActivity("memory.persist.total");
        if (activity is not null)
        {
            activity.SetTag("memory.persist.entities", extraction.ResolvedEntityMap.Count);
            activity.SetTag("memory.persist.facts", extraction.FilteredFacts.Count);
            activity.SetTag("memory.persist.preferences", extraction.FilteredPreferences.Count);
            activity.SetTag("memory.persist.relationships", extraction.FilteredRelationships.Count);
        }

        // 37.2. The object written twice ("Daniel | is a chef | chef") is written once. Always: it is how the triple
        // reads, not a feature.
        if (extraction.FilteredFacts.Count > 0)
            extraction = extraction with { FilteredFacts = [.. extraction.FilteredFacts.Select(PredicateEcho.Trim)] };

        // 36.4. A change of mind in the shape supersession can act on: ages as the single-valued `age`, and the
        // state an event entails ("moved to" -> "lives in") beside it. Only with supersession, the feature it serves.
        if (_identity?.Enabled != true && _options.SupersedeReplacedFacts && !extraction.WrittenByWriter && extraction.FilteredFacts.Count > 0)
            extraction = extraction with
            {
                FilteredFacts = ReplacementShapes.Prepare(
                    extraction.FilteredFacts,
                    name => extraction.ResolvedEntityMap.TryGetValue(name, out var entity) ? entity.Type : null,
                    _clock.GetUtcNow()),
            };

        // USER-RELATION-DROP (22 Nov 2026). A relationship to the owner anchors on the owner's named person; until a name is
        // known there is none, and "Theo -[BROTHER_OF]-> user" was skipped and lost. Kept instead as the fact "Theo |
        // brother of | user", which recall's connections follow; before preparation, so it is embedded like any fact.
        if (_identity?.Enabled != true && !string.IsNullOrWhiteSpace(ownerId) &&
            extraction.FilteredRelationships.Any(UserRelationFacts.ToUser))
            extraction = await KeepUnanchoredUserRelationsAsync(extraction, ownerId!, cancellationToken).ConfigureAwait(false);

        if (_identity?.Enabled == true) _identity.AssertOwnsTransactionBoundary();
        if (_identity?.Enabled == true && extraction.FilteredRelationships.Count > 0 && extraction.IdentityRelationships.Count == 0)
            throw new InvalidOperationException("Identity relationship observations must be frozen by the extraction stage before persistence.");
        var preparationInput = _identity?.Enabled == true ? extraction with
        {
            ResolvedEntityMap = extraction.IdentityPlans.DistinctBy(plan => plan.Decision.ObservationKey)
                .ToDictionary(plan => plan.Decision.Observation.EntityId, plan => plan.Decision.Observation, StringComparer.Ordinal)
        } : extraction;
        var prepared = await _embeddingPreparation.PrepareAsync(preparationInput, cancellationToken).ConfigureAwait(false);
        if (_options.DeduplicateWithinExtraction && prepared.Facts.Count > 1)
        {
            // ILC-29: identity keeps each original phrasing, so with it only exact copies merge (they are tied to the same people).
            var (kept, merged) = _identity?.Enabled == true
                ? WithinExtractionFactDeduplication.MergeExact(prepared.Facts)
                : WithinExtractionFactDeduplication.Merge(prepared.Facts, _options.WithinExtractionDuplicateThreshold);
            prepared = prepared with { Facts = kept, Outcomes = [.. prepared.Outcomes, .. merged] };
        }
        if (extraction.AppliedOnce is { } once)
            return await PersistOnceAsync(extraction, ownerId, trustLevel, prepared, once, cancellationToken).ConfigureAwait(false);
        if (_identity?.Enabled == true)
        {
            var failures = extraction.Outcomes.Concat(prepared.Outcomes).Where(outcome => outcome.Status == IngestionItemStatus.Failed).ToArray();
            if (failures.Length > 0) throw new MemoryIngestionException("Identity ingestion preparation failed; nothing was persisted.", failures);
            var includeShared = extraction.IdentityIncludeSharedSources || extraction.IdentityPlans.Any(plan => plan.IncludeShared);
            try
            {
                return await _identity.ExecuteAsync(ownerId, includeShared, extraction.SourceMessageIds,
                    ct => PersistPreparedAsync(extraction, ownerId, trustLevel, prepared, ct), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (MemoryIngestionException ex)
            {
                var durablePreparation = ex.CompletedOutcomes.Where(outcome =>
                    outcome.Stage != IngestionStage.Persistence || outcome.Status != IngestionItemStatus.Succeeded).ToArray();
                throw new MemoryIngestionException("Atomic identity ingestion failed; no successful persistence outcome is acknowledged.",
                    durablePreparation, ex);
            }
            catch (Exception ex)
            {
                // A missing commit acknowledgement can leave the whole operation stored. Stable-key retry discovers it.
                throw new MemoryIngestionException("Atomic identity ingestion was not acknowledged; retry its stable source keys.",
                    extraction.Outcomes.Concat(prepared.Outcomes).ToArray(), ex);
            }
        }
        if (_options.FailureMode == IngestionFailureMode.FailFast)
        {
            try
            {
                return await _persistenceTransaction.ExecuteAsync(
                    ct => PersistPreparedAsync(extraction, ownerId, trustLevel, prepared, ct),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (MemoryIngestionException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Transaction-entry, commit, and rollback-confirmation failures occur outside the
                // per-item catch blocks below. Preserve the documented fail-fast boundary while
                // retaining the provider/transaction failure as the inner cause. Outcomes created
                // inside the rolled-back transaction are deliberately excluded as non-durable.
                var completedOutcomes = extraction.Outcomes.Concat(prepared.Outcomes).ToList();
                throw new MemoryIngestionException(
                    "Atomic memory persistence failed.", completedOutcomes, ex);
            }
        }

        if (!_options.UseCoalescedPersistenceTransactions ||
            !_persistenceTransaction.SupportsAtomicRollback)
        {
            return await PersistPreparedAsync(
                extraction, ownerId, trustLevel, prepared, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return await _persistenceTransaction.ExecuteAsync(
                async ct =>
                {
                    var result = await PersistPreparedAsync(
                        extraction, ownerId, trustLevel, prepared, ct).ConfigureAwait(false);
                    if (result.Outcomes.Any(outcome => outcome.Status == IngestionItemStatus.Failed))
                        throw new ReplayBestEffortPersistenceException();
                    return result;
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (ReplayBestEffortPersistenceException)
        {
            // ExecuteAsync may surface this marker only after its provider rollback completed. Reuse
            // the already prepared embeddings and replay through today's item-isolated best-effort path.
            return await PersistPreparedAsync(
                extraction, ownerId, trustLevel, prepared, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class ReplayBestEffortPersistenceException : Exception;

    /// <summary>
    /// USER-RELATION-DROP: with no name for the owner (stated in this turn or stored), each relationship to the owner
    /// becomes a fact ("Theo | brother of | user") instead of an edge that has nothing to anchor on. A triple the turn
    /// already states as a fact is not added twice. With a name, nothing changes: the edge anchors on the named person.
    /// </summary>
    private async Task<ExtractionStageResult> KeepUnanchoredUserRelationsAsync(
        ExtractionStageResult extraction, string ownerId, CancellationToken cancellationToken)
    {
        if (_options.ResolveUserToName &&
            await _entityPersistence.FindUserNameAsync(extraction.FilteredFacts, ownerId, cancellationToken).ConfigureAwait(false) is not null)
            return extraction;

        var facts = extraction.FilteredFacts.ToList();
        var stated = facts.Select(fact => FactNames.CanonicalTripleKey(fact.Subject, fact.Predicate, fact.Object))
            .ToHashSet(StringComparer.Ordinal);
        var relationships = new List<ExtractedRelationship>(extraction.FilteredRelationships.Count);
        foreach (var relationship in extraction.FilteredRelationships)
        {
            if (!UserRelationFacts.ToUser(relationship))
            {
                relationships.Add(relationship);
                continue;
            }
            var fact = UserRelationFacts.AsFact(relationship);
            if (stated.Add(FactNames.CanonicalTripleKey(fact.Subject, fact.Predicate, fact.Object))) facts.Add(fact);
            _logger.LogDebug("Relationship '{Source}-{Type}->{Target}' kept as a fact: the owner has no name to anchor it on yet.",
                relationship.SourceEntity, relationship.RelationshipType, relationship.TargetEntity);
        }
        return extraction with { FilteredFacts = facts, FilteredRelationships = relationships };
    }

    /// <summary>
    /// R2. One applied-once write: the judge before the transaction, then every effect, the writer's confirmations and the
    /// receipt in one fail-fast transaction. Any failure rolls all of it back; a receipt already on the message (another
    /// commit won) rolls this one back and reports that one.
    /// </summary>
    private async Task<PersistenceResult> PersistOnceAsync(ExtractionStageResult extraction, string? ownerId,
        MemoryTrustLevel trustLevel, PreparedEmbeddings prepared, AppliedOnceOperation once, CancellationToken cancellationToken)
    {
        var verdicts = extraction.WrittenByWriter
            ? await _judgedClosings.PrejudgeNamedAsync(extraction, ownerId,
                [.. prepared.Facts.SelectMany(fact => fact.WithClosingProposals())], [.. prepared.Preferences.Select(preference => preference.Item)],
                cancellationToken).ConfigureAwait(false)
            : new Dictionary<string, double>(StringComparer.Ordinal);
        extraction = extraction with { PrejudgedNamedVerdicts = verdicts };
        return await _persistenceTransaction.ExecuteAsync(async ct =>
        {
            if (await _receipts!.GetAsync(once.MessageId, ct).ConfigureAwait(false) is { } existing)
                throw new AppliedOnceRaceException(existing);
            var result = await PersistPreparedAsync(extraction, ownerId, trustLevel, prepared, ct, forceFailFast: true).ConfigureAwait(false);
            var failures = result.Outcomes.Where(outcome => outcome.Status == IngestionItemStatus.Failed).ToArray();
            if (failures.Length > 0)
                throw new MemoryIngestionException("An applied-once write failed; nothing of it was kept.", failures);
            await _reinforcement.ApplyAsync(extraction, ownerId, ct).ConfigureAwait(false);
            var written = result.Outcomes.Where(outcome => outcome is { Status: IngestionItemStatus.Succeeded, PersistedId: not null }).ToList();
            var receipt = new MemoryOperationReceipt
            {
                OperationId = once.OperationId,
                MessageId = once.MessageId,
                AppliedAtUtc = _clock.GetUtcNow(),
                FactIds = [.. written.Where(o => o.Kind == MemoryItemKind.Fact).Select(o => o.PersistedId!).Distinct(StringComparer.Ordinal)],
                PreferenceIds = [.. written.Where(o => o.Kind == MemoryItemKind.Preference).Select(o => o.PersistedId!).Distinct(StringComparer.Ordinal)],
                ClosedIds = [.. result.Outcomes.SelectMany(o => o.Closed).Distinct(StringComparer.Ordinal)],
            };
            await _receipts.RecordAsync(receipt, ct).ConfigureAwait(false);
            return result with { Receipt = receipt };
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PersistenceResult> PersistPreparedAsync(
        ExtractionStageResult extraction,
        string? ownerId,
        MemoryTrustLevel trustLevel,
        PreparedEmbeddings prepared,
        CancellationToken cancellationToken,
        bool forceFailFast = false)
    {
        var sourceMessageIds = extraction.SourceMessageIds;
        if (extraction.OwnedTurn is { } evidence)
        {
            if (_identity is null) throw new InvalidOperationException("Private turns require evidence-based identity.");
            await _identity.ValidateOwnedTurnAsync(evidence, extraction, ownerId, cancellationToken).ConfigureAwait(false);
        }
        var failFast = forceFailFast || _identity?.Enabled == true || _options.FailureMode == IngestionFailureMode.FailFast;
        var outcomes = new List<IngestionItemOutcome>(extraction.Outcomes);
        outcomes.AddRange(prepared.Outcomes);
        if (extraction.LocalDeclaration is { } local &&
            (_identity is not { Enabled: true, CanReadFamilyDeclarations: true } || !local.Matches(extraction, prepared, ownerId)))
            throw new InvalidOperationException("The local declaration or its owner changed.");
        if (_identity is { Enabled: true, CheckFamilyReplay: true } && await _identity.ReplayIntroductionAsync(
            extraction, prepared, ownerId, outcomes, cancellationToken).ConfigureAwait(false) is { } replay) return replay;
        bool revisions = ownerId is not null && _identity is { Enabled: true } && _identity.CheckRevisions(_options);
        if (extraction.LocalDeclaration is null && ownerId is not null && _identity is { Enabled: true } &&
            (revisions || _identity.CheckDeclarations || _identity.CheckRelativeClauses && _identity.HasActivityReceipt) &&
            await _identity.ReplayRevisionAsync(extraction, prepared, ownerId, outcomes,
                revisions, cancellationToken).ConfigureAwait(false) is { } retry) return retry;
        if (_identity is { Enabled: true, HasActivityReceipt: true } && prepared.Facts.Count != 0)
            throw new InvalidOperationException("The original activity requires a verified replay.");
        var closings = new List<(string Winner, string Loser)>();
        PersistenceClosingJournal.Begin(closings);

        // 1. Resolve the speaker, then persist entities for fact and relationship resolution.
        // I-5. "user" is the owner: once the user has said their name, what they say about themselves is
        // stored under it. Read only when this extraction has something to rewrite.
        var userName = _identity?.Enabled != true && _options.ResolveUserToName && !string.IsNullOrWhiteSpace(ownerId) &&
                       (prepared.Facts.Any(f => MemoryUserNames.MeansUser(f.Item, subject: true) || MemoryUserNames.MeansUser(f.Item, subject: false)) ||
                        prepared.Entities.Keys.Any(MemoryUserNames.IsSelf) ||
                        extraction.FilteredRelationships.Any(r => MemoryUserNames.MeansUserEndpoint(r.SourceEntity, source: true) ||
                                                                  MemoryUserNames.MeansUserEndpoint(r.TargetEntity, source: false)))
            ? await _entityPersistence.FindUserNameAsync(prepared.Facts, ownerId!, cancellationToken).ConfigureAwait(false)
            : null;

        EntityPersistenceResult persistedEntities;
        RepeatedRole? repeat = null;
        RecordedRole? recorded = null;
        bool qualifiedRevision = false;
        bool skipActivity = false;
        if (_identity?.Enabled == true)
            (extraction, persistedEntities, repeat, recorded, qualifiedRevision, skipActivity) = await _identity.PersistObservationsAsync(
                extraction, prepared, ownerId, trustLevel, outcomes, revisions,
                _options.RequireExplicitSubjectCorrections, cancellationToken).ConfigureAwait(false);
        else
            persistedEntities = await _entityPersistence.PersistAsync(
                prepared.Entities, userName, ownerId, trustLevel, sourceMessageIds, outcomes, failFast, cancellationToken).ConfigureAwait(false);
        var persistedEntityMap = persistedEntities.ByName;
        // The confirmation transaction already recorded the exact second
        // statement. Upserting its role here would erase the first citation.
        if (recorded?.Competition is { } conflict)
        {
            // Return the independent observation ID without introducing a
            // relationship into the writer's automatic closing inputs.
            PersistenceOutcomes.RecordSuccess(outcomes, MemoryItemKind.Relationship, FactNames.FactSourceKey(conflict.Role),
                recorded.PersistedId, recorded.ReplayedActivityId is null ? MemoryWriteEffect.Created : MemoryWriteEffect.AlreadyStored);
            if (recorded.ReplayedActivityId is { } existing)
                PersistenceOutcomes.RecordSuccess(outcomes, MemoryItemKind.Fact, FactNames.FactSourceKey(conflict.Activity.Item),
                    existing, MemoryWriteEffect.AlreadyStored);
            prepared = prepared with { Facts = recorded.ReplayedActivityId is null ? [conflict.Activity] : [] };
        }
        else if (recorded is not null && repeat is not null)
        {
            PersistenceOutcomes.RecordSuccess(outcomes, MemoryItemKind.Fact, FactNames.FactSourceKey(repeat.Role),
                recorded.PersistedId, MemoryWriteEffect.AlreadyStored);
            if (recorded.ReplayedActivityId is { } existing)
                PersistenceOutcomes.RecordSuccess(outcomes, MemoryItemKind.Fact, FactNames.FactSourceKey(repeat.Activity.Item),
                    existing, MemoryWriteEffect.AlreadyStored);
            prepared = prepared with { Facts = recorded.ReplayedActivityId is null ? [repeat.Activity] : [] };
        }
        else if (skipActivity)
        {
            // Report the skipped fact separately from the new observation.
            // Never hand the caller an ID for an unproven same-person match.
            outcomes.Add(new IngestionItemOutcome
            {
                Kind = MemoryItemKind.Fact, Stage = IngestionStage.Persistence,
                Status = IngestionItemStatus.Skipped, ErrorCode = MemoryErrorCodes.FactCitationPreserved,
                SourceKey = FactNames.FactSourceKey(prepared.Facts[0].Item)
            });
            prepared = prepared with { Facts = [] };
        }
        var persistedFacts = await _factPersistence.PersistAsync(
            prepared.Facts, persistedEntityMap, userName, ownerId, trustLevel, sourceMessageIds,
            outcomes, failFast, extraction.WrittenByWriter, cancellationToken).ConfigureAwait(false);
        if (extraction.FamilyIntroduction is { Action: null } declaration &&
            extraction.IdentityPlans.Any(p => p.Decision.Diagnostics.Contains(FamilyIntroduction.DeclarationReceipt)) &&
            (persistedFacts.WrittenFacts is not [var writtenRole] || !persistedFacts.CreatedIds.Contains(writtenRole.FactId) ||
             writtenRole.SourceMessageIds is not [var root] || extraction.SourceMessageIds is not [var target] || root != target ||
             writtenRole.Subject != declaration.Role.Subject || writtenRole.Predicate != declaration.Role.Predicate ||
             writtenRole.Object != declaration.Role.Object))
            throw new InvalidOperationException("The original declaration must create a new relationship.");
        // A natural-key merge could overwrite a namesake's source before
        // the subject guard runs. Roll it back inside the write transaction.
        // A pending relative clause still writes a fact. It cannot replace
        // a source or clear an invalidation when the actor check fails.
        if ((qualifiedRevision || extraction.RelativeClause && prepared.Facts.Count != 0) &&
            (persistedFacts.WrittenFacts is not [var revised] || !persistedFacts.CreatedIds.Contains(revised.FactId)))
            throw new InvalidOperationException("The qualified activity conflicts with an existing fact.");
        if (recorded is { ReplayedActivityId: null } && (persistedFacts.WrittenFacts is not [var activity] ||
            !persistedFacts.CreatedIds.Contains(activity.FactId)))
            throw new InvalidOperationException("The corroborating statement must add one new activity.");
        var factsByKey = _identity?.Enabled == true
            ? persistedFacts.WrittenFacts.GroupBy(fact => FactNames.CanonicalTripleKey(fact.Subject, fact.Predicate, fact.Object), StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal)
            : persistedFacts.BySourceKey;
        bool pendingCorrection = false;
        IdentityDecision? freshSubject = null;
        if (_identity?.Enabled == true)
        {
            bool explicitOnly = _options.RequireExplicitSubjectCorrections && _options.BitemporalChanges;
            string? correctionId = (_options.DeferCorrectionsForPendingSubjects || explicitOnly) &&
                _options.RequireSameSubjectForWriterReplacements
                ? IdentityIngestion.CorrectionForReview(extraction, prepared, persistedFacts, ownerId) : null;
            var subject = await _identity.BindFactsAsync(extraction.IdentityPlans, persistedFacts, ownerId,
                correctionId, cancellationToken).ConfigureAwait(false);
            pendingCorrection = _options.DeferCorrectionsForPendingSubjects &&
                subject is { Status: IdentityDecisionKind.Pending, ConfirmedEntityId: null };
            // A retry can carry different extraction text or share an older
            // binding. Keep its existing decision path.
            if (explicitOnly && correctionId is not null && persistedFacts.CreatedIds.Contains(correctionId))
                freshSubject = subject;
            // Verify both live endpoints in the same transaction before any success can escape.
            if (extraction.LocalDeclaration is not null && await _identity.ReplayIntroductionAsync(
                extraction, prepared, ownerId, [], cancellationToken).ConfigureAwait(false) is null)
                throw new InvalidOperationException("The local declaration has no complete receipt.");
            if (pendingCorrection)
            {
                for (int i = 0; i < outcomes.Count; i++)
                    if (outcomes[i] is { Kind: MemoryItemKind.Fact, Stage: IngestionStage.Persistence,
                        Status: IngestionItemStatus.Succeeded } && outcomes[i].PersistedId == correctionId)
                        outcomes[i] = outcomes[i] with { CorrectionNeedsIdentityReview = true };
            }
        }
        // R9-RECORD (opt-in): the turn's unresolved-mention records, in the same transaction, linked from its facts.
        if (_identity?.Enabled == true && extraction.UnresolvedMentions.Count > 0)
            await _identity.SaveUnresolvedAsync(extraction.UnresolvedMentions, persistedFacts, ownerId, cancellationToken).ConfigureAwait(false);
        var persistedPreferences = await _preferencePersistence.PersistAsync(
            prepared.Preferences, ownerId, trustLevel, sourceMessageIds, outcomes, failFast,
            extraction.WrittenByWriter, cancellationToken).ConfigureAwait(false);
        var preferencesByKey = persistedPreferences.BySourceKey;
        var persistedRelationships = _identity?.Enabled == true
            ? await _identity.PersistRelationshipObservationsAsync(extraction.IdentityRelationships, persistedEntityMap,
                ownerId, extraction.IdentityIncludeSharedSources || extraction.IdentityPlans.Any(plan => plan.IncludeShared),
                outcomes, cancellationToken).ConfigureAwait(false)
            : await _relationshipPersistence.PersistAsync(
                extraction.FilteredRelationships, persistedEntityMap, userName, ownerId, sourceMessageIds,
                outcomes, failFast, extraction.WrittenByWriter, cancellationToken).ConfigureAwait(false);
        await _edgeEnding.ApplyAsync(persistedFacts.Replacements.Withdrawn, cancellationToken).ConfigureAwait(false);

        // The batch-level signal. Debug-level per-fact logging tells you WHY once you are already
        // looking; this is what makes you look. Warned once per batch rather than per fact so a large
        // ingestion cannot bury it, and only when the option was actually asked for -- a warning on a
        // feature nobody enabled is how warnings stop being read.
        if (_identity?.Enabled != true && _options.SupersedeReplacedFacts && !extraction.WrittenByWriter && persistedFacts.Replacements.Eligible == 0 && persistedFacts.Replacements.Refusals > 0)
        {
            _logger.LogWarning(
                "SupersedeReplacedFacts is ENABLED but none of the {Refused} fact(s) in this batch "
                + "had a predicate declared single-valued, so NO supersession was attempted and no "
                + ":SUPERSEDED_BY edge was written. The feature is on and inert for this content. "
                + "Single-valued relations: {Known}. Either the extracted predicates need to "
                + "canonicalise into that set, or supersession does not apply to this material.",
                persistedFacts.Replacements.Refusals,
                string.Join(", ", MemoryRelationCardinality.SingleValuedPredicates));
        }

        // A store-aware writer named what each new memory replaces: only those pairs go to the judge.
        Func<CancellationToken, Task<IReadOnlyList<(string Winner, string Loser)>>>? deferredNamedClosings = null;
        if (extraction.WrittenByWriter)
        {
            var relationshipIds = persistedRelationships.Inputs.Where(input => persistedRelationships.PersistedIds.Contains(input.Item.RelationshipId))
                .GroupBy(input => input.SourceKey, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().Item.RelationshipId, StringComparer.Ordinal);
            if (_identity?.Enabled == true)
            {
                deferredNamedClosings = async ct =>
                {
                    if (pendingCorrection) return [];
                    // This lead reserves the correction for a proven three-turn
                    // claim. Do not send a generic same-name or edge proposal.
                    bool scoped = !_options.RetireWriterTargetedCorrections && revisions && _identity.CheckNamedCorrections &&
                        PreviousPersonRole.NamedLead(extraction.SourceText) > 0;
                    if (scoped && (!extraction.NamedRoleCorrection || !qualifiedRevision)) return [];
                    var followupClosings = new List<(string Winner, string Loser)>();
                    PersistenceClosingJournal.Begin(followupClosings);
                    await _judgedClosings.CloseNamedAsync(extraction, ownerId,
                        [.. prepared.Facts.SelectMany(fact => fact.WithClosingProposals())], [.. prepared.Preferences.Select(preference => preference.Item)],
                        factsByKey, preferencesByKey, relationshipIds, scoped, freshSubject, ct).ConfigureAwait(false);
                    return followupClosings;
                };
            }
            else await _judgedClosings.CloseNamedAsync(extraction, ownerId,
                [.. prepared.Facts.SelectMany(fact => fact.WithClosingProposals())], [.. prepared.Preferences.Select(preference => preference.Item)],
                factsByKey, preferencesByKey, relationshipIds, false, null, cancellationToken).ConfigureAwait(false);
        }
        // 41.06. A change said in other words closes what it replaces, when a judge is registered.
        else if (_identity?.Enabled != true && _judgedClosings.IsEnabled)
            await _judgedClosings.JudgeUpdatesAsync(
                extraction, ownerId,
                [.. factsByKey.Values.Where(fact => persistedFacts.CreatedIds.Contains(fact.FactId)).DistinctBy(fact => fact.FactId)],
                [.. preferencesByKey.Values.Where(p => persistedPreferences.CreatedIds.Contains(p.PreferenceId)).DistinctBy(p => p.PreferenceId)],
                cancellationToken).ConfigureAwait(false);

        // G4. Each fact (or, through the update judge, preference) that closed others says which.
        if (closings.Count > 0)
        {
            var closedBy = closings.GroupBy(c => c.Winner, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(c => c.Loser).Distinct(StringComparer.Ordinal)], StringComparer.Ordinal);
            for (var i = 0; i < outcomes.Count; i++)
            {
                if (outcomes[i] is { Kind: MemoryItemKind.Fact or MemoryItemKind.Preference, Status: IngestionItemStatus.Succeeded, PersistedId: { } id } &&
                    closedBy.TryGetValue(id, out var losers))
                    outcomes[i] = outcomes[i] with { Closed = losers };
            }
        }

        return new PersistenceResult
        {
            DeferredNamedClosings = deferredNamedClosings,
            EntityCount = persistedEntities.Count,
            FactCount = recorded is null ? persistedFacts.Count : recorded.Competition is null ? 2 : 1,
            PreferenceCount = persistedPreferences.Count,
            RelationshipCount = persistedRelationships.Count + (recorded?.Competition is null ? 0 : 1),
            Outcomes = outcomes
        };
    }
}
