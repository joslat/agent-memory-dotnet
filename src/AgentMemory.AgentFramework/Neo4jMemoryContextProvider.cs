using System.Globalization;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AgentMemory.Abstractions.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.AgentFramework.Mapping;
using AgentMemory.AgentFramework.Recall;
using AgentMemory.AgentFramework.Security;
using AgentMemory.AgentFramework.Tools;

namespace AgentMemory.AgentFramework;

/// <summary>
/// MAF context provider that injects relevant memory into the agent's context before each run.
/// </summary>
// UNSEALED FOR THE EXTENSIBILITY PROVIDER, deliberately and narrowly.
//
// `AIContextProvider.InvokingAsync` post-processes whatever `ProvideAIContextAsync` returns: it
// stamps `_attribution` with the provider's own type and merges the turn's messages. So a provider
// that COMPOSES this one and calls its public `InvokingAsync` gets that processing applied twice --
// measured, not assumed: the composed result carried the outer type's attribution and a duplicated
// turn message. Delegation by composition therefore cannot be byte-identical, which is the one
// property the extensibility provider exists to guarantee.
//
// Inheriting lets the derived provider call `base.ProvideAIContextAsync` for the core block: one
// provider instance, one attribution stamp, one merge. Unsealing is not a breaking change -- no
// existing consumer can be broken by a type becoming inheritable -- and the alternative was to
// re-render core memory, which the 1.0 lockdown and the #92 drift note both argue against.
public partial class Neo4jMemoryContextProvider : AIContextProvider
{
    private readonly IMemoryService _memoryService;
    private readonly IEmbeddingOrchestrator _embeddingOrchestrator;
    private readonly TimeProvider _clock;
    private readonly IIdGenerator _idGenerator;
    private readonly RecallOptions _recallOptions;
    private readonly ContextFormatOptions _formatOptions;
    private readonly AgentFrameworkOptions _agentOptions;
    private readonly IBackgroundExtraction? _backgroundExtraction;
    private readonly IMemoryStoreContext? _storeContext;
    private readonly IWritableMemoryOwnerContext? _ownerContext;
    private readonly MemoryToolFactory? _toolFactory;
    private readonly IAutomaticRecallPolicy _recallPolicy;
    private readonly IMemoryContextAdmissionPolicy _admissionPolicy;
    private readonly ILogger<Neo4jMemoryContextProvider> _logger;

