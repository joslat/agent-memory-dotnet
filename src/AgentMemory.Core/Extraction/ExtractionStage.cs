using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AgentMemory.Abstractions.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Exceptions;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction.MergeStrategies;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Validation;

namespace AgentMemory.Core.Extraction;

/// <summary>
/// Runs all registered extractors in parallel, merges results via the configured strategy,
/// applies confidence filtering + entity validation, and resolves entities against the graph.
/// Absorbs the functionality of the former <c>MultiExtractorPipeline</c>.
/// </summary>
internal sealed class ExtractionStage : IExtractionStage
{
    private readonly IdentityIngestion? _identity;
    private readonly IReadOnlyList<IEntityExtractor> _entityExtractors;
    private readonly IReadOnlyList<IFactExtractor> _factExtractors;
    private readonly IReadOnlyList<IPreferenceExtractor> _preferenceExtractors;
    private readonly IReadOnlyList<IRelationshipExtractor> _relationshipExtractors;
    private readonly IReadOnlyList<IUnifiedMemoryExtractor> _unifiedExtractors;
    private readonly IReadOnlyList<IMemoryWriter> _writers;
    private readonly IEntityResolver _entityResolver;
    private readonly ExtractionOptions _options;
    private readonly ILogger<ExtractionStage> _logger;
    private readonly Tiers.MemoryTierReport? _tiers;

    public ExtractionStage(
        IEnumerable<IEntityExtractor> entityExtractors,
        IEnumerable<IFactExtractor> factExtractors,
        IEnumerable<IPreferenceExtractor> preferenceExtractors,
        IEnumerable<IRelationshipExtractor> relationshipExtractors,
        IEnumerable<IUnifiedMemoryExtractor> unifiedExtractors,
        IEntityResolver entityResolver,
        IOptions<ExtractionOptions> extractionOptions,
        ILogger<ExtractionStage> logger,
        // Optional and last: without an enabled writer the stage is exactly what it was.
        IEnumerable<IMemoryWriter>? writers = null,
        // Optional: each leg's tier, logged once on the first write.
        IMemoryTiers? tiers = null,
        IdentityIngestion? identity = null)
    {
        _identity = identity;
        _writers = (writers ?? []).ToList().AsReadOnly();
        _tiers = tiers as Tiers.MemoryTierReport;
        _entityExtractors = entityExtractors.ToList().AsReadOnly();
        _factExtractors = factExtractors.ToList().AsReadOnly();
        _preferenceExtractors = preferenceExtractors.ToList().AsReadOnly();
        _relationshipExtractors = relationshipExtractors.ToList().AsReadOnly();
        _unifiedExtractors = unifiedExtractors.ToList().AsReadOnly();
        _entityResolver = entityResolver;
        _options = extractionOptions.Value;
        _logger = logger;
    }

    public IDisposable? BeginResolutionBatch() =>
        _identity?.Enabled == true ? null : (_entityResolver as IExtractionEntityResolver)?.BeginBatch();

    public IDisposable? BeginOrJoinResolutionBatch() =>
        _identity?.Enabled == true ? null : (_entityResolver as IExtractionEntityResolver)?.BeginOrJoinBatch();

    public void InvalidateResolutionBatch()
    {
        if (_identity?.Enabled != true) (_entityResolver as IExtractionEntityResolver)?.InvalidateBatch();
    }

    public Task<ExtractionStageResult> ExtractForInputAsync(
        ExtractionWindow window,
        ExtractionInputMode inputMode,
        ExtractionTypes typesToExtract,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default)
    {
        if (typesToExtract != ExtractionTypes.None)
        {
            if (inputMode == ExtractionInputMode.ConversationTurn && !_writers.Any(w => w.IsEnabled))
                throw new InvalidOperationException("ConversationTurn requires an enabled IMemoryWriter. Register and enable a writer, or use Unspecified for legacy selection.");
            if (inputMode == ExtractionInputMode.Import && !HasExtractor(typesToExtract))
                throw new InvalidOperationException("Import requires an enabled unified extractor or a registered per-kind extractor for a requested memory type. A store-aware writer alone cannot extract imports.");
        }
        return ExtractCoreAsync(window, typesToExtract, scope, preExtracted: null, cancellationToken, inputMode);
    }

    // Core's graph-only registrations include empty stubs. They are not a provider for an explicit
    // import or a successful fallback after a failed writer. Custom per-kind extractors remain valid.
    private bool HasExtractor(ExtractionTypes types) =>
        _unifiedExtractors.Any(e => e.IsEnabled)
        || (types.HasFlag(ExtractionTypes.Entities) && _entityExtractors.Any(e => e is not Stubs.StubEntityExtractor))
        || (types.HasFlag(ExtractionTypes.Facts) && _factExtractors.Any(e => e is not Stubs.StubFactExtractor))
        || (types.HasFlag(ExtractionTypes.Preferences) && _preferenceExtractors.Any(e => e is not Stubs.StubPreferenceExtractor))
        || (types.HasFlag(ExtractionTypes.Relationships) && _relationshipExtractors.Any(e => e is not Stubs.StubRelationshipExtractor));

    public Task<ExtractionStageResult> ExtractAsync(
        IReadOnlyList<Message> messages,
        ExtractionTypes typesToExtract,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default) =>
        ExtractCoreAsync(
            ExtractionWindow.ForTargets(messages), typesToExtract, scope, preExtracted: null, cancellationToken);

    public Task<ExtractionStageResult> ExtractWithContextAsync(
        ExtractionWindow window,
        ExtractionTypes typesToExtract,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default) =>
        ExtractCoreAsync(window, typesToExtract, scope, preExtracted: null, cancellationToken);

    public Task<ExtractionStageResult> ProcessUnifiedAsync(
        IReadOnlyList<Message> messages,
        UnifiedExtractionResult extracted,
        ExtractionTypes typesToExtract,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(extracted);
        return ExtractCoreAsync(
            ExtractionWindow.ForTargets(messages), typesToExtract, scope, extracted, cancellationToken);
    }

