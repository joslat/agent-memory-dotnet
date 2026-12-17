using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;

namespace AgentMemory.Core.Services;

/// <summary>
/// Orchestrates the two-stage extraction pipeline: <see cref="IExtractionStage"/> (run extractors,
/// merge, filter, validate, resolve) followed by <see cref="IPersistenceStage"/> (embed, upsert,
/// wire provenance).  Implements the public <see cref="IMemoryExtractionPipeline"/> interface.
/// </summary>
internal sealed partial class MemoryExtractionPipeline : IMemoryExtractionPipeline
{
    private readonly IExtractionStage _extractionStage;
    private readonly IPersistenceStage _persistenceStage;
    private readonly ILogger<MemoryExtractionPipeline> _logger;
    private readonly IMemoryIsolationPolicy _isolationPolicy;
    private readonly ExtractionOptions _options;
    private readonly OwnedConversationReader? _ownedTurns;

    internal bool ReadsOwnedTurn(ExtractionRequest request) =>
        _ownedTurns is not null && request.InputMode == ExtractionInputMode.ConversationTurn;
    private readonly IReadOnlyList<IMultiSessionUnifiedMemoryExtractor> _multiSessionExtractors;
    // Nullable so a host that builds this pipeline by hand -- or a container assembled before 30.6 --
    // keeps working. The accountant is an enrichment; its absence must degrade to "no aggregates", not
    // to a failed ingestion.
    private readonly Extraction.Derivation.IDerivedMemoryAccountant? _accountant;

    // Internal ctor: the stage interfaces are internal to Core, so this type is activated by an
    // explicit factory in AddAgentMemoryCore (the default DI activator only selects public ctors).
    internal MemoryExtractionPipeline(
        IExtractionStage extractionStage,
        IPersistenceStage persistenceStage,
        ILogger<MemoryExtractionPipeline> logger,
        IMemoryIsolationPolicy isolationPolicy,
        IOptions<ExtractionOptions>? extractionOptions = null,
        IEnumerable<IMultiSessionUnifiedMemoryExtractor>? multiSessionExtractors = null,
        Extraction.Derivation.IDerivedMemoryAccountant? accountant = null,
        OwnedConversationReader? ownedTurns = null)
    {
        _extractionStage = extractionStage;
        _persistenceStage = persistenceStage;
        _logger = logger;
        _isolationPolicy = isolationPolicy;
        _options = extractionOptions?.Value ?? new ExtractionOptions();
        _multiSessionExtractors = (multiSessionExtractors ?? [])
            .ToList().AsReadOnly();
        _accountant = accountant;
        _ownedTurns = ownedTurns;
    }