    /// <summary>The 1.5.0 constructor, kept so assemblies compiled against it still load (an added
    /// optional parameter is a binary break). New code uses the full constructor.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public Neo4jMemoryContextProvider(
        IMemoryService memoryService,
        IEmbeddingOrchestrator embeddingOrchestrator,
        IClock clock,
        IIdGenerator idGenerator,
        IOptions<MemoryOptions> memoryOptions,
        IOptions<ContextFormatOptions> formatOptions,
        IOptions<AgentFrameworkOptions> agentOptions,
        ILogger<Neo4jMemoryContextProvider> logger,
        IMemoryStoreContext? storeContext,
        IWritableMemoryOwnerContext? ownerContext,
        MemoryToolFactory? toolFactory,
        IAutomaticRecallPolicy? recallPolicy,
        IMemoryContextAdmissionPolicy? admissionPolicy)
        : this(memoryService, embeddingOrchestrator, clock, idGenerator, memoryOptions, formatOptions, agentOptions, logger, storeContext, ownerContext, toolFactory, recallPolicy, admissionPolicy, backgroundExtraction: null)
    {
    }

    [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
    public Neo4jMemoryContextProvider(
        IMemoryService memoryService,
        IEmbeddingOrchestrator embeddingOrchestrator,
        IClock clock,
        IIdGenerator idGenerator,
        IOptions<MemoryOptions> memoryOptions,
        IOptions<ContextFormatOptions> formatOptions,
        IOptions<AgentFrameworkOptions> agentOptions,
        ILogger<Neo4jMemoryContextProvider> logger,
        IMemoryStoreContext? storeContext = null,
        IWritableMemoryOwnerContext? ownerContext = null,
        MemoryToolFactory? toolFactory = null,
        IAutomaticRecallPolicy? recallPolicy = null,
        IMemoryContextAdmissionPolicy? admissionPolicy = null,
        IBackgroundExtraction? backgroundExtraction = null)
        // AIContextProvider(provideInputMessageFilter, storeInputRequestMessageFilter, storeInputResponseMessageFilter):
        // null keeps MAF's defaults: ProvideAIContextAsync sees only the caller's new messages (hence the full
        // thread captured in InvokingCoreAsync for the history dedup), and only those are stored.
        : base(null, null, null)
    {
        _memoryService = memoryService ?? throw new ArgumentNullException(nameof(memoryService));
        _embeddingOrchestrator = embeddingOrchestrator ?? throw new ArgumentNullException(nameof(embeddingOrchestrator));
        _clock = (clock ?? throw new ArgumentNullException(nameof(clock))).ToTimeProvider();
        _idGenerator = idGenerator ?? throw new ArgumentNullException(nameof(idGenerator));
        _recallOptions = memoryOptions?.Value.Recall ?? RecallOptions.Default;
        _formatOptions = formatOptions?.Value ?? new ContextFormatOptions();
        _agentOptions = agentOptions?.Value ?? new AgentFrameworkOptions();
        _backgroundExtraction = backgroundExtraction;
        _storeContext = storeContext;
        _ownerContext = ownerContext;
        _toolFactory = toolFactory;
        // Must stay the same type AddAgentMemoryFramework registers. A constructor default that differs
        // from the DI default gives one component two behaviours depending on how it was built, and the
        // direct-construction path (tools, tests, hosts wiring by hand) is exactly where that divergence
        // goes unnoticed -- it did here, until a perf run showed the counters had not moved.
        _recallPolicy = recallPolicy ?? new TrivialTurnRecallPolicy();
        _admissionPolicy = admissionPolicy ?? new DefaultMemoryContextAdmissionPolicy();
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Identifies this provider in the MAF pipeline for introspection.</summary>
    public string StateKey => "Neo4jMemory";

    /// <summary>
    /// The admission policy this provider ACTUALLY applies, never null.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Exposed for the same reason <see cref="ExtractIds"/> is: so a derived provider cannot end up
    /// with a SECOND answer to a question this one has already answered. The constructor substitutes
    /// a default when the caller passes none, so the raw constructor argument and the effective
    /// policy are different values -- and a subclass that kept the argument would gate nothing on the
    /// direct-construction path while this class gated everything.
    /// </para>
    /// <para>
    /// Deriving the default again in the subclass would compile and behave identically today, which
    /// is what makes it the worse option: it is two places that must agree about who may put text in
    /// an instruction block, and the comment on the field above records that this component has
    /// already been bitten once by exactly that split.
    /// </para>
    /// </remarks>
    protected IMemoryContextAdmissionPolicy AdmissionPolicy => _admissionPolicy;

    /// <summary>
    /// The turn being answered: the last user message with text, or null when there is none. The one derivation of the
    /// question core recall reads (<c>RecallRequest.Question</c>), so subclasses use the same user question
    /// when retrieving their own sections.
    /// </summary>
    protected static string? QuestionOf(IEnumerable<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return messages.LastOrDefault(m => m.Role == ChatRole.User && !string.IsNullOrWhiteSpace(m.Text))?.Text;
    }

    /// <summary>
    /// The context format options this provider ACTUALLY uses, never null.
    /// </summary>
    /// <remarks>
    /// Exposed for the same reason as <see cref="AdmissionPolicy"/>, and it matters for the same
    /// reason: the constructor substitutes a fresh instance when the caller passes none, so the
    /// argument and the effective value differ exactly on the direct-construction path. These options
    /// carry <c>SecurityMode</c> and <c>MinimumTrustForAdmissionBypass</c> -- a subclass that admitted
    /// content without them would ignore a host's Strict setting while this class honoured it.
    /// </remarks>
    protected ContextFormatOptions FormatOptions => _formatOptions;

    /// <summary>
    /// Maps an existing provider message ID to the memory ID convention, or returns null if absent.
    /// </summary>
    /// <remarks>
    /// Does not create an ID, mutate the message, or verify persistence. Callers establishing
    /// provenance must separately verify that the source record exists in the resolved owner/session.
    /// </remarks>
    protected static string? StoredMessageId(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return MafTypeMapper.TryGetProviderMessageId(message);
    }

    // The whole request as the agent will send it (history, other providers' messages and the caller's
    // new messages). MAF hands ProvideAIContextAsync only the caller's new messages, so without this the
    // recalled-history dedup could not see what the session's chat history already carries.
    // Boxed, and the box emptied after the call: anything that captured the execution context during
    // recall (a driver callback, a timer, a token registration) then holds an empty box, not the thread.
    private static readonly AsyncLocal<System.Runtime.CompilerServices.StrongBox<IReadOnlyList<ChatMessage>?>?> s_fullThread = new();

    /// <summary>
    /// Places recalled conversation turns where conversation belongs: before the live thread, in the order
    /// they happened (see <see cref="RecalledTurns"/>). MAF appends a provider's messages after the request,
    /// so returned as-is they came after the user's new message, and the model answered the last (old) user
    /// turn it read.
    /// </summary>
    protected override async ValueTask<AIContext> InvokingCoreAsync(
        InvokingContext context,
        CancellationToken cancellationToken = default)
    {
        var request = context.AIContext;
        var thread = request?.Messages is null ? null
            : request.Messages as IReadOnlyList<ChatMessage> ?? request.Messages.ToList();
        // The caller's context is not modified: the base gets its own copy with the materialised thread.
        // MAAI001: the constructor is marked for evaluation; MAF's own base class builds the same object the
        // same way (InvokingCoreAsync's filtered context), so it moves with the base if it ever changes.
#pragma warning disable MAAI001
        var own = request is null ? context
            : new InvokingContext(context.Agent, context.Session,
                new AIContext { Instructions = request.Instructions, Messages = thread, Tools = request.Tools });
#pragma warning restore MAAI001
        var box = new System.Runtime.CompilerServices.StrongBox<IReadOnlyList<ChatMessage>?>(thread);
        s_fullThread.Value = box;
        AIContext merged;
        try
        {
            merged = await base.InvokingCoreAsync(own, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            box.Value = null;
            s_fullThread.Value = null;
        }
        return RecalledTurns.Place(merged, GetType().FullName!, _agentOptions.RecalledMemoryBeforeQuestion);
    }

    protected override ValueTask<AIContext> ProvideAIContextAsync(
        InvokingContext context,
        CancellationToken cancellationToken = default) => ProvideCoreContextAsync(context, companions: null, cancellationToken);

    /// <summary>
    /// The core block, with <paramref name="companions"/> judged in the core gate's one call; the gate's decisions about
    /// them arrive on <paramref name="companions"/> when this returns (Extensibility 0.12, R1).
    /// </summary>
    /// <remarks>
    /// The same path as the ordinary hook: identical output for core memories, and with a gate that does not judge (none,
    /// the similarity floor, a failure) the companions are simply not decided and <see cref="CompanionRecall.Decisions"/>
    /// stays null for the caller's own fallback.
    /// </remarks>
    protected ValueTask<AIContext> ProvideAIContextAsync(
        InvokingContext context, CompanionRecall companions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(companions);
        return ProvideCoreContextAsync(context, companions, cancellationToken);
    }

    private async ValueTask<AIContext> ProvideCoreContextAsync(
        InvokingContext context, CompanionRecall? companions, CancellationToken cancellationToken)
    {
        var messages = context.AIContext?.Messages ?? Enumerable.Empty<ChatMessage>();
        // Before anything stores it: the caller's message gets the one id both providers will store it
        // under (MafTypeMapper.EnsureProviderMessageId), so extraction's provenance resolves. Keep this
        // before the first await: the extensible provider starts module views once this call has returned
        // its task, and they read the same messages.
        foreach (var message in messages)
        {
            if (message.Role == ChatRole.User && !string.IsNullOrWhiteSpace(message.Text))
                MafTypeMapper.EnsureProviderMessageId(message);
        }
        var ids = ExtractIds(context.Session, context.Agent);
        using var storeScope = ApplyStoreContext(ids.applicationId);
        // The PRE hook as one span: the parent of routing, recall and composition, tagged with who and
        // which conversation (owner and store only as whether they applied), so a trace groups by session and turn.
        using var hook = AgentMemoryDiagnostics.Source.StartActivity(MemoryTelemetry.RecallHookSpan);
        TagIdentity(hook, ids.sessionId, ids.conversationId, ids.userId, appScoped: storeScope is not null);
        try
        {
            var waited = await TurnExtraction.WaitForPendingAsync(
                _backgroundExtraction, _agentOptions, ids.userId, ids.sessionId, cancellationToken).ConfigureAwait(false);
            if (waited > TimeSpan.Zero)
                hook?.SetTag("memory.recall.waited_for_extraction_ms", Math.Round(waited.TotalMilliseconds, 1));
            var result = await BuildContextAsync(
                    messages, ids.sessionId, ids.conversationId, cancellationToken, ids.userId,
                    ReadDeltaCheckpoint(context.Session), context.Session, companions)
                .ConfigureAwait(false);
            hook?.SetTag(MemoryTelemetry.ContextItems, result.Messages?.Count() ?? 0);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MemoryTelemetry.RecordException(hook, ex);
            throw;
        }
        finally
        {
            // Recall skipped, failed or done: a companion search waiting for core's candidates never waits past this turn's core.
            companions?.Request.OfferCoreCandidates([]);
        }
    }

    /// <summary>
    /// Tags a hook span with the turn's session and conversation. Owner and application ids are tenant
    /// data, so only whether the turn was scoped to one is recorded (<paramref name="appScoped"/>: whether
    /// the turn was actually routed to an application store, not merely carried an application id).
    /// </summary>
    private static void TagIdentity(
        System.Diagnostics.Activity? span, string sessionId, string conversationId, string? userId, bool appScoped)
    {
        if (span is null) return;
        span.SetTag(MemoryTelemetry.SessionId, MemoryTelemetry.BaggageSessionId() ?? sessionId);
        span.SetTag(MemoryTelemetry.ConversationId, conversationId);
        span.SetTag(MemoryTelemetry.OwnerScoped, userId is not null);
        span.SetTag(MemoryTelemetry.AppScoped, appScoped);
    }

    /// <summary>
    /// Reads the session's delta checkpoint, or <see langword="null"/> when the feature is off.
    /// </summary>
    /// <remarks>
    /// Gated on the flag <b>here</b>, not at the use site, so that with the feature off this provider
    /// never touches the state bag for a key it does not use — the off state is not merely
    /// byte-identical in output, it performs no extra work at all.
    /// </remarks>
    private DateTimeOffset? ReadDeltaCheckpoint(AgentSession? session)
    {
        if (!_agentOptions.InjectDeltaOnSessionResume) return null;

        try
        {
            return session.GetDeltaCheckpoint(_agentOptions);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read the delta checkpoint from the state bag.");
            return null;
        }
    }

    /// <summary>
    /// The state-bag key holding the checkpoint a delta was <i>read</i> at, awaiting acknowledgement.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A second key, because the value has to survive from <c>ProvideAIContextAsync</c> to
    /// <c>StoreAIContextAsync</c> and there is nowhere else it can live: an instance field would be
    /// shared across every concurrent session on this provider, and an <c>AsyncLocal</c> set in the
    /// provide hook never reaches the store hook — execution context flows into nested calls, not back
    /// out of them.
    /// </para>
    /// <para>
    /// Derived from the configured key so a host that renames one renames both.
    /// </para>
    /// </remarks>
    private string PendingDeltaCheckpointKey => _agentOptions.DefaultDeltaCheckpointKey + ":pending";

    /// <summary>Records the instant a delta was read at, without acknowledging it.</summary>
    private void StagePendingCheckpoint(AgentSession? session, DateTimeOffset takenAt)
    {
        if (session is null) return;

        try
        {
            session.StateBag.SetValue(
                PendingDeltaCheckpointKey,
                takenAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                JsonSerializerOptions.Default);
        }
        catch (Exception ex)
        {
            // The checkpoint simply does not advance to the delta's instant; the fallback below stamps
            // the turn's end. Losing a staging write is a cost question, never a correctness one.
            _logger.LogDebug(ex, "Could not stage the delta checkpoint on the state bag.");
        }
    }

    /// <summary>
    /// Advances the delta checkpoint after a turn the agent actually completed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Advancing is an acknowledgement, not a read receipt</b> — the distinction that disqualified
    /// deriving the checkpoint from the read-audit trail. A turn that threw never advances, so its delta
    /// is replayed next time. Replaying a change set is harmless; marking one acknowledged that the
    /// agent never saw loses it permanently.
    /// </para>
    /// <para>
    /// It advances to the delta's own <c>TakenAtUtc</c>, not to now: the window between the delta being
    /// read and the turn finishing was never reported to the agent, and stamping now would mark it
    /// acknowledged. That window is short but it spans a model call, which is exactly long enough for a
    /// concurrent writer to land in it.
    /// </para>
    /// <para>
    /// Every turn advances, delta or not. The checkpoint marks the last moment the agent was present,
    /// so mid-session turns must move it — otherwise the next resume re-reports everything the agent sat
    /// through live.
    /// </para>
    /// </remarks>
    private void AdvanceDeltaCheckpoint(AgentSession? session)
    {
        if (!_agentOptions.InjectDeltaOnSessionResume || session is null) return;

        try
        {
            var current = session.GetDeltaCheckpoint(_agentOptions);
            var staged = ReadPendingCheckpoint(session);

            // Stale-staging guard: a staged value that is not newer than the checkpoint has already been
            // acknowledged on an earlier turn. Promoting it again would move the checkpoint BACKWARDS and
            // replay that window forever. This is also what clears the staging slot without needing to
            // remove a key -- once promoted, it is no longer newer.
            var advanceTo = staged is not null && (current is null || staged > current)
                ? staged.Value
                : _clock.GetUtcNow();

            session.SetDeltaCheckpoint(advanceTo, _agentOptions);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not advance the delta checkpoint on the state bag.");
        }
    }

    private DateTimeOffset? ReadPendingCheckpoint(AgentSession? session)
    {
        var bag = session?.StateBag;
        if (bag is null) return null;

        try
        {
            bag.TryGetValue(PendingDeltaCheckpointKey, out string? raw, JsonSerializerOptions.Default);
            return DateTimeOffset.TryParse(
                raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
                ? parsed
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Core context-building logic, exposed internally for unit testing.
    /// </summary>
    internal async Task<AIContext> BuildContextAsync(
        IEnumerable<ChatMessage> messages,
        string sessionId,
        string conversationId,
        CancellationToken cancellationToken,
        string? userId = null,
        DateTimeOffset? deltaCheckpoint = null,
        AgentSession? session = null,
        CompanionRecall? companions = null)
    {
        var pending = PendingTurnContext.Snapshot(_backgroundExtraction, _agentOptions,
            _storeContext?.ApplicationId, userId, sessionId);
        if (pending.Count == 0)
            return await BuildRecalledContextAsync(messages, sessionId, conversationId, cancellationToken,
                userId, deltaCheckpoint, session, companions).ConfigureAwait(false);

        var liveThread = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        using var ownerScope = _ownerContext?.BeginOwnerScope(userId);
        var result = await BuildRecalledContextAsync(liveThread, sessionId, conversationId, cancellationToken,
            userId, deltaCheckpoint, session, companions).ConfigureAwait(false);
        return new AIContext
        {
            Instructions = result.Instructions,
            Tools = result.Tools,
            Messages = PendingTurnContext.Append(pending, result.Messages?.ToList() ?? [],
                s_fullThread.Value?.Value ?? liveThread, _formatOptions, _admissionPolicy, _logger, mark: true),
        };
    }

    private async Task<AIContext> BuildRecalledContextAsync(
        IEnumerable<ChatMessage> messages,
        string sessionId,
        string conversationId,
        CancellationToken cancellationToken,
        string? userId = null,
        DateTimeOffset? deltaCheckpoint = null,
        AgentSession? session = null,
        CompanionRecall? companions = null)
    {
        // Set the ambient owner BEFORE recall so the LLM-invokable facade tools the agent calls mid-turn
        // (search_memory / remember_* etc.) scope to this owner instead of running unscoped. Scoped (not a
        // bare assignment) so the value is restored once this hook returns rather than leaking into
        // whatever runs next on this ambient context. NOTE: this hook still can't, on its own, guarantee
        // the value survives into the tool-calling loop that runs AFTER it returns -- see
        // MemoryOwnerScopingAgent (#90), which wraps the complete invocation for that guarantee.
        using var ownerScope = _ownerContext?.BeginOwnerScope(userId);
        // Declared outside the try so every early return -- no user messages, policy said don't recall,
        // recall threw -- still carries it. A resume delta that only survives the happy path is a resume
        // delta that vanishes on exactly the turns where knowing what changed matters most.
        ChatMessage? deltaMessage = null;
        try
        {
            deltaMessage = await TryBuildDeltaMessageAsync(
                deltaCheckpoint, sessionId, userId, session, cancellationToken).ConfigureAwait(false);

            // Materialised once: the thread is enumerated for the query below AND handed to the
            // mapper for dedup, and `messages` is an IEnumerable that a caller may well have built
            // lazily. Enumerating it twice would be a silent correctness bug for a generator source.
            var liveThread = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();

            var userMessages = liveThread
                .Where(m => m.Role == ChatRole.User && !string.IsNullOrWhiteSpace(m.Text))
                .ToList();

            if (userMessages.Count == 0)
                return BuildResult(null, deltaMessage);

            var queryText = string.Join("\n", userMessages.Select(m => m.Text));

            // Task-aware automatic recall (#88): let the policy decide, before anything is queried,
            // whether this turn needs recall at all and which categories/intent are relevant. The default
            // ConfiguredAutomaticRecallPolicy always returns Categories=All + Intent=null, which
            // ResolveEffectiveOptions below turns into a complete no-op -- so the pre-#88 behavior is
            // preserved exactly unless a host opts into a different policy.
            AutomaticRecallDecision decision;
            using (var route = AgentMemoryDiagnostics.Source.StartActivity(MemoryTelemetry.RouteSpan))
            {
                decision = await _recallPolicy
                    .DecideAsync(
                        new AutomaticRecallContext
                        {
                            Messages = userMessages,
                            SessionId = sessionId,
                            ConversationId = conversationId,
                            UserId = userId
                        },
                        cancellationToken)
                    .ConfigureAwait(false);
                if (route is not null)
                {
                    route.SetTag(MemoryTelemetry.RoutePolicy, _recallPolicy.GetType().Name);
                    route.SetTag(MemoryTelemetry.RouteShouldRecall, decision.ShouldRecall);
                    route.SetTag(MemoryTelemetry.RouteCategories, decision.Categories.ToString());
                    if (decision.Intent is { } intent) route.SetTag(MemoryTelemetry.RouteIntent, intent.ToString());
                }
            }

            _logger.LogDebug(
                "Automatic recall decision for session {SessionId}: policy={Policy} recall={ShouldRecall} " +
                "categories={Categories} intent={Intent}",
                sessionId, _recallPolicy.GetType().Name, decision.ShouldRecall, decision.Categories, decision.Intent);

            if (!decision.ShouldRecall)
                return BuildResult(null, deltaMessage);

            var effectiveOptions = ResolveEffectiveOptions(decision);

            // Only embed if a retrieval that consumes the vector survived the policy's narrowing.
            // A policy that excludes every vector category (e.g. "recent messages only" on a trivial
            // turn) would otherwise still pay the largest single stage of a remote-shaped recall for a
            // vector nothing reads. The assembler applies the same gate for its other callers; this one
            // is needed because the provider embeds BEFORE handing the request over, so narrowing alone
            // would relocate the call rather than remove it.
            //
            // Null is already the established "no embedding" value here — the catch below hands the
            // assembler a null on failure and it degrades to recent messages — so this adds no new state.
            float[]? queryEmbedding = null;
            if (RecallNeedsQueryEmbedding(effectiveOptions))
            {
                try
                {
                    using var embeddingSpan = AgentMemoryDiagnostics.Source.StartActivity("memory.recall.embedding");
                    queryEmbedding = await _embeddingOrchestrator
                        .EmbedQueryAsync(queryText, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to generate query embedding; proceeding without semantic search.");
                }
            }

            var recallRequest = new RecallRequest
            {
                SessionId = sessionId,
                UserId = userId,
                Query = queryText,
                // 40.56 (R7). The query joins every user message of the invocation; the router reads the turn being
                // answered. A gate judging a verified person answer uses the same turn.
                Question = QuestionOf(liveThread),
                QueryEmbedding = queryEmbedding,
                Options = effectiveOptions,
                Companions = companions?.Request,
            };

            RecallResult recallResult;
            try
            {
                recallResult = await _memoryService
                    .RecallAsync(recallRequest, cancellationToken)
                    .ConfigureAwait(false);
                companions?.Report(recallResult.Context);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Memory recall failed for session {SessionId}; returning empty context.", sessionId);
                return BuildResult(null, deltaMessage);
            }

            // What routing decided AFTER the policy: the temporal as-of the query resolved to, and whether
            // the fan-out planner fired and which rules. Tagged on the enclosing recall hook span (T1.3).
            if (System.Diagnostics.Activity.Current is { OperationName: MemoryTelemetry.RecallHookSpan } hookSpan)
            {
                if (recallResult.Context.ResolvedTemporalAsOf is { } asOf)
                    hookSpan.SetTag(MemoryTelemetry.RouteTemporalAsOf, asOf.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
                if (recallResult.Context.FanOutReport is { } fanOut)
                {
                    hookSpan.SetTag(MemoryTelemetry.RouteFanOutFired, fanOut.GateFired);
                    if (fanOut.FiredRules.Count > 0)
                        hookSpan.SetTag(MemoryTelemetry.RouteFanOutRules, string.Join(",", fanOut.FiredRules));
                    hookSpan.SetTag(MemoryTelemetry.RouteFanOutLegs, fanOut.SubQueries.Count);
                }
            }

            // 2.5. The host is already sending the live thread; recall returns the same recent turns
            // from storage, so without this the model sees them twice and pays for both. Passed here
            // rather than filtered afterwards because the mapper drops duplicates BEFORE applying
            // MaxChatHistoryMessages -- so the same budget carries that many genuinely new messages.
            // Composition as its own span: admission, trust labelling, dedup and formatting are where
            // recalled items can be dropped before the model ever sees them (G9).
            IReadOnlyList<ChatMessage> contextMessages;
            using (var compose = AgentMemoryDiagnostics.Source.StartActivity(MemoryTelemetry.ComposeSpan))
            {
                contextMessages = MafTypeMapper.ToContextMessages(
                    recallResult.Context, _formatOptions, _admissionPolicy, _logger,
                    _agentOptions.DeduplicateRecalledHistory ? s_fullThread.Value?.Value ?? liveThread : null);
                compose?.SetTag(MemoryTelemetry.ContextItems, contextMessages.Count);
            }

            if (contextMessages.Count == 0)
                return BuildResult(null, deltaMessage);

            return BuildResult(contextMessages, deltaMessage);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Unexpected error in Neo4jMemoryContextProvider for session {SessionId}.", sessionId);
            return BuildResult(null, deltaMessage);
        }
    }

    /// <summary>
    /// Builds the <see cref="AIContext"/> returned by every branch of <see cref="BuildContextAsync"/>, so
    /// tool exposure is consistent regardless of whether this turn had recall hits, no user messages, or
    /// a recall failure -- a turn with nothing to recall must not silently lose tool availability.
    /// </summary>
    /// <param name="messages">The recall block, if this turn produced one.</param>
    /// <param name="deltaMessage">
    /// The resume delta, prepended ahead of recall. When null — which is every turn with
    /// <see cref="AgentFrameworkOptions.InjectDeltaOnSessionResume"/> off — <c>Messages</c> is the exact
    /// same reference it was before 30.5, so the off state is byte-identical rather than merely
    /// equivalent.
    /// </param>
    private AIContext BuildResult(
        IReadOnlyList<ChatMessage>? messages = null, ChatMessage? deltaMessage = null)
    {
        IReadOnlyList<ChatMessage>? combined = messages;
        if (deltaMessage is not null)
        {
            // Delta first: it frames what follows. Recall answers the current question; the delta says
            // what moved underneath while nobody was asking.
            var list = new List<ChatMessage>((messages?.Count ?? 0) + 1) { deltaMessage };
            if (messages is not null) list.AddRange(messages);
            combined = list;
        }

        return new AIContext
        {
            Messages = combined,
            Tools = _agentOptions.ExposeMemoryToolsFromContextProvider
                ? _toolFactory?.CreateAIFunctions()
                : null,
        };
    }

    /// <summary>
    /// Fetches and renders the resume delta, or returns <see langword="null"/> when this turn does not
    /// get one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The decision table, in three lines.</b> No checkpoint ⇒ brand-new session, full recall only.
    /// Checkpoint younger than <see cref="AgentFrameworkOptions.MinimumDeltaGap"/> ⇒ a mid-session turn,
    /// nothing to catch up on. Older ⇒ a resume: the delta is injected <i>in addition to</i> normal
    /// recall, never instead of it.
    /// </para>
    /// <para>
    /// The gap heuristic is deliberate. There is no session lifecycle in this system — a session is a
    /// string — so "resume" cannot be read off a close event that does not exist. An age threshold is
    /// deterministic, stateless beyond the token, and wrong only in the benign direction.
    /// </para>
    /// <para>
    /// Every failure degrades to normal recall, matching the recall path's own catch. A delta is an
    /// enrichment; taking down a turn because the enrichment failed inverts its value.
    /// </para>
    /// </remarks>
    private async Task<ChatMessage?> TryBuildDeltaMessageAsync(
        DateTimeOffset? checkpoint,
        string sessionId,
        string? userId,
        AgentSession? session,
        CancellationToken cancellationToken)
    {
        if (!_agentOptions.InjectDeltaOnSessionResume || checkpoint is null) return null;

        var age = _clock.GetUtcNow() - checkpoint.Value;
        if (age < _agentOptions.MinimumDeltaGap) return null;

        try
        {
            var delta = await _memoryService.RecallChangedSinceAsync(
                new MemoryDeltaRequest
                {
                    Since = checkpoint.Value,
                    UserId = userId,
                    MaxItemsPerSection = _agentOptions.MaxDeltaItemsPerSection,
                },
                cancellationToken).ConfigureAwait(false);

            // Stamped even when the delta is empty. "Nothing changed" is still an answer the agent was
            // given, and re-reporting an empty window next turn would be pure waste.
            StagePendingCheckpoint(session, delta.TakenAtUtc);

            // The host's own admission policy, not Core's built-in one: a custom policy applied to every
            // category except this one would be a hole shaped exactly like a new feature.
            var rendered = AgentMemory.Core.Services.MemoryDeltaFormatter.Format(
                delta, options: null, _logger,
                admit: (content, trust) => MafTypeMapper.AdmitItem(
                    "delta", content, trust, _formatOptions, _admissionPolicy, _logger));
            if (string.IsNullOrEmpty(rendered)) return null;

            return new ChatMessage(
                MafTypeMapper.RecalledBlockChatRole(MemoryTrustLevel.Untrusted, _formatOptions),
                rendered);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Delta recall failed for session {SessionId}; continuing with normal recall.", sessionId);
            return null;
        }
    }

    /// <summary>
    /// Resolves the effective <see cref="RecallOptions"/> for this turn from the policy's decision (#88).
    /// An explicit <see cref="AutomaticRecallDecision.RecallOptions"/> is used verbatim; otherwise the
    /// configured base <see cref="RecallOptions"/> is used, with the per-category limit zeroed for every
    /// <see cref="AutomaticRecallCategories"/> flag the decision excludes (so <c>MemoryContextAssembler</c>
    /// skips that category's retrieval entirely instead of querying and discarding it) and
    /// <see cref="AutomaticRecallDecision.Intent"/> applied when set. Either way, <c>Scope</c> is always
    /// cleared afterwards: scope must always be resolved from this invocation's authenticated userId (via
    /// #100's isolation policy), never from a statically configured or policy-supplied value.
    /// </summary>
    /// <summary>
    /// Whether any retrieval selected by <paramref name="options"/> consumes a query vector.
    /// </summary>
    /// <remarks>
    /// Mirrors <c>MemoryContextAssembler</c>'s own gate on exactly the five categories whose searches
    /// require an embedding. Recent messages are session-scoped and time-ordered; GraphRAG builds its
    /// own retriever. Kept as a separate copy rather than shared because the two live in different
    /// packages, and <c>MemoryContextAssembler</c>'s is <c>private</c> — the shared thing is the rule,
    /// which is stated in both places and covered by tests on both sides.
    /// </remarks>
    private static bool RecallNeedsQueryEmbedding(RecallOptions options) =>
        options.MaxRelevantMessages > 0
        || options.MaxEntities > 0
        || options.MaxPreferences > 0
        || options.MaxFacts > 0
        || options.MaxTraces > 0;

    private RecallOptions ResolveEffectiveOptions(AutomaticRecallDecision decision)
    {
        var effective = decision.RecallOptions ?? _recallOptions with
        {
            MaxRecentMessages = decision.Categories.HasFlag(AutomaticRecallCategories.RecentMessages) ? _recallOptions.MaxRecentMessages : 0,
            MaxRelevantMessages = decision.Categories.HasFlag(AutomaticRecallCategories.RelevantMessages) ? _recallOptions.MaxRelevantMessages : 0,
            MaxEntities = decision.Categories.HasFlag(AutomaticRecallCategories.Entities) ? _recallOptions.MaxEntities : 0,
            MaxFacts = decision.Categories.HasFlag(AutomaticRecallCategories.Facts) ? _recallOptions.MaxFacts : 0,
            MaxPreferences = decision.Categories.HasFlag(AutomaticRecallCategories.Preferences) ? _recallOptions.MaxPreferences : 0,
            // J4.1: the aggregation route. Top-K cannot answer "how many", so a routed decision
            // turns on relation completeness for that turn only - it roughly triples the retrieved
            // context, which is why it is routed rather than defaulted on.
            ExpandFactsByPredicate =
                _recallOptions.ExpandFactsByPredicate || decision.RequiresRelationCompleteness,
            ResolveQueryRelations =
                _recallOptions.ResolveQueryRelations || decision.RequiresRelationCompleteness,
            MaxTraces = decision.Categories.HasFlag(AutomaticRecallCategories.ReasoningTraces) ? _recallOptions.MaxTraces : 0,
            MaxGraphRagItems = decision.Categories.HasFlag(AutomaticRecallCategories.GraphRag) ? _recallOptions.MaxGraphRagItems : 0,
            Intent = decision.Intent ?? _recallOptions.Intent
        };

        // H-4: the formatter drops reasoning traces unless IncludeReasoningTraces is on, so searching them
        // was a vector query per turn whose result was thrown away (measured ≈35 ms each turn).
        return effective with { Scope = null, MaxTraces = _formatOptions.IncludeReasoningTraces ? effective.MaxTraces : 0 };
    }

    /// <summary>
    /// Post-run hook: persists response messages and optionally triggers extraction.
    /// Skipped if the invocation raised an exception. Failures are logged but never re-thrown.
    /// </summary>
    protected override async ValueTask StoreAIContextAsync(
        InvokedContext context,
        CancellationToken cancellationToken = default)
    {
        if (context.InvokeException is not null)
        {
            _logger.LogDebug("Skipping memory persistence: invocation failed with exception.");
            return;
        }

        var requestMessages = context.RequestMessages ?? Enumerable.Empty<ChatMessage>();
        var responseMessages = context.ResponseMessages ?? Enumerable.Empty<ChatMessage>();
        var ids = ExtractIds(context.Session, context.Agent);
        using var storeScope = ApplyStoreContext(ids.applicationId);
        using var hook = AgentMemoryDiagnostics.Source.StartActivity(MemoryTelemetry.IngestHookSpan);
        TagIdentity(hook, ids.sessionId, ids.conversationId, ids.userId, appScoped: storeScope is not null);
        hook?.SetTag(MemoryTelemetry.IngestMessages, requestMessages.Count() + responseMessages.Count());

        await PerformStoreAsync(requestMessages, responseMessages, ids.sessionId, ids.conversationId, cancellationToken, ids.userId)
            .ConfigureAwait(false);

        // After persistence, and only on a turn that did not throw (the guard above): the checkpoint
        // records what the agent has acknowledged, and a turn that failed acknowledged nothing.
        AdvanceDeltaCheckpoint(context.Session);
    }

    /// <summary>Opt-in for derived adapters observing successful message persistence.</summary>
    /// <remarks>False by default: no callback, source projection or additional clock read occurs.</remarks>
    protected virtual bool ObservesPersistedTurns => false;

    /// <summary>Receives the complete stored turn after core extraction completes or is queued.</summary>
    /// <remarks>Called only when observation is enabled and a nonempty turn was fully stored. No callback
    /// occurs for invocation/persistence failure. Non-cancellation observer failures are logged independently
    /// and do not prevent core extraction. Implementations must preserve cancellation and apply authorization.</remarks>
    protected virtual Task OnTurnPersistedAsync(PersistedMemoryTurn turn, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    /// <summary>Internal helper exposed for unit testing.</summary>
    internal async Task PerformStoreAsync(
        IEnumerable<ChatMessage> requestMessages,
        IEnumerable<ChatMessage> responseMessages,
        string sessionId,
        string conversationId,
        CancellationToken cancellationToken,
        string? userId = null)
    {
        using var ownerScope = _ownerContext?.BeginOwnerScope(userId);
        try
        {
            // Only user-role request content: a system prompt or other non-user content in RequestMessages
            // must not be minted into spurious entities/facts/preferences every turn.
            // The user's own words are stored here, under the message's one shared id: extraction then
            // points at a :Message that exists, so every EXTRACTED_FROM edge and source_message_ids entry
            // resolves. Neo4jChatHistoryProvider stores the same message under the same id and the store
            // MERGEs on it, so running both still leaves one node per message (#89's concern).
            // DRT-8 (C-06): the turn's messages in one call, one embedder request and one write, unless the AppContext
            // switch AgentMemory.Store.OneCallPerMessage asks for the previous path, or the batch fails.
            List<Message> turnMessages;
            if (OneCallPerMessage)
            {
                var storedRequestMessages = new List<Message>();
                foreach (var msg in requestMessages.Where(msg => msg.Role == ChatRole.User && !string.IsNullOrWhiteSpace(msg.Text)))
                {
                    storedRequestMessages.Add(await _memoryService.AddMessageWithIdAsync(
                        sessionId, conversationId, "user", msg.Text, MafTypeMapper.EnsureProviderMessageId(msg),
                        cancellationToken: cancellationToken).ConfigureAwait(false));
                }

                var storedMessages = await StoreResponseMessagesAsync(
                    responseMessages, sessionId, conversationId, cancellationToken).ConfigureAwait(false);
                turnMessages = storedRequestMessages.Concat(storedMessages).ToList();
            }
            else
            {
                turnMessages = await StoreTurnAsync(requestMessages, responseMessages, sessionId, conversationId, cancellationToken)
                    .ConfigureAwait(false);
            }

            // Extraction sees the complete turn (#89): what the user said, as the :Message stored above,
            // so provenance resolves; the reply too unless ExtractFromUserMessagesOnly.
            PersistedMemoryTurn? persisted = null;
            TaskCompletionSource<ExtractionResult?>? coreWrite = null;
            if (turnMessages.Count > 0 && ObservesPersistedTurns)
            {
                coreWrite = new TaskCompletionSource<ExtractionResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
                persisted = new PersistedMemoryTurn
                {
                    CoreWrite = coreWrite.Task,
                    SessionId = sessionId, ConversationId = conversationId, Owner = userId,
                    ApplicationId = _storeContext?.ApplicationId, AtUtc = _clock.GetUtcNow(),
                    Messages = turnMessages.Select(m => new PersistedTurnMessage
                    { Id = m.MessageId, Role = m.Role, Text = m.Content }).ToList().AsReadOnly()
                };
            }
            if (_agentOptions.AutoExtractOnPersist && turnMessages.Count > 0)
            {
                await TurnExtraction.ExtractAsync(
                    _memoryService,
                    new ExtractionRequest
                    {
                        Messages = turnMessages,
                        SessionId = sessionId,
                        UserId = userId
                    }, _agentOptions, _backgroundExtraction, _logger, cancellationToken,
                    _storeContext?.ApplicationId, coreWrite).ConfigureAwait(false);
            }
            // No core extraction for this turn: its observers learn that now, not never.
            if (!_agentOptions.AutoExtractOnPersist) coreWrite?.TrySetResult(null);
            if (persisted is not null)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await OnTurnPersistedAsync(persisted, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception exception)
                {
                    MemoryTelemetry.RecordException(System.Diagnostics.Activity.Current, exception);
                    _logger.LogWarning(exception, "Persisted-turn observer failed for session {SessionId}; core extraction is unaffected.", sessionId);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            MemoryTelemetry.RecordException(System.Diagnostics.Activity.Current, ex);
            _logger.LogWarning(ex,
                "Failed to persist messages after run for session {SessionId}.", sessionId);
        }
    }

    /// <summary>
    /// DRT-8: the AppContext switch <c>AgentMemory.Store.OneCallPerMessage</c> stores each message with its own call, as
    /// before. Read per turn.
    /// </summary>
    internal static bool OneCallPerMessage =>
        AppContext.TryGetSwitch("AgentMemory.Store.OneCallPerMessage", out var one) && one;

    /// <summary>
    /// DRT-8 (C-06): the turn's messages, the user's then the reply's, stored with one
    /// <see cref="IMemoryIngestion.AddMessagesAsync"/>: one embedder request for all of them and one write. Today's ids
    /// (the provider's own, else a new one) and today's rule of which messages are kept; times rise by a millisecond per
    /// message from one clock reading, so the order holds when read back (the batch write needs its input in time order).
    /// Returned in the turn's order, whatever the stored order. A batch that fails (an embedder that returns no vector
    /// is refused there, where one message alone would be stored without one) is stored message by message instead, as
    /// before: nothing was written, so nothing is stored twice.
    /// </summary>
    private async Task<List<Message>> StoreTurnAsync(
        IEnumerable<ChatMessage> requestMessages,
        IEnumerable<ChatMessage> responseMessages,
        string sessionId,
        string conversationId,
        CancellationToken cancellationToken)
    {
        using var span = AgentMemoryDiagnostics.Source.StartActivity("memory.store.messages");
        DateTimeOffset? now = null; // read once, and only for a turn that has a message to store
        var turn = new List<Message>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string id, string role, string text)
        {
            if (!seen.Add(id)) return; // one node per id, as the MERGE of the per-message path gives
            now ??= _clock.GetUtcNow();
            turn.Add(new Message
            {
                MessageId = id, SessionId = sessionId, ConversationId = conversationId, Role = role, Content = text,
                TimestampUtc = now.Value.AddMilliseconds(turn.Count), Metadata = new Dictionary<string, object>(),
            });
        }
        foreach (var msg in requestMessages.Where(msg => msg.Role == ChatRole.User && !string.IsNullOrWhiteSpace(msg.Text)))
            Add(MafTypeMapper.EnsureProviderMessageId(msg), "user", msg.Text);
        var userMessages = turn.Count;
        foreach (var msg in responseMessages.Where(msg => !string.IsNullOrWhiteSpace(msg.Text)))
            Add(MafTypeMapper.TryGetProviderMessageId(msg) ?? _idGenerator.GenerateId(), MafTypeMapper.ToInternalRole(msg.Role), msg.Text);
        // The reply's messages, as the span has always counted them; the whole turn beside it.
        span?.SetTag("memory.store.message_count", turn.Count - userMessages);
        span?.SetTag("memory.store.turn_message_count", turn.Count);
        if (turn.Count == 0) return turn;

        IReadOnlyList<Message> stored;
        try
        {
            stored = await _memoryService.AddMessagesAsync(turn, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Storing the turn's {Count} messages in one call failed for session {SessionId}; storing them one by one.",
                turn.Count, sessionId);
            var one = new List<Message>(turn.Count);
            foreach (var message in turn)
            {
                one.Add(await _memoryService.AddMessageWithIdAsync(sessionId, conversationId, message.Role, message.Content, message.MessageId,
                    cancellationToken: cancellationToken).ConfigureAwait(false));
            }
            return one;
        }
        var byId = stored.GroupBy(m => m.MessageId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        // RVW-REST-HOSTS (hosts-3): a message whose id another conversation already held was stored under that id
        // qualified by this conversation ("id@conversation", the store's rule); the turn, and its extraction's
        // provenance, follow the stored message, never the other conversation's.
        return turn.Select(m =>
            byId.TryGetValue(m.MessageId, out var persisted) ? persisted
            : byId.TryGetValue($"{m.MessageId}@{m.ConversationId}", out var qualified) ? qualified
            : m).ToList();
    }

    /// <summary>
    /// Persists the run's response messages, one node each, inside a <c>memory.store.messages</c> span.
    /// Extracted from <see cref="PerformStoreAsync"/> so the per-message loop is attributable in a trace
    /// without nesting a <c>using</c> block around the surrounding logic; behaviour is unchanged.
    /// </summary>
    private async Task<List<Message>> StoreResponseMessagesAsync(
        IEnumerable<ChatMessage> responseMessages,
        string sessionId,
        string conversationId,
        CancellationToken cancellationToken)
    {
        using var span = AgentMemoryDiagnostics.Source.StartActivity("memory.store.messages");
        var storedMessages = new List<Message>();

        foreach (var msg in responseMessages)
        {
            if (string.IsNullOrWhiteSpace(msg.Text)) continue;

            // When the underlying IChatClient stamps a provider-native MessageId on this response
            // message, persist it under a deterministic id (#89): if another persisting component
            // (e.g. Neo4jChatHistoryProvider, Neo4jChatMessageStore) configured on the same agent
            // observes the same response, it converges on this same :Message node instead of creating
            // a duplicate. Falls back to today's fresh-id behavior when absent (no regression).
            var providerId = MafTypeMapper.TryGetProviderMessageId(msg);
            var stored = providerId is not null
                ? await _memoryService
                    .AddMessageWithIdAsync(
                        sessionId, conversationId,
                        MafTypeMapper.ToInternalRole(msg.Role),
                        msg.Text, providerId,
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false)
                : await _memoryService
                    .AddMessageAsync(
                        sessionId, conversationId,
                        MafTypeMapper.ToInternalRole(msg.Role),
                        msg.Text,
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            storedMessages.Add(stored);
        }

        span?.SetTag("memory.store.message_count", storedMessages.Count);
        return storedMessages;
    }

    /// <remarks>
    /// <b>Protected so a derived provider shares this exact path rather than re-deriving it.</b>
    /// A second identity derivation is the same defect class as a second rendering path: it looks
    /// right, drifts quietly, and the drift shows up as a module retrieving another session's memory
    /// or none at all. Exposed to subclasses only — still not public surface.
    /// </remarks>
    protected (string sessionId, string conversationId, string? userId, string? applicationId) ExtractIds(
        AgentSession? session,
        AIAgent? agent)
    {
        MemoryIdentity identity;
        try
        {
            identity = session.GetMemoryIdentity(_agentOptions);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not extract identity from state bag.");
            identity = default;
        }

        // RVW-REST-HOSTS (hosts-2, hosts-4): the ambient owner when the session names none; an owner-qualified fallback session.
        return MemoryIdentityResolution.Resolve(identity, agent?.Id, _ownerContext?.UserId);
    }

    // Routes the memory store for this scope when an application_id is supplied and a writable store
    // context is registered (R1b). No-op otherwise. Scoped (not a bare assignment) so the value is
    // restored once this hook returns. Mutating a singleton context is only safe for one application per
    // host; register a scoped IMemoryStoreContext to route per request, or use MemoryOwnerScopingAgent
    // (#90) to guarantee the scope spans the complete invocation including the tool-calling loop.
    /// <summary>
    /// Re-enters EVERY ambient scope this provider's own retrieval runs inside.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>For a subclass that retrieves after <c>base.ProvideAIContextAsync</c> has returned.</b> Both
    /// scopes this provider uses are opened with <c>using</c> for the duration of the method that
    /// opens them, so by then both are disposed: retrieval outside them reads the DEFAULT store and
    /// the PREVIOUS owner. Nothing throws. A multi-tenant host is served another tenant's store, and
    /// owner isolation -- the property the whole scoping seam exists to provide -- silently does not
    /// hold for whatever the subclass retrieved.
    /// </para>
    /// <para>
    /// <b>One helper for both, deliberately, and the store-only one is private again.</b> This was
    /// first fixed by exposing the store scope alone; the owner scope beside it was missed, and a
    /// subclass re-entering half of them is in some ways worse off than one re-entering none, because
    /// the half that works makes the whole look handled. A single call cannot be half-used, and the
    /// next ambient scope added to this class belongs here rather than in a second accessor.
    /// </para>
    /// <para>
    /// Disposed in reverse order of opening, matching how the nested <c>using</c>s unwind.
    /// </para>
    /// </remarks>
    protected IDisposable? BeginRetrievalScopes(string? applicationId, string? userId)
    {
        var storeScope = ApplyStoreContext(applicationId);
        var ownerScope = _ownerContext?.BeginOwnerScope(userId);

        if (storeScope is null && ownerScope is null) return null;
        return new CompositeScope(ownerScope, storeScope);
    }

    /// <summary>Disposes the scopes it was given, innermost first.</summary>
    private sealed class CompositeScope(IDisposable? inner, IDisposable? outer) : IDisposable
    {
        public void Dispose()
        {
            // Innermost first, so the unwind matches nested `using`s. Both are attempted even if the
            // first throws -- leaving an ambient scope open would pin one owner or store onto
            // whatever ran next on this context, which is the failure this class exists to prevent.
            try
            {
                inner?.Dispose();
            }
            finally
            {
                outer?.Dispose();
            }
        }
    }

    private IDisposable? ApplyStoreContext(string? applicationId) =>
        applicationId is not null && _storeContext is IWritableMemoryStoreContext writable
            ? writable.BeginStoreScope(applicationId)
            : null;
}