    private async Task<ExtractionStageResult> ExtractCoreAsync(
        ExtractionWindow window,
        ExtractionTypes typesToExtract,
        MemoryScope? scope,
        UnifiedExtractionResult? preExtracted,
        CancellationToken cancellationToken,
        ExtractionInputMode inputMode = ExtractionInputMode.Unspecified)
    {
        _tiers?.LogOnce(_logger);
        var messages = window.Targets;
        if (_identity?.Enabled == true) _identity.AssertOwnsTransactionBoundary();

        // Targets only, never the context (E2). A context turn in here would become an EXTRACTED_FROM
        // edge asserting the memory was stated in a turn the extractors were told not to extract from
        // -- and afterwards that is indistinguishable from correct attribution.
        var sourceMessageIds = messages.Select(m => m.MessageId).ToList();

        // E4. Turns that cannot carry a fact -- "ok, thanks!" -- are not worth a completion. Only on
        // the paying path: when preExtracted is non-null the caller has already spent the call, and
        // gating there would discard a result that has been paid for rather than avoid the cost.
        if ((_options.SkipUninformativeTurns || _options.SkipPlainQuestions)
            && preExtracted is null
            && !ExtractionNoveltyGate.IsWorthExtracting(messages, _options.SkipUninformativeTurns, _options.SkipPlainQuestions))
        {
            // Logged rather than silent: a gate that quietly drops turns is indistinguishable from an
            // extractor that found nothing, and the saving it claims would be unverifiable.
            _logger.LogDebug(
                "Skipping extraction for {Count} turn(s) carrying no extractable content (E4).",
                messages.Count);
            return new ExtractionStageResult { SourceMessageIds = sourceMessageIds, Path = ExtractionPath.Skipped };
        }

        var strategy = _options.MergeStrategy;
        var failFast = _identity?.Enabled == true || _options.FailureMode == IngestionFailureMode.FailFast;

        _logger.LogDebug(
            "ExtractionStage starting. Extractors: {E} entity, {F} fact, {P} preference, {R} relationship. Strategy: {Strategy}.",
            _entityExtractors.Count, _factExtractors.Count,
            _preferenceExtractors.Count, _relationshipExtractors.Count, strategy);

        Task<(IReadOnlyList<ExtractedEntity> Items, IReadOnlyList<IngestionItemOutcome> Outcomes)> entityRun;
        Task<(IReadOnlyList<ExtractedFact> Items, IReadOnlyList<IngestionItemOutcome> Outcomes)> factRun;
        Task<(IReadOnlyList<ExtractedPreference> Items, IReadOnlyList<IngestionItemOutcome> Outcomes)> prefRun;
        Task<(IReadOnlyList<ExtractedRelationship> Items, IReadOnlyList<IngestionItemOutcome> Outcomes)> relRun;
        IReadOnlyList<IngestionItemOutcome> unifiedOutcomes = Array.Empty<IngestionItemOutcome>();
        var unifiedExtractor = typesToExtract != ExtractionTypes.None
            ? _unifiedExtractors.FirstOrDefault(extractor => extractor.IsEnabled)
            : null;
        // A store-aware writer, when one is enabled, decides instead of the extractors, for a window with exactly
        // one user message: the turn it was measured on. A window of several (a whole session, held question turns released
        // together) or of none (a document, assistant content) goes to the extractors as configured. Not on a pre-extracted
        // result: that call is already paid for, and its items were extracted without the store.
        var writer = inputMode != ExtractionInputMode.Import && typesToExtract != ExtractionTypes.None && preExtracted is null
            ? _writers.FirstOrDefault(candidate => candidate.IsEnabled)
            : null;
        if (writer is not null && messages.Count(m => string.Equals(m.Role, "user", StringComparison.OrdinalIgnoreCase)) != 1)
        {
            _logger.LogDebug(
                "The memory writer takes one user message at a time; this window has {Count}, so the extractors write it.",
                messages.Count(m => string.Equals(m.Role, "user", StringComparison.OrdinalIgnoreCase)));
            writer = null;
        }
        // The writer is asked first; when its call fails and the fallback is on, the turn goes on to the extractors below as if
        // no writer were enabled (and is persisted as an extractor turn): the step down is logged, tagged and reported.
        (UnifiedExtractionResult Result, IReadOnlyList<IngestionItemOutcome> Outcomes)? written = null;
        string? writerFallback = null;
        SourceFamilyDeclaration? localDeclaration = null;
        if (preExtracted is null && writer is not null)
        {
            (UnifiedExtractionResult Result, IReadOnlyList<IngestionItemOutcome> Outcomes) attempt;
            if (writer is IFamilyDeclarationWriter { ReadFamilyDeclarations: true } &&
                _identity is { Enabled: true, CanReadFamilyDeclarations: true } &&
                typesToExtract.HasFlag(ExtractionTypes.Entities | ExtractionTypes.Facts) &&
                AgentMemory.Core.Services.SharedScopes.WriteOwner(scope) is { Length: > 0 } declarationOwner &&
                !window.HasContext && messages is [{ } singleDeclaration])
                localDeclaration = SourceFamilyDeclaration.Read(singleDeclaration, declarationOwner);
            if (localDeclaration is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Public tenant reads can include shared rows. A local writer, like the
                // store-aware writer, can use only its owner's evidence. Never narrow
                // another writer's scope or treat the shared-only sentinel as an owner.
                scope = MemoryScope.For(localDeclaration.Owner, includeShared: false);
                attempt = (new UnifiedExtractionResult { Facts = [localDeclaration.Role] }, []);
            }
            else
                attempt = await WriteSafeAsync(writer, window, scope, typesToExtract, cancellationToken).ConfigureAwait(false);
            if (attempt.Outcomes.Count > 0 && _options.FallBackToExtractorsWhenWriterFails
                && (inputMode == ExtractionInputMode.Unspecified || HasExtractor(typesToExtract)))
            {
                writerFallback = attempt.Outcomes[0].ErrorMessage ?? "the memory writer failed";
                _logger.LogWarning(
                    "The memory writer failed ({Reason}); the extractors write this turn instead.", writerFallback);
                Activity.Current?.SetTag("memory.write.fallback", "extractors");
                Activity.Current?.AddEvent(new ActivityEvent("memory.write.fallback", tags: new ActivityTagsCollection
                {
                    ["memory.write.fallback.to"] = "extractors", ["memory.write.fallback.reason"] = writerFallback,
                }));
                writer = null;
            }
            else
            {
                written = attempt;
            }
        }
        if (preExtracted is not null)
        {
            entityRun = CompletedRun(typesToExtract.HasFlag(ExtractionTypes.Entities) ? preExtracted.Entities : []);
            factRun = CompletedRun(typesToExtract.HasFlag(ExtractionTypes.Facts) ? preExtracted.Facts : []);
            prefRun = CompletedRun(typesToExtract.HasFlag(ExtractionTypes.Preferences) ? preExtracted.Preferences : []);
            relRun = CompletedRun(typesToExtract.HasFlag(ExtractionTypes.Relationships) ? preExtracted.Relationships : []);
        }
        else if (written is { } w)
        {
            // A working writer's reported rejections (empty unless it reports any) join the turn's outcomes.
            unifiedOutcomes = w.Result.Outcomes.Count == 0 ? w.Outcomes : [.. w.Outcomes, .. w.Result.Outcomes];
            entityRun = CompletedRun(typesToExtract.HasFlag(ExtractionTypes.Entities) ? w.Result.Entities : []);
            factRun = CompletedRun(typesToExtract.HasFlag(ExtractionTypes.Facts) ? w.Result.Facts : []);
            prefRun = CompletedRun(typesToExtract.HasFlag(ExtractionTypes.Preferences) ? w.Result.Preferences : []);
            relRun = CompletedRun(typesToExtract.HasFlag(ExtractionTypes.Relationships) ? w.Result.Relationships : []);
        }
        else if (unifiedExtractor is not null)
        {
            var unifiedRun = await ExtractUnifiedSafeAsync(
                unifiedExtractor, window, typesToExtract, cancellationToken).ConfigureAwait(false);
            var unified = unifiedRun.Result;
            unifiedOutcomes = unifiedRun.Outcomes;
            entityRun = CompletedRun(typesToExtract.HasFlag(ExtractionTypes.Entities) ? unified.Entities : []);
            factRun = CompletedRun(typesToExtract.HasFlag(ExtractionTypes.Facts) ? unified.Facts : []);
            prefRun = CompletedRun(typesToExtract.HasFlag(ExtractionTypes.Preferences) ? unified.Preferences : []);
            relRun = CompletedRun(typesToExtract.HasFlag(ExtractionTypes.Relationships) ? unified.Relationships : []);
        }
        else
        {
            entityRun = typesToExtract.HasFlag(ExtractionTypes.Entities)
                ? RunExtractorsAsync(_entityExtractors, e => Uncontained(e, window.HasContext ? window : ExtractionWindow.ForTargets(messages), () => window.HasContext
                        ? e.ExtractWithContextAsync(window, cancellationToken)
                        : e.ExtractAsync(messages, cancellationToken), cancellationToken),
                    strategy, MergeStrategyFactory.CreateEntityStrategy, "entity",
                    MemoryItemKind.Entity, MemoryErrorCodes.EntityExtractionFailed, cancellationToken)
                : EmptyRun<ExtractedEntity>();
            factRun = typesToExtract.HasFlag(ExtractionTypes.Facts)
                ? RunExtractorsAsync(_factExtractors, f => Uncontained(f, window.HasContext ? window : ExtractionWindow.ForTargets(messages), () => window.HasContext
                        ? f.ExtractWithContextAsync(window, cancellationToken)
                        : f.ExtractAsync(messages, cancellationToken), cancellationToken),
                    strategy, MergeStrategyFactory.CreateFactStrategy, "fact",
                    MemoryItemKind.Fact, MemoryErrorCodes.FactExtractionFailed, cancellationToken)
                : EmptyRun<ExtractedFact>();
            prefRun = typesToExtract.HasFlag(ExtractionTypes.Preferences)
                ? RunExtractorsAsync(_preferenceExtractors, p => Uncontained(p, window.HasContext ? window : ExtractionWindow.ForTargets(messages), () => window.HasContext
                        ? p.ExtractWithContextAsync(window, cancellationToken)
                        : p.ExtractAsync(messages, cancellationToken), cancellationToken),
                    strategy, MergeStrategyFactory.CreatePreferenceStrategy, "preference",
                    MemoryItemKind.Preference, MemoryErrorCodes.PreferenceExtractionFailed, cancellationToken)
                : EmptyRun<ExtractedPreference>();
            relRun = typesToExtract.HasFlag(ExtractionTypes.Relationships)
                ? RunExtractorsAsync(_relationshipExtractors, r => Uncontained(r, window.HasContext ? window : ExtractionWindow.ForTargets(messages), () => window.HasContext
                        ? r.ExtractWithContextAsync(window, cancellationToken)
                        : r.ExtractAsync(messages, cancellationToken), cancellationToken),
                    strategy, MergeStrategyFactory.CreateRelationshipStrategy, "relationship",
                    MemoryItemKind.Relationship, MemoryErrorCodes.RelationshipExtractionFailed, cancellationToken)
                : EmptyRun<ExtractedRelationship>();
        }

        await Task.WhenAll(entityRun, factRun, prefRun, relRun).ConfigureAwait(false);

        var (rawEntities, entityOutcomes) = await entityRun.ConfigureAwait(false);
        var (rawFacts, factOutcomes) = await factRun.ConfigureAwait(false);
        var (rawPreferences, prefOutcomes) = await prefRun.ConfigureAwait(false);
        var (rawRelationships, relOutcomes) = await relRun.ConfigureAwait(false);

        var outcomes = new List<IngestionItemOutcome>();
        outcomes.AddRange(unifiedOutcomes);
        outcomes.AddRange(entityOutcomes);
        outcomes.AddRange(factOutcomes);
        outcomes.AddRange(prefOutcomes);
        outcomes.AddRange(relOutcomes);

        // TT-05/TT-06: an oversized or malformed fact, preference or relationship never reaches resolution or storage.
        // The raw lists stay as the model returned them (the result reports them); everything after works on the valid ones.
        var itemRules = _options.ItemValidation;
        var validFacts = Validated(rawFacts, fact => ExtractedItemValidator.Fact(fact, itemRules), MemoryItemKind.Fact,
            fact => $"{fact.Subject} {fact.Predicate} {fact.Object}", MemoryErrorCodes.FactValidationFailed, outcomes);
        // A declined local declaration can still reach the writer. Check the
        // target itself before a proposed fact can supply an implicit person,
        // a stored endpoint or a replacement. Keep raw proposals for audit.
        bool checkConfirmations = false;
        if (written is { } proposed && localDeclaration is null &&
            (validFacts.Count != 0 || proposed.Result.ConfirmedFactIds.Count != 0) &&
            writer is IFamilyDeclarationWriter { ReadFamilyDeclarations: true } &&
            _identity is { Enabled: true, CheckFamilyAssertions: true } &&
            AgentMemory.Core.Services.SharedScopes.WriteOwner(scope) is { Length: > 0 } &&
            messages is [{ Role: "user", Content: { } targetText }])
        {
            checkConfirmations = proposed.Result.ConfirmedFactIds.Count != 0;
            validFacts = Validated(validFacts, fact =>
                FamilyIntroduction.UncertainClaim(targetText, fact.Subject, fact.Predicate, fact.Object)
                    ? "The source does not affirm this family relationship." : null,
                MemoryItemKind.Fact, _ => "family relationship", MemoryErrorCodes.FactValidationFailed, outcomes);
        }
        var validPreferences = Validated(rawPreferences, preference => ExtractedItemValidator.Preference(preference, itemRules),
            MemoryItemKind.Preference, preference => preference.PreferenceText, MemoryErrorCodes.PreferenceValidationFailed, outcomes);
        var validRelationships = Validated(rawRelationships, relationship => ExtractedItemValidator.Relationship(relationship, itemRules),
            MemoryItemKind.Relationship, relationship => $"{relationship.SourceEntity}->{relationship.TargetEntity}",
            MemoryErrorCodes.RelationshipValidationFailed, outcomes);

        // FailFast (#101): the four extractor categories above already ran concurrently to completion --
        // in-flight extractor tasks can't be pre-empted -- so "stop at the first failure" is honored at
        // the first point after that where sequential, stoppable work begins: here, and again inside the
        // per-entity resolution loop below.
        if (failFast && outcomes.Any(o => o.Status == IngestionItemStatus.Failed))
        {
            throw new MemoryIngestionException(
                "Ingestion failed fast: one or more extractors threw.", outcomes);
        }

        // Freeze relationship data and reject unsupported storage before identity candidate/model awaits.
        var identityRelationships = _identity?.Enabled == true
            ? _identity.PrepareRelationshipObservations(validRelationships
                .Where(relationship => !(relationship.Confidence < _options.MinConfidenceThreshold)).ToArray(),
                sourceMessageIds, AgentMemory.Core.Services.SharedScopes.WriteOwner(scope))
            : Array.Empty<IdentityRelationshipObservation>();

        if (_identity?.Enabled != true && _entityResolver is IExtractionEntityResolver batchResolver)
        {
            var resolvable = rawEntities
                .Where(entity =>
                    entity.Confidence >= _options.MinConfidenceThreshold &&
                    EntityValidator.IsValid(entity, _options.Validation))
                .ToArray();
            await batchResolver.PrepareCandidatesAsync(
                    resolvable.Select(entity => entity.Type).ToArray(), scope, cancellationToken)
                .ConfigureAwait(false);
            // After the candidates: which names need a vector depends on what the string matchers
            // can already resolve against them.
            await batchResolver.PrepareNameEmbeddingsAsync(resolvable, scope, cancellationToken)
                .ConfigureAwait(false);
        }

        // 2. Filter + validate + resolve entities; build name→Entity map for relationship resolution.
        // Spanned separately from extraction: resolution is a SEQUENTIAL per-entity loop, so unlike the
        // concurrent extractor categories above its cost grows linearly with entity count.
        using var resolutionActivity = AgentMemoryDiagnostics.Source.StartActivity("memory.extract.resolution");
        resolutionActivity?.SetTag("memory.extract.candidate_entities", rawEntities.Count);
        resolutionActivity?.SetTag("memory.extract.source_messages", sourceMessageIds.Count);

        // LINK-FACT-ENDS (IdentityResolutionOptions.DecideStoredFactEnds, opt-in): a fact end naming one live stored entity
        // the writer was not shown becomes a gated implied mention the reader decides; none when the option is off. The
        // result's RawEntities stay what the extraction returned.
        var toResolve = rawEntities;
        if (localDeclaration is null && _identity?.Enabled == true &&
            messages.Count == 1 && messages[0].Content is { Length: > 0 } turnText)
        {
            var factEnds = await _identity.StoredFactEndsAsync(validFacts, rawEntities, turnText, scope, cancellationToken).ConfigureAwait(false);
            if (factEnds.Count > 0) toResolve = [.. rawEntities, .. factEnds];
        }

        // R9-RECORD (LlmExtractionOptions.MemoryWriterUnresolvedMentions, opt-in): the names the writer listed, for identity's
        // unresolved-mention records; null when the writer listed none, which leaves everything below as it was. The names
        // stand in the turn's one user message, the writer's last message.
        var listedMentions = (written?.Result ?? preExtracted)?.ListedMentions is { } listed && _identity?.Enabled == true &&
            messages.Where(m => string.Equals(m.Role, "user", StringComparison.OrdinalIgnoreCase)).ToList() is [{ Content.Length: > 0 } said] &&
            AgentMemory.Core.Services.SharedScopes.WriteOwner(scope) is not null && _identity.KeepsUnresolvedMentions
            ? (Listed: listed, Said: said) : ((IReadOnlyList<ListedMention> Listed, Message Said)?)null;
        var refusedReferences = listedMentions is null ? null : new List<IdentityIngestion.RefusedReference>();
        var keptReferences = listedMentions is null ? null : new HashSet<string>(StringComparer.Ordinal);
        var identityPlans = new List<IdentityDecisionWrite>();
        var identityBudget = _identity?.Enabled == true ? _identity.CreateAdjudicationBudget() : null;
        var identityOccurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        // Only the writer's exact implied full-name reference can use the
        // speaker's own correction lead. An arbitrary report stays uncertain.
        bool namedCorrection = _identity is { Enabled: true, CheckNamedCorrections: true } &&
            _identity.CheckRevisions(_options) && scope is { OwnerId.Length: > 0, IncludeShared: false } &&
            written is { Outcomes.Count: 0, Result: { ConfirmedFactIds.Count: 0, ConfirmedPreferenceIds.Count: 0,
                Relationships.Count: 0, Preferences.Count: 0,
                Outcomes: [] or [{ Kind: MemoryItemKind.Entity, RetainedRepeatedName: true }] } } &&
            window.Targets is [{ Role: "user", Content: { } namedText, ToolCallIds.Count: 0 }] &&
            toResolve.Count == 2 && rawFacts is [var op] && validFacts is [var keptAction] && keptAction == op &&
            WriterRevision.IsNamedCorrection(namedText, rawEntities, op);
        bool relativeClause = _identity is { Enabled: true, CheckRelativeClauses: true } &&
            scope is { OwnerId.Length: > 0, IncludeShared: false } &&
            written is { Outcomes.Count: 0, Result: { ConfirmedFactIds.Count: 0, ConfirmedPreferenceIds.Count: 0,
                Relationships.Count: 0, Preferences.Count: 0,
                Outcomes: [] or [{ Kind: MemoryItemKind.Entity, RetainedRepeatedName: true }] } } &&
            window.Targets is [{ Role: "user", Content: { } sentence, ToolCallIds.Count: 0 }] &&
            rawFacts is [var action] && validFacts is [var singleActivity] && action == singleActivity &&
            PersonQualifier.PlainActivity(action, sentence) &&
            PersonQualifier.RelativeClause(sentence, action.Subject, action.Predicate, action.Object) is not null;
        bool namedPair = relativeClause && toResolve.Count == 2 &&
            rawEntities is [{ Reference: null }, { Reference: { Implied: true, FullName: true } }];
        var resolvedEntityMap = new Dictionary<string, Entity>(StringComparer.OrdinalIgnoreCase);
        foreach (var extracted in toResolve)
        {
            // Confidence-threshold filtering is routine, expected pipeline behavior, not a failure or a
            // meaningful skip -- deliberately NOT recorded as an outcome (#101 acceptance: "important
            // skips", not every filtered candidate).
            if (extracted.Confidence < _options.MinConfidenceThreshold)
            {
                _logger.LogDebug(
                    "Skipping entity '{Name}' — confidence {Confidence} below threshold {Threshold}.",
                    extracted.Name, extracted.Confidence, _options.MinConfidenceThreshold);
                continue;
            }

            if (!EntityValidator.IsValid(extracted, _options.Validation) && !KeepsCalendarValue(extracted))
            {
                _logger.LogWarning("Skipping entity '{Name}' — failed validation.", extracted.Name);
                outcomes.Add(new IngestionItemOutcome
                {
                    Kind = MemoryItemKind.Entity,
                    Stage = IngestionStage.Validation,
                    Status = IngestionItemStatus.Skipped,
                    SourceKey = extracted.Name,
                    ErrorCode = MemoryErrorCodes.EntityValidationFailed,
                    ErrorMessage = "Entity candidate failed validation rules.",
                });
                continue;
            }

            try
            {
                // The extraction pipeline always hands this resolved entity to PersistenceStage. When
                // that stage owns a coalesced transaction, an eager resolver upsert would write the
                // same entity twice and sit outside the logical commit boundary. Direct resolver callers
                // retain their historical persist-on-resolve behavior through ResolveEntityAsync.
                if (_identity?.Enabled == true)
                {
                    if (identityPlans.Count >= _identity.MaxMentions)
                        throw new InvalidOperationException("Identity ingestion exceeds MaxMentionsPerIngestion.");
                    var plan = await _identity.PlanAsync(extracted, window, scope, cancellationToken, identityBudget, validFacts,
                        revisions: _identity.CheckRevisions(_options) && _identity.CheckDeclarations &&
                            scope is { OwnerId.Length: > 0, IncludeShared: false } &&
                            written is { Outcomes.Count: 0, Result: { ConfirmedFactIds.Count: 0,
                                ConfirmedPreferenceIds.Count: 0, Relationships.Count: 0, Preferences.Count: 0 } } &&
                            rawFacts.Count == 1 && rawEntities.Count == 1 && toResolve.Count == 1,
                        namedCorrection: namedCorrection, relativeClause: namedPair,
                        allowContrast: _options.RequireExplicitSubjectCorrections)
                        .ConfigureAwait(false);
                    // ER-BIND-REMENTIONS: the writer did not state an implied reference, so one its checks refuse is no
                    // mention of its own: no decision and no proposal, and the turn's facts stay as they were.
                    if (extracted.Reference is { Implied: true } && plan.Decision.Status != IdentityDecisionKind.Confirmed)
                    {
                        // ER-YARD-TRACE: counted, so the implied references identity refused leave a number in the run's trace.
                        SpanCounts.Add(resolutionActivity, "identity.implied_reference_refused");
                        // LINK-SLICE: and why, by the last check's code (gated_different, gated_not_candidate,
                        // writer_reference_ambiguous, ...): a dropped reference leaves no decision to read it from.
                        var why = plan.Decision.Diagnostics.LastOrDefault(code => code.StartsWith("gated_", StringComparison.Ordinal) ||
                            code.StartsWith("writer_reference_", StringComparison.Ordinal) && code != "writer_reference_implied" &&
                            code != "writer_reference_full_name");
                        if (why is not null)
                            SpanCounts.Add(resolutionActivity, "identity.refused." + why);
                        // R9-RECORD: kept, with its code, only for its unresolved-mention record; nothing else reads it.
                        refusedReferences?.Add(new(extracted, why ?? plan.Decision.Diagnostics.LastOrDefault() ?? "implied_refused"));
                        continue;
                    }
                    var baseKey = plan.Decision.ObservationKey;
                    var occurrence = identityOccurrences.GetValueOrDefault(baseKey);
                    identityOccurrences[baseKey] = occurrence + 1;
                    if (occurrence > 0) plan = IdentityIngestion.WithOccurrence(plan, occurrence);
                    identityPlans.Add(plan);
                    if (extracted.Reference is { } kept) keptReferences?.Add(kept.EntityId);
                    continue;
                }
                var deferPersistence = failFast || _options.UseCoalescedPersistenceTransactions;
                var entity = deferPersistence && _entityResolver is IExtractionEntityResolver deferredResolver
                    ? await deferredResolver.ResolveForPersistenceAsync(
                        extracted, sourceMessageIds, scope, cancellationToken).ConfigureAwait(false)
                    : await _entityResolver.ResolveEntityAsync(
                        extracted, sourceMessageIds, scope, cancellationToken).ConfigureAwait(false);
                resolvedEntityMap[extracted.Name] = entity;
                _logger.LogDebug("Resolved entity '{Name}' (id={Id}).", entity.Name, entity.EntityId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw; // Honor caller cancellation — do not mask it as a per-entity resolution error.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error resolving entity '{Name}'.", extracted.Name);
                outcomes.Add(new IngestionItemOutcome
                {
                    Kind = MemoryItemKind.Entity,
                    Stage = IngestionStage.Resolution,
                    Status = IngestionItemStatus.Failed,
                    SourceKey = extracted.Name,
                    ErrorCode = MemoryErrorCodes.EntityResolutionFailed,
                    ErrorMessage = ex.Message,
                    Retryable = true,
                });

                if (failFast)
                {
                    throw new MemoryIngestionException(
                        $"Ingestion failed fast: entity resolution failed for '{extracted.Name}'.", outcomes, ex);
                }
            }
        }

        IdentityDecisionWrite? quotedHolder = null;
        if (_identity is { Enabled: true, ObserveQuotedRoleHolders: true, MaxMentions: >= 2 } &&
            scope is { OwnerId: not null, IncludeShared: false } && written is { } output &&
            output.Outcomes.Count == 0 && output.Result.Outcomes.Count == 0 && output.Result.Relationships.Count == 0 &&
            messages is [{ Role: "user", Content: { } statement }] && rawFacts.Count == validFacts.Count &&
            identityPlans is [var origin] && _identity.AcceptsRoleSource(origin.Decision.Status) &&
            QuotedRoleHolder.Find(statement, validFacts, toResolve, _options.MinConfidenceThreshold, origin) is { } holder &&
            EntityValidator.IsValid(holder, _options.Validation))
        {
            try
            {
                var proposal = await _identity.PlanAsync(holder, window, scope, cancellationToken,
                    new IdentityAdjudicationBudget(0)).ConfigureAwait(false);
                if (proposal.Decision.Status == IdentityDecisionKind.New &&
                    !proposal.Decision.Diagnostics.Contains("exact_lookup_incomplete") &&
                    !proposal.Decision.Diagnostics.Contains("identity_sources_omitted_budget"))
                    quotedHolder = proposal;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Skipped optional role holder after candidate lookup failed.");
            }
        }

        FamilyIntroduction? introduction = null;
        if (quotedHolder is null && _identity is { Enabled: true, ObserveFamilyIntroductions: true } &&
            typesToExtract.HasFlag(ExtractionTypes.Entities | ExtractionTypes.Facts) &&
            scope is { OwnerId.Length: > 0, IncludeShared: false } && written is { } familyOutput &&
            familyOutput.Outcomes.Count == 0 && familyOutput.Result.Outcomes.Count == 0 &&
            familyOutput.Result.Relationships.Count == 0 &&
            familyOutput.Result.Preferences.Count == 0 && familyOutput.Result.ConfirmedFactIds.Count == 0 &&
            familyOutput.Result.ConfirmedPreferenceIds.Count == 0 && rawFacts.Count == validFacts.Count &&
            rawEntities.Count == toResolve.Count && identityPlans.Count == rawEntities.Count &&
            identityPlans.All(plan => plan.Decision.Status == IdentityDecisionKind.New) &&
            messages is [{ Role: "user", Content: { } description }] &&
            _identity.FindIntroduction(description, validFacts, rawEntities, _options.MinConfidenceThreshold) is { } candidate)
        {
            if (new[] { candidate.Role.Subject, candidate.Role.Object }.All(name =>
                EntityValidator.IsValid(new() { Name = name, Type = "PERSON" }, _options.Validation)))
            {
                try
                {
                    introduction = await _identity.PlanIntroductionAsync(candidate, identityPlans, window, scope, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Skipped optional family introduction after candidate lookup failed.");
                }
            }
        }

        if (_identity?.Enabled == true)
            foreach (var group in identityPlans.DistinctBy(plan => plan.Decision.ObservationKey)
                .GroupBy(plan => MemoryTripleCanonicalizer.CanonicalValue(plan.Decision.Observation.Name), StringComparer.Ordinal))
                if (group.Count() == 1)
                    resolvedEntityMap.Add(group.Single().Decision.Observation.Name, group.Single().Decision.Observation);

        // R9-RECORD: the turn's unresolved-mention records, once every decision is planned; they change none of them. A failed
        // read loses the records only, never the turn.
        IReadOnlyList<UnresolvedMention> unresolvedMentions = [];
        if (listedMentions is { } turn)
        {
            try
            {
                unresolvedMentions = await _identity!.UnresolvedAsync(refusedReferences!, turn.Listed, identityPlans, keptReferences!,
                    turn.Said, scope, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Unresolved-mention records could not be read; the turn is written without them.");
                SpanCounts.Add(resolutionActivity, "identity.unresolved_mention.failed");
            }
            // READ-RECORDS (IdentityResolutionOptions.ReadUnresolvedMentions, opt-in): each scanned record is read by the gated
            // reader against its first candidate. Only a confirmation becomes the turn's decision and drops the record; anything
            // else keeps the record as it was. A failed read keeps the records still unread.
            if (unresolvedMentions.Count > 0 && _identity!.ReadsUnresolvedMentions &&
                AgentMemory.Core.Services.SharedScopes.WriteOwner(scope) is { Length: > 0 } recordOwner)
            {
                var remaining = new List<UnresolvedMention>(unresolvedMentions.Count);
                for (var index = 0; index < unresolvedMentions.Count; index++)
                {
                    var record = unresolvedMentions[index];
                    try
                    {
                        var reference = identityPlans.Count < _identity.MaxMentions
                            ? await _identity.RecordReferenceAsync(record, recordOwner, cancellationToken).ConfigureAwait(false) : null;
                        if (reference is null) { remaining.Add(record); continue; }
                        var plan = await _identity.PlanAsync(reference, window, scope, cancellationToken, identityBudget, validFacts,
                            readerOnly: true).ConfigureAwait(false);
                        // Only the reader's own "same" confirms a scanned name; a rule's confirmation alone keeps the record.
                        if (plan.Decision.Status != IdentityDecisionKind.Confirmed ||
                            !plan.Decision.Diagnostics.Contains("gated_same", StringComparer.Ordinal))
                        {
                            SpanCounts.Add(resolutionActivity, "identity.unresolved_mention.read_kept");
                            remaining.Add(record);
                            continue;
                        }
                        SpanCounts.Add(resolutionActivity, "identity.unresolved_mention.read_same");
                        var baseKey = plan.Decision.ObservationKey;
                        var occurrence = identityOccurrences.GetValueOrDefault(baseKey);
                        identityOccurrences[baseKey] = occurrence + 1;
                        if (occurrence > 0) plan = IdentityIngestion.WithOccurrence(plan, occurrence);
                        identityPlans.Add(plan);
                        keptReferences?.Add(reference.Reference!.EntityId);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "An unresolved-mention record could not be read; it and the rest stay records.");
                        SpanCounts.Add(resolutionActivity, "identity.unresolved_mention.read_failed");
                        remaining.AddRange(unresolvedMentions.Skip(index));
                        break;
                    }
                }
                unresolvedMentions = remaining;
            }
        }

        // 3. Confidence-filter facts.
        var filteredFacts = validFacts
            .Where(f =>
            {
                if (f.Confidence >= _options.MinConfidenceThreshold) return true;
                _logger.LogDebug(
                    "Skipping fact '{S} {P} {O}' — confidence {C} below threshold.",
                    f.Subject, f.Predicate, f.Object, f.Confidence);
                return false;
            })
            .ToList();

        // A distinction in a quoted fact can outlive the fact itself. Keep it
        // separately until the user turn and the original person are rechecked.
        IdentityDecisionWrite? distinctPerson = null;
        if (_identity is { Enabled: true, RetainDistinctPersonMentions: true } &&
            identityPlans.Count < _identity.MaxMentions && quotedHolder is null && introduction is null &&
            scope is { OwnerId: { Length: > 0 } owner, IncludeShared: false } &&
            written is { } turnOutput && turnOutput.Outcomes.Count == 0 &&
            turnOutput.Result.Outcomes.Count == 0 && turnOutput.Result.Relationships.Count == 0 &&
            messages is [{ Role: "user", Content: { } wording }] &&
            IdentityIngestion.FindDistinctPerson(wording, filteredFacts, identityPlans) is { } distinct &&
            EntityValidator.IsValid(distinct, _options.Validation))
        {
            try
            {
                var proposal = await _identity.PlanAsync(distinct, window, scope, cancellationToken,
                    new IdentityAdjudicationBudget(0)).ConfigureAwait(false);
                if (IdentityIngestion.IsDistinctProposal(proposal, distinct.Name, owner))
                    distinctPerson = proposal;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Skipped optional namesake observation after candidate lookup failed.");
            }
        }

        // 4. Confidence-filter preferences.
        var filteredPrefs = validPreferences
            .Where(p =>
            {
                if (p.Confidence >= _options.MinConfidenceThreshold) return true;
                _logger.LogDebug(
                    "Skipping preference '{T}' — confidence {C} below threshold.",
                    p.PreferenceText, p.Confidence);
                return false;
            })
            .ToList();

        // 5. Confidence-filter relationships AND verify both endpoints are resolved.
        var filteredRels = _identity?.Enabled == true
            ? identityRelationships.Select(observation => observation.Observation).ToList()
            : new List<ExtractedRelationship>();
        foreach (var extracted in _identity?.Enabled == true ? Array.Empty<ExtractedRelationship>() : validRelationships)
        {
            if (extracted.Confidence < _options.MinConfidenceThreshold)
            {
                _logger.LogDebug(
                    "Skipping relationship '{Src}->{Tgt}' — confidence {C} below threshold.",
                    extracted.SourceEntity, extracted.TargetEntity, extracted.Confidence);
                continue;
            }

            // I-7: an endpoint that is the user ("user -WORKS_AT-> Fabrikam") is not an extracted entity; with
            // ResolveUserToName, persistence maps it to the user's person entity, so it is not dropped here.
            bool IsUserEndpoint(string endpoint, bool source) =>
                _identity?.Enabled != true && _options.ResolveUserToName && MemoryUserNames.MeansUserEndpoint(endpoint, source);

            // 40.91. An endpoint this extraction did not see may be someone the owner's memory already holds (met in an
            // earlier message): with an owner, persistence resolves it against the owner's stored entities, and skips it
            // there, with this same outcome, when none is found. Without an owner there is nothing to look in.
            bool Deferred(string endpoint) => _identity?.Enabled != true && scope?.OwnerId is not null && !string.IsNullOrWhiteSpace(endpoint);

            if (!resolvedEntityMap.ContainsKey(extracted.SourceEntity) && !IsUserEndpoint(extracted.SourceEntity, source: true)
                && !Deferred(extracted.SourceEntity))
            {
                _logger.LogWarning(
                    "Skipping relationship — source entity '{Source}' not resolved.",
                    extracted.SourceEntity);
                outcomes.Add(new IngestionItemOutcome
                {
                    Kind = MemoryItemKind.Relationship,
                    Stage = IngestionStage.Resolution,
                    Status = IngestionItemStatus.Skipped,
                    SourceKey = $"{extracted.SourceEntity}->{extracted.TargetEntity}",
                    ErrorCode = MemoryErrorCodes.RelationshipEndpointUnresolved,
                    ErrorMessage = $"Source entity '{extracted.SourceEntity}' was not resolved.",
                });
                continue;
            }

            if (!resolvedEntityMap.ContainsKey(extracted.TargetEntity) && !IsUserEndpoint(extracted.TargetEntity, source: false)
                && !Deferred(extracted.TargetEntity))
            {
                _logger.LogWarning(
                    "Skipping relationship — target entity '{Target}' not resolved.",
                    extracted.TargetEntity);
                outcomes.Add(new IngestionItemOutcome
                {
                    Kind = MemoryItemKind.Relationship,
                    Stage = IngestionStage.Resolution,
                    Status = IngestionItemStatus.Skipped,
                    SourceKey = $"{extracted.SourceEntity}->{extracted.TargetEntity}",
                    ErrorCode = MemoryErrorCodes.RelationshipEndpointUnresolved,
                    ErrorMessage = $"Target entity '{extracted.TargetEntity}' was not resolved.",
                });
                continue;
            }

            filteredRels.Add(extracted);
        }

        _logger.LogDebug(
            "ExtractionStage complete: {E} resolved entities, {F} facts, {P} preferences, {R} relationships.",
            resolvedEntityMap.Count, filteredFacts.Count, filteredPrefs.Count, filteredRels.Count);

        return new ExtractionStageResult
        {
            RawEntities = rawEntities,
            RelativeClause = relativeClause,
            RawFacts = rawFacts,
            RawPreferences = rawPreferences,
            RawRelationships = rawRelationships,
            ResolvedEntityMap = resolvedEntityMap,
            IdentityPlans = identityPlans,
            NamedRoleCorrection = namedCorrection,
            QuotedHolder = quotedHolder,
            FamilyIntroduction = introduction,
            LocalDeclaration = localDeclaration,
            DistinctPerson = distinctPerson,
            IdentityRelationships = _identity?.Enabled == true
                ? IdentityIngestion.WithRelationshipEndpoints(identityRelationships, identityPlans) : [],
            IdentityIncludeSharedSources = _identity?.Enabled == true && scope?.IncludeShared == true,
            UnresolvedMentions = unresolvedMentions,
            FilteredFacts = filteredFacts.AsReadOnly(),
            FilteredPreferences = filteredPrefs.AsReadOnly(),
            FilteredRelationships = filteredRels.AsReadOnly(),
            SourceMessageIds = sourceMessageIds,
            SourceText = string.Join(" ", messages.Select(m => m.Content).Where(c => !string.IsNullOrWhiteSpace(c))),
            SourceSaidAtUtc = messages.Select(m => m.TimestampUtc).Where(t => t != default).Select(t => (DateTimeOffset?)t).Max(),
            MergeStrategy = strategy,
            EntityExtractorCount = _entityExtractors.Count,
            FactExtractorCount = _factExtractors.Count,
            PreferenceExtractorCount = _preferenceExtractors.Count,
            RelationshipExtractorCount = _relationshipExtractors.Count,
            WrittenByWriter = writer is not null,
            PairedReplacements = written?.Result.PairedReplacements ?? [],
            Path = typesToExtract == ExtractionTypes.None ? ExtractionPath.Skipped
                : preExtracted is not null ? ExtractionPath.PreExtracted
                : writerFallback is not null ? ExtractionPath.WriterFallback
                : writer is not null ? ExtractionPath.Writer : ExtractionPath.Extractors,
            CheckFamilyConfirmations = checkConfirmations,
            ConfirmedFactIds = writer is not null && written is { } confirmed ? confirmed.Result.ConfirmedFactIds : [],
            ConfirmedPreferenceIds = writer is not null && written is { } confirmedToo ? confirmedToo.Result.ConfirmedPreferenceIds : [],
            WriterFallbackReason = writerFallback,
            Outcomes = outcomes
        };
    }

    // ── Multi-extractor runner (ported from MultiExtractorPipeline) ──

    /// <summary>
    /// TT-05/TT-06: the items that pass <paramref name="check"/>; each that does not is skipped with a Validation outcome
    /// (its source key shortened, since an oversized field is the usual reason).
    /// </summary>
    private IReadOnlyList<T> Validated<T>(IReadOnlyList<T> items, Func<T, string?> check, MemoryItemKind kind,
        Func<T, string?> sourceKey, string errorCode, List<IngestionItemOutcome> outcomes)
    {
        List<T>? kept = null;
        for (var i = 0; i < items.Count; i++)
        {
            var reason = check(items[i]);
            if (reason is null)
            {
                kept?.Add(items[i]);
                continue;
            }
            kept ??= [.. items.Take(i)];
            var key = sourceKey(items[i]) ?? string.Empty;
            if (key.Length > MaxValidationSourceKeyLength) key = key[..MaxValidationSourceKeyLength] + "…";
            _logger.LogWarning("Skipping extracted {Kind} '{Key}' — {Reason}", kind, key, reason);
            outcomes.Add(new IngestionItemOutcome
            {
                Kind = kind,
                Stage = IngestionStage.Validation,
                Status = IngestionItemStatus.Skipped,
                SourceKey = key,
                ErrorCode = errorCode,
                ErrorMessage = reason,
            });
        }
        return kept is null ? items : kept.AsReadOnly();
    }

    /// <summary>How much of a skipped item's text its Validation outcome carries.</summary>
    private const int MaxValidationSourceKeyLength = 120;

    /// <summary>
    /// RVW-REST-WRITER (writer-2): an extractor built on <see cref="ExtractorBase{T}"/> is run without its own containment, so
    /// a failure reaches <see cref="ExtractSafeAsync"/> (a Failed outcome; FailFast stops) instead of reading as an empty
    /// success. Any other extractor runs as it always did.
    /// </summary>
    private static Task<IReadOnlyList<T>> Uncontained<T>(object extractor, ExtractionWindow window, Func<Task<IReadOnlyList<T>>> otherwise,
        CancellationToken cancellationToken) =>
        extractor is ExtractorBase<T> based ? based.ExtractUncontainedAsync(window, cancellationToken) : otherwise();

    private static Task<(IReadOnlyList<T> Items, IReadOnlyList<IngestionItemOutcome> Outcomes)> EmptyRun<T>() where T : class =>
        Task.FromResult<(IReadOnlyList<T>, IReadOnlyList<IngestionItemOutcome>)>(
            (Array.Empty<T>(), Array.Empty<IngestionItemOutcome>()));

    private static Task<(IReadOnlyList<T> Items, IReadOnlyList<IngestionItemOutcome> Outcomes)> CompletedRun<T>(
        IReadOnlyList<T> items) where T : class =>
        Task.FromResult((items, (IReadOnlyList<IngestionItemOutcome>)Array.Empty<IngestionItemOutcome>()));

    private async Task<(UnifiedExtractionResult Result, IReadOnlyList<IngestionItemOutcome> Outcomes)> ExtractUnifiedSafeAsync(
        IUnifiedMemoryExtractor extractor,
        ExtractionWindow window,
        ExtractionTypes typesToExtract,
        CancellationToken cancellationToken)
    {
        try
        {
            // Without context, the ORIGINAL call. Not a shortcut: it keeps the off state identical at
            // the call itself rather than only in the rendered transcript, so an extractor that never
            // implemented the window overload -- including any third party's -- takes the exact path
            // it always did.
            return (await (window.HasContext
                        ? extractor.ExtractWithContextAsync(window, cancellationToken)
                        : extractor.ExtractAsync(window.Targets, cancellationToken)).ConfigureAwait(false),
                Array.Empty<IngestionItemOutcome>());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unified memory extraction threw — continuing with empty results.");
            var outcomes = new List<IngestionItemOutcome>(4);
            AddUnifiedFailure(outcomes, typesToExtract, ExtractionTypes.Entities,
                MemoryItemKind.Entity, "entity", MemoryErrorCodes.EntityExtractionFailed, ex);
            AddUnifiedFailure(outcomes, typesToExtract, ExtractionTypes.Facts,
                MemoryItemKind.Fact, "fact", MemoryErrorCodes.FactExtractionFailed, ex);
            AddUnifiedFailure(outcomes, typesToExtract, ExtractionTypes.Preferences,
                MemoryItemKind.Preference, "preference", MemoryErrorCodes.PreferenceExtractionFailed, ex);
            AddUnifiedFailure(outcomes, typesToExtract, ExtractionTypes.Relationships,
                MemoryItemKind.Relationship, "relationship", MemoryErrorCodes.RelationshipExtractionFailed, ex);
            return (new UnifiedExtractionResult(), outcomes);
        }
    }

    /// <summary>
    /// Evidence-based identity compares complete calendar values ("2026-12-12" is "12 December 2026"); the numeric-only
    /// name filter would drop the ISO spelling of an explicitly temporal entity before that comparison (ILCS DATE-01..03,
    /// native). Only with identity enabled; off, validation is unchanged.
    /// </summary>
    private bool KeepsCalendarValue(ExtractedEntity extracted) => _identity?.Enabled == true &&
        CalendarValues.IsExplicitTemporalType(extracted.Type) &&
        CalendarValues.TryRead(extracted.Name, extracted.Type, out var value) && value?.IsComplete == true;

    /// <summary>
    /// The writer's call, failing as the unified extractor's does: a writer that throws stores nothing for the turn and
    /// records why, never a half-written turn.
    /// </summary>
    private async Task<(UnifiedExtractionResult Result, IReadOnlyList<IngestionItemOutcome> Outcomes)> WriteSafeAsync(
        IMemoryWriter writer,
        ExtractionWindow window,
        MemoryScope? scope,
        ExtractionTypes typesToExtract,
        CancellationToken cancellationToken)
    {
        try
        {
            // Outcomes here mean the writer failed (the caller may fall back); what a working writer could not keep travels
            // in the result's own Outcomes and is reported with the turn's other outcomes.
            var request = new MemoryWriteRequest(window, scope)
            {
                TrackPairedReplacements = _options.RequireSameSubjectForWriterReplacements &&
                    _options.RequireExplicitSubjectCorrections && _options.BitemporalChanges
            };
            return (await writer.WriteAsync(request, cancellationToken).ConfigureAwait(false),
                Array.Empty<IngestionItemOutcome>());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The memory writer threw; nothing is stored for this turn.");
            var outcomes = new List<IngestionItemOutcome>(4);
            AddUnifiedFailure(outcomes, typesToExtract, ExtractionTypes.Entities,
                MemoryItemKind.Entity, "entity", MemoryErrorCodes.EntityExtractionFailed, ex);
            AddUnifiedFailure(outcomes, typesToExtract, ExtractionTypes.Facts,
                MemoryItemKind.Fact, "fact", MemoryErrorCodes.FactExtractionFailed, ex);
            AddUnifiedFailure(outcomes, typesToExtract, ExtractionTypes.Preferences,
                MemoryItemKind.Preference, "preference", MemoryErrorCodes.PreferenceExtractionFailed, ex);
            AddUnifiedFailure(outcomes, typesToExtract, ExtractionTypes.Relationships,
                MemoryItemKind.Relationship, "relationship", MemoryErrorCodes.RelationshipExtractionFailed, ex);
            return (new UnifiedExtractionResult(), outcomes);
        }
    }

    private static void AddUnifiedFailure(
        ICollection<IngestionItemOutcome> outcomes,
        ExtractionTypes typesToExtract,
        ExtractionTypes requiredType,
        MemoryItemKind kind,
        string sourceKey,
        string errorCode,
        Exception exception)
    {
        if (!typesToExtract.HasFlag(requiredType))
            return;

        outcomes.Add(new IngestionItemOutcome
        {
            Kind = kind,
            Stage = IngestionStage.Extraction,
            Status = IngestionItemStatus.Failed,
            SourceKey = $"unified:{sourceKey}",
            ErrorCode = errorCode,
            ErrorMessage = exception.Message,
            Retryable = true,
        });
    }

    private async Task<(IReadOnlyList<T> Items, IReadOnlyList<IngestionItemOutcome> Outcomes)> RunExtractorsAsync<TExtractor, T>(
        IReadOnlyList<TExtractor> extractors,
        Func<TExtractor, Task<IReadOnlyList<T>>> extractFn,
        MergeStrategyType strategyType,
        Func<MergeStrategyType, IMergeStrategy<T>> strategyFactory,
        string extractorTypeName,
        MemoryItemKind kind,
        string failureErrorCode,
        CancellationToken cancellationToken) where T : class
    {
        if (extractors.Count == 0)
            return (Array.Empty<T>(), Array.Empty<IngestionItemOutcome>());

        // One span per extractor category. The four categories run concurrently, so these overlap —
        // which is exactly what makes them worth separating: without per-category attribution the only
        // observable is the slowest of the four, and there is no way to see that each is a separate
        // model completion carrying its own copy of the turn.
        using var activity = AgentMemoryDiagnostics.Source.StartActivity($"memory.extract.{extractorTypeName}");
        activity?.SetTag("memory.extract.extractor_count", extractors.Count);

        if (extractors.Count == 1)
            return await ExtractSafeAsync(() => extractFn(extractors[0]), extractorTypeName, kind, failureErrorCode, cancellationToken)
                .ConfigureAwait(false);

        var tasks = extractors
            .Select(e => ExtractSafeAsync(() => extractFn(e), extractorTypeName, kind, failureErrorCode, cancellationToken))
            .ToList();
        await Task.WhenAll(tasks).ConfigureAwait(false);

        var allResults = new List<IReadOnlyList<T>>(tasks.Count);
        var allOutcomes = new List<IngestionItemOutcome>();
        foreach (var task in tasks)
        {
            var (items, outcomes) = await task.ConfigureAwait(false);
            allResults.Add(items);
            allOutcomes.AddRange(outcomes);
        }

        var mergeStrategy = strategyFactory(strategyType);
        var merged = mergeStrategy.Merge(allResults);

        _logger.LogDebug(
            "Merged {Count} {Type} extractor results ({Strategy}): {Result} items.",
            allResults.Count, extractorTypeName, strategyType, merged.Count);

        return (merged, allOutcomes);
    }

    private async Task<(IReadOnlyList<T> Items, IReadOnlyList<IngestionItemOutcome> Outcomes)> ExtractSafeAsync<T>(
        Func<Task<IReadOnlyList<T>>> extractor,
        string extractorTypeName,
        MemoryItemKind kind,
        string failureErrorCode,
        CancellationToken cancellationToken)
    {
        try
        {
            var items = await extractor().ConfigureAwait(false);
            return (items, Array.Empty<IngestionItemOutcome>());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw; // Honor caller cancellation — do not mask it as an empty result.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Extractor for {ExtractorType} threw — continuing with empty list.",
                extractorTypeName);
            var outcome = new IngestionItemOutcome
            {
                Kind = kind,
                Stage = IngestionStage.Extraction,
                Status = IngestionItemStatus.Failed,
                SourceKey = extractorTypeName,
                ErrorCode = failureErrorCode,
                ErrorMessage = ex.Message,
                Retryable = true,
            };
            return (Array.Empty<T>(), new[] { outcome });
        }
    }
}