    /// <summary>
    /// Runs the session accountant over what this batch just persisted (30.6).
    /// </summary>
    /// <remarks>
    /// <para>
    /// After <c>PersistAsync</c>, never before: an aggregate has to be computed from facts that are
    /// actually in the graph, and computing it from staged candidates would produce a number describing
    /// a state that might never commit.
    /// </para>
    /// <para>
    /// Nothing about the outcome reaches <c>ExtractionResult</c>. The accountant is best-effort by
    /// design, and threading a "derived count" into the result would tempt a caller into treating it as
    /// part of the extraction contract — at which point a failure to compute an aggregate would start
    /// failing ingestions.
    /// </para>
    /// </remarks>
    private async Task AccountAsync(
        ExtractionStageResult staged, string? ownerId, CancellationToken cancellationToken)
    {
        if (_accountant is null || !_options.DerivedMemory.Enabled) return;

        try
        {
            await _accountant.AccountAsync(staged, ownerId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Derived-memory accounting failed; the batch's facts are stored.");
        }
    }

    /// <summary>G-15: the owner id of the shared-only scope (<see cref="SharedScopes"/>).</summary>
    internal const string SharedResolutionOwner = SharedScopes.SentinelOwner;

    /// <summary>
    /// Where a request reads its resolution candidates and whom its memories belong to. A tenant request: its
    /// owner, through the isolation policy. A shared one (G-15): shared rows only, and no owner, written on
    /// the administrative path strict isolation permits for it.
    /// </summary>
    private (MemoryScope? Scope, string? OwnerId) ResolveTarget(ExtractionRequest request, string operation)
    {
        if (!request.ShareWithEveryone)
        {
            var scope = _isolationPolicy.ResolveReadScope(explicitScope: null, request.UserId, operation, MemoryOperationAccess.Tenant);
            var owner = _isolationPolicy.ResolveWriteOwner(request.UserId, operation, MemoryOperationAccess.Tenant);
            // RVW-REST-IDENTITY (the review's identity-3): a write with no owner is shared, so, as G-15 has it for a
            // shared request and the evidence path's planner, it reads shared memory only. With the policy's Global
            // read it resolved into (and wrote aliases and sources onto) another owner's private entity, and its
            // supersession and deduplication saw every owner's facts.
            if (owner is null && scope.OwnerId is null)
                scope = _isolationPolicy.ResolveReadScope(SharedScopes.SharedOnly, null, operation, MemoryOperationAccess.Tenant);
            return (scope, owner);
        }
        ValidateShared(request);
        // Through the policy, so a custom IMemoryIsolationPolicy sees (and may refuse) the shared read too.
        return (_isolationPolicy.ResolveReadScope(SharedScopes.SharedOnly, null, operation, MemoryOperationAccess.Administrative),
            _isolationPolicy.ResolveWriteOwner(null, operation, MemoryOperationAccess.Administrative));
    }

    /// <summary>
    /// 36.3. Shared knowledge has no user, so nothing it states is the user's preference: a book's "Alice does not like
    /// raw eggs" extracted as a preference rendered, for every person, as their own taste. Its facts are kept; its
    /// preferences are not stored. Both extraction paths (single and batch) go through here.
    /// </summary>
    internal static ExtractionStageResult WithoutSharedPreferences(ExtractionRequest request, ExtractionStageResult staged)
    {
        if (!request.ShareWithEveryone || staged.FilteredPreferences.Count == 0) return staged;
        Activity.Current?.SetTag("memory.extract.shared_preferences_dropped", staged.FilteredPreferences.Count);
        return staged with { FilteredPreferences = Array.Empty<ExtractedPreference>() };
    }

    /// <summary>A shared request belongs to no one: a UserId contradicts it.</summary>
    private static void ValidateShared(ExtractionRequest request)
    {
        if (request.ShareWithEveryone && !string.IsNullOrEmpty(request.UserId))
            throw new ArgumentException(
                $"{nameof(ExtractionRequest.ShareWithEveryone)} stores memories that belong to no one; a {nameof(ExtractionRequest.UserId)} contradicts it.",
                nameof(request));
    }

    /// <inheritdoc/>
    public Task<ExtractionResult> ExtractAsync(
        ExtractionRequest request,
        CancellationToken cancellationToken = default) =>
        ExtractRequestAsync(request, resolvedTarget: null, cancellationToken);

    // Batch preflight resolves all targets before any provider or persistence work. Reuse those
    // exact decisions: a custom policy must not be called again after extraction has started.
    private async Task<ExtractionResult> ExtractRequestAsync(
        ExtractionRequest request,
        (MemoryScope? Scope, string? OwnerId)? resolvedTarget,
        CancellationToken cancellationToken = default)
    {
        ExtractionInputValidation.Validate(request);
        var sw = Stopwatch.StartNew();
        _logger.LogDebug(
            "Starting extraction for session {SessionId}, {MessageCount} messages.",
            request.SessionId, request.Messages.Count);

        // Owner-scope entity resolution (R1): the resolver's candidate set is confined to this owner's
        // own + shared entities, so an incoming entity can't resolve onto another owner's private entity.
        // Resolved through the central isolation policy (#100) so SingleTenant/WarnOnUnscoped/
        // StrictMultiTenant behave identically for extraction as for every other tenant operation.
        var (scope, ownerId) = resolvedTarget ?? ResolveTarget(request, nameof(ExtractAsync));
        OwnedTurnEvidence? evidence = null;
        if (ReadsOwnedTurn(request))
        {
            request = await _ownedTurns!.ReadAsync(request, scope, ownerId, cancellationToken).ConfigureAwait(false);
            scope = scope! with { IncludeShared = false };
            evidence = OwnedTurnEvidence.Capture(ownerId!, request);
        }

        // R2. An applied-once write: its receipt, if any, answers before any model is asked.
        AppliedOnceOperation? once = null;
        if (request.OperationId is { } operationId)
        {
            once = await AppliedOnceAsync(request, operationId, cancellationToken).ConfigureAwait(false);
            if (await _persistenceStage.FindReceiptAsync(once.MessageId, cancellationToken).ConfigureAwait(false) is { } receipt)
                return AppliedBefore(request, once, receipt);
        }

        // H-1: a single request is a batch of one. Without it the name pre-embedding (one request for all
        // new names) never ran on this path, the one every agent turn takes: four new names cost four
        // sequential embedding calls (measured). Joins a batch the caller already opened.
        using var resolutionBatch = _extractionStage.BeginOrJoinResolutionBatch();

        // E2. Context reaches the extractors as context; the window keeps it out of provenance and
        // out of the extraction targets, which is what stops it inflating S2 confidence and R7
        // mention counts on facts that merely stayed inside the window.
        // Without context, the original call — the off state stays identical at the call itself, not
        // merely in what the extractors end up seeing.
        var staged = request.InputMode != ExtractionInputMode.Unspecified
            ? await _extractionStage.ExtractForInputAsync(
                new ExtractionWindow { Targets = request.Messages, Context = request.ContextMessages },
                request.InputMode, request.TypesToExtract, scope, cancellationToken).ConfigureAwait(false)
            : request.ContextMessages.Count == 0
            ? await _extractionStage.ExtractAsync(
                request.Messages, request.TypesToExtract, scope, cancellationToken).ConfigureAwait(false)
            : await _extractionStage.ExtractWithContextAsync(
                new ExtractionWindow { Targets = request.Messages, Context = request.ContextMessages },
                request.TypesToExtract, scope, cancellationToken).ConfigureAwait(false);

        staged = WithoutSharedPreferences(request, staged);
        if (evidence is not null) staged = staged with { OwnedTurn = evidence };
        if (once is not null) staged = staged with { AppliedOnce = once };

        // #92 Phase 3: a per-request TrustLevel override wins; otherwise fall back to the configured default.
        var trustLevel = request.TrustLevel ?? _options.DefaultTrustLevel;
        PersistenceResult persisted;
        try
        {
            persisted = await _persistenceStage.PersistAsync(staged, ownerId, trustLevel, cancellationToken).ConfigureAwait(false);
        }
        catch (AppliedOnceRaceException race) when (once is not null)
        {
            // Another commit applied this operation first; this one kept nothing.
            return AppliedBefore(request, once, race.Receipt);
        }
        await AccountAsync(staged, ownerId, cancellationToken).ConfigureAwait(false);

        sw.Stop();
        _logger.LogInformation(
            "Extraction complete for session {SessionId}: {EntityCount} entities, {FactCount} facts, " +
            "{PrefCount} preferences, {RelCount} relationships in {ElapsedMs}ms.",
            request.SessionId,
            persisted.EntityCount,
            persisted.FactCount,
            persisted.PreferenceCount,
            persisted.RelationshipCount,
            sw.ElapsedMilliseconds);

        return new ExtractionResult
        {
            Path = staged.Path,
            Entities = staged.RawEntities,
            Facts = staged.RawFacts,
            Preferences = staged.RawPreferences,
            Relationships = staged.RawRelationships,
            SourceMessageIds = staged.SourceMessageIds,
            Status = ComputeStatus(persisted.Outcomes),
            Outcomes = persisted.Outcomes,
            Receipt = persisted.Receipt,
            Metadata = new Dictionary<string, object>
            {
                ["sessionId"] = request.SessionId,
                ["extractionTimeMs"] = sw.ElapsedMilliseconds,
                ["entityCount"] = persisted.EntityCount,
                ["factCount"] = persisted.FactCount,
                ["preferenceCount"] = persisted.PreferenceCount,
                ["relationshipCount"] = persisted.RelationshipCount
            }
        };
    }

    /// <summary>
    /// R2. Checks an applied-once request: a ConversationTurn whose one user message is stored, on a persistence stage
    /// that can apply it once. Returns the operation and the message its receipt goes on.
    /// </summary>
    private Task<AppliedOnceOperation> AppliedOnceAsync(ExtractionRequest request, string operationId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(operationId))
            throw new ArgumentException("An operation id must not be blank.", nameof(request));
        if (request.InputMode != ExtractionInputMode.ConversationTurn)
            throw new ArgumentException($"{nameof(ExtractionRequest.OperationId)} needs {nameof(ExtractionInputMode.ConversationTurn)} input: one stored user message carries the receipt.", nameof(request));
        if (_persistenceStage.AppliedOnceRefusal() is { } missing)
            throw new NotSupportedException($"An applied-once write needs {missing}.");
        cancellationToken.ThrowIfCancellationRequested();
        var message = request.Messages.Single(m => string.Equals(m.Role, "user", StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(new AppliedOnceOperation(operationId, message.MessageId));
    }

    /// <summary>The answer to an operation that had already applied: nothing ran; the stored receipt says what it wrote.</summary>
    private static ExtractionResult AppliedBefore(ExtractionRequest request, AppliedOnceOperation once, MemoryOperationReceipt receipt)
    {
        if (!string.Equals(receipt.OperationId, once.OperationId, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"Message '{once.MessageId}' was already applied by operation '{receipt.OperationId}', not '{once.OperationId}'.");
        return new ExtractionResult
        {
            Path = ExtractionPath.Skipped,
            SourceMessageIds = [once.MessageId],
            Status = IngestionStatus.Succeeded,
            Receipt = receipt,
            AppliedBefore = true,
            Metadata = new Dictionary<string, object> { ["sessionId"] = request.SessionId },
        };
    }

    /// <summary>
    /// Derives the overall <see cref="IngestionStatus"/> (#101) from item outcomes: any failure makes
    /// it at best partial; a total loss (failures present, nothing succeeded) is Failed; no failures at
    /// all — including the trivial case of nothing to ingest — is Succeeded.
    /// </summary>
    private static IngestionStatus ComputeStatus(IReadOnlyList<IngestionItemOutcome> outcomes)
    {
        var failed = 0;
        var succeeded = 0;
        foreach (var outcome in outcomes)
        {
            if (outcome.Status == IngestionItemStatus.Failed) failed++;
            else if (outcome.Status == IngestionItemStatus.Succeeded) succeeded++;
        }

        if (failed == 0) return IngestionStatus.Succeeded;
        return succeeded > 0 ? IngestionStatus.PartiallySucceeded : IngestionStatus.Failed;
    }
}
