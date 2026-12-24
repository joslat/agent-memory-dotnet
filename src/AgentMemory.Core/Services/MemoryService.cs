using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AgentMemory.Abstractions.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Memory;

namespace AgentMemory.Core.Services;

/// <summary>
/// Facade service for all memory operations.
/// </summary>
internal sealed class MemoryService : IMemoryService
{
    private readonly IShortTermMemoryService _shortTerm;
    private readonly IMemoryContextAssembler _assembler;
    private readonly IMemoryExtractionPipeline _extraction;
    private readonly IEntityRepository _entityRepository;
    private readonly IFactRepository _factRepository;
    private readonly IPreferenceRepository _preferenceRepository;
    private readonly IEmbeddingOrchestrator _embeddingOrchestrator;
    private readonly IMemoryDecayService? _decayService;
    private readonly IConversationRepository? _conversationRepository;
    // Optional only for SemVer: this is a public constructor, and a required parameter would break every
    // host that builds a MemoryService by hand. DI always supplies it (ServiceCollectionExtensions
    // registers IMemoryIsolationPolicy unconditionally); DeltaRecallReachabilityTests asserts that.
    private readonly IMemoryIsolationPolicy? _isolationPolicy;
    // 30.12. Optional for the same SemVer reason as the policy above: a public constructor cannot gain
    // a required parameter. Null means the queue is unavailable and recall falls back to the inline or
    // deferred path, which is what every host had before.
    private readonly IMemoryAccessTracker? _accessTracker;
    private readonly MemoryOptions _options;
    private readonly IMessageRepository? _messageRepository;
    private readonly TimeProvider _clock;
    private readonly IIdGenerator _idGenerator;
    // 40.56. Optional for the SemVer reason above; DI supplies the rule-based router. Asked only when routing is on.
    private readonly IMemoryRouter? _router;
    private readonly Resolution.IdentityActivation? _identity;
    private readonly ILogger<MemoryService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="MemoryService"/> class.
    /// </summary>
    public MemoryService(
        IShortTermMemoryService shortTerm,
        IMemoryContextAssembler assembler,
        IMemoryExtractionPipeline extraction,
        IEntityRepository entityRepository,
        IFactRepository factRepository,
        IPreferenceRepository preferenceRepository,
        IEmbeddingOrchestrator embeddingOrchestrator,
        IOptions<MemoryOptions> options,
        TimeProvider clock,
        IIdGenerator idGenerator,
        ILogger<MemoryService> logger,
        IMemoryDecayService? decayService = null,
        IConversationRepository? conversationRepository = null,
        IMemoryIsolationPolicy? isolationPolicy = null,
        IMemoryAccessTracker? accessTracker = null,
        IMessageRepository? messageRepository = null,
        IMemoryRouter? router = null,
        Resolution.IdentityActivation? identity = null)
    {
        _messageRepository = messageRepository;
        _router = router;
        _identity = identity;
        ArgumentNullException.ThrowIfNull(shortTerm);
        ArgumentNullException.ThrowIfNull(assembler);
        ArgumentNullException.ThrowIfNull(extraction);
        ArgumentNullException.ThrowIfNull(entityRepository);
        ArgumentNullException.ThrowIfNull(factRepository);
        ArgumentNullException.ThrowIfNull(preferenceRepository);
        ArgumentNullException.ThrowIfNull(embeddingOrchestrator);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(idGenerator);
        ArgumentNullException.ThrowIfNull(logger);

        _shortTerm = shortTerm;
        _assembler = assembler;
        _extraction = extraction;
        _entityRepository = entityRepository;
        _factRepository = factRepository;
        _preferenceRepository = preferenceRepository;
        _embeddingOrchestrator = embeddingOrchestrator;
        _options = options.Value;
        _clock = clock;
        _idGenerator = idGenerator;
        _logger = logger;
        _decayService = decayService;
        _conversationRepository = conversationRepository;
        _isolationPolicy = isolationPolicy;
        _accessTracker = accessTracker;
    }

    /// <inheritdoc/>
    public async Task<RecallResult> RecallAsync(
        RecallRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        _logger.LogDebug("Recalling memory for session {SessionId}", request.SessionId);

        // Spans the complete recall — assembly, access tracking, and budgeting — so a trace has one
        // parent to attribute the per-category child spans to. Distinct from the `memory.recall` span
        // emitted by the opt-in InstrumentedMemoryService decorator, which wraps this method from
        // outside; both can be present without colliding.
        using var activity = AgentMemoryDiagnostics.Source.StartActivity("memory.recall.total");

        // 40.56. The router, when on, chooses the kinds this question reads; a statement reads nothing.
        var routed = RouteQuestion(request);
        if (routed is not null)
        {
            request = Restricted(request, routed);
            if (!routed.Recall) return Unrecalled(request, routed, activity);
        }

        // R4. A turn that names a past time is asking a bitemporal question, and until now no
        // conversational turn could reach RecallAsOfAsync at all. Resolution is deterministic and
        // biased hard toward returning null -- see TemporalQueryParser -- so the ordinary turn takes
        // exactly the path it always did.
        // The reference instant is the CALLER'S now when it supplies one. "Ten days ago" is measured
        // from when the turn was spoken, and for a replayed or backfilled transcript that is not
        // wall-clock -- resolving against the wrong now binds the query to a window the corpus cannot
        // contain, which returns nothing and reads as the feature not working.
        var temporalReference = request.TemporalReferenceTime ?? _clock.GetUtcNow();
        // A completed period takes precedence over a single inferred instant. Other windows
        // still use the existing look-ahead path. Explicit belief reads bypass both parsers.
        TimeWindow? historical = null;
        if (_options.ResolveHistoricalPeriods && _options.TemporalQueryClocks == TemporalQueryClocks.ValidTimeOnly
            && _factRepository is IPeriodFactRepository
            && MemoryContextAssembler.EffectiveRecall(request.Options, _options.Recall).BlendMode != RetrievalBlendMode.GraphRagOnly)
        {
            var text = request.Question ?? request.Query;
            historical = HistoricalPeriodParser.ResolveWindow(text, temporalReference);
            request = request with { HistoricalResolution = (text, request.TemporalReferenceTime, historical) };
        }
        var namesAWindow = historical is not null || MemoryContextAssembler.EffectiveRecall(request.Options, _options.Recall).TimeWindows
            && TemporalWindowParser.Resolve(request.Question ?? request.Query, temporalReference) is not null;
        if (_options.ResolveTemporalQueries
            && !namesAWindow
            && TemporalQueryParser.Resolve(request.Query, temporalReference) is { } asOf)
        {
            activity?.SetTag("memory.recall.resolved_as_of", asOf.ToString("O"));
            _logger.LogDebug(
                "Query names a past time ({AsOf}); recalling bitemporally instead of against now.", asOf);
            // WHICH clocks is a real choice and the two mistakes are not symmetric. "What did I buy ten
            // days ago" asks about the world then using everything known now; "what did I think back in
            // March" asks about belief then. The parser cannot separate them, so the default is the
            // survivable error: applying today's corrections to a past question is usually wanted,
            // whereas binding the transaction clock excludes every row created after the instant -- and
            // created_at is INGESTION time on any host that imported its history, so that host recalls
            // an empty context, silently, for every past question. Belief reconstruction is opt-in.
            var bindsTransactionClock = _options.TemporalQueryClocks == TemporalQueryClocks.ValidAndTransactionTime;
            var systemAsOf = bindsTransactionClock ? asOf : temporalReference;
            request = WithoutLiveOnlyDetails(request, activity);
            return await RecallAsOfCoreAsync(
                    request, asOf, systemAsOf, activity, cancellationToken, resolvedFromQuery: asOf,
                    transactionClockIsNow: !bindsTransactionClock, routed: routed)
                .ConfigureAwait(false);
        }

        var context = await _assembler.AssembleContextAsync(request, cancellationToken).ConfigureAwait(false);

        // Update access timestamps for recalled long-term memories. Awaited by default so failures and
        // cancellation are observed; the method itself is resilient and logs internally.
        if (_decayService is not null)
        {
            // 30.12. The queue wins when both are set: it is the same optimisation done safely, and a
            // host that turned on the older option and then adopted this one should get the safe path
            // rather than two writers racing over the same stamps.
            if (_options.UseAccessTrackingQueue && _accessTracker is not null)
            {
                // DRT-5b (T-3): the read time is the context's, as on the awaited path. T-10: the recall reports what it
                // handed over in the span the awaited write has, so telemetry and the perf gate see each recall's reads.
                using var tracking = AgentMemoryDiagnostics.Source.StartActivity("memory.recall.access_tracking");
                var nodes = CollectAccessedNodes(context);
                tracking?.SetTag("memory.access_tracking.items", nodes.Count);
                tracking?.SetTag("memory.access_tracking.mode", "queued");
                _accessTracker.Track(nodes, context.AssembledAtUtc);
            }
            else if (_options.DeferAccessTracking)
            {
                // 2.4. Bookkeeping the caller is not waiting for: it feeds decay and retention, and
                // nothing in the returned context depends on it.
                //
                // CancellationToken.None, NOT the request's token. That token is cancelled as soon as
                // the response completes, so passing it through would cancel the very write being
                // deferred -- an option that reads as enabled and does nothing.
                //
                // The task is deliberately not awaited and deliberately not discarded silently: the
                // continuation is what keeps a deferred failure from being an unobserved exception.
                _ = UpdateAccessTimestampsAsync(context, CancellationToken.None)
                    .ContinueWith(
                        task => _logger.LogWarning(
                            task.Exception,
                            "Deferred access tracking failed after recall returned. If this is an "
                            + "ObjectDisposedException, the host's DI scope was disposed before the "
                            + "write completed -- MemoryOptions.DeferAccessTracking is unsafe for a "
                            + "request-scoped host."),
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted,
                        TaskScheduler.Default);
            }
            else
            {
                await UpdateAccessTimestampsAsync(context, cancellationToken).ConfigureAwait(false);
            }
        }

        int totalItems = context.RecentMessages.Items.Count
            // EVIDENCE-EDITOR: counted for the formatter's zero-items early return, as the reminders below are; empty unless
            // the editor ran.
            + context.EditedEvidence.Count
            + context.RelevantMessages.Items.Count
            + context.RelevantEntities.Items.Count
            + context.RelevantPreferences.Items.Count
            + context.RelevantFacts.Items.Count
            + context.SimilarTraces.Items.Count
            // 30.7. Counted, because the formatter's zero-items early return reads this: a recall whose
            // ONLY content is a volunteered reminder would otherwise render nothing at all, which is
            // exactly the shape of the procedural-tier defect -- a section populated, counted nowhere,
            // and invisible on the surface that renders it.
            + context.DueFacts.Items.Count
            + context.ExpiringFacts.Items.Count
            // The look-ahead sections, for the same reason: a recall whose only content is what is coming up must
            // still render.
            + context.UpcomingFacts.Items.Count
            + context.WindowFacts.Items.Count
            + context.OverlappingFacts.Items.Count
            // 30.8, same reason: a recall whose only content is "I used to know things about X"
            // would otherwise hit the formatter's zero-items early return and render nothing -- which
            // is precisely the recall where saying so matters most.
            + context.ForgottenTopics.Count;

        int estimatedChars =
            context.RecentMessages.Items.Sum(m => m.Content.Length)
            + context.RelevantMessages.Items.Sum(m => m.Content.Length)
            + context.RelevantEntities.Items.Sum(e => (e.Name?.Length ?? 0) + (e.Description?.Length ?? 0))
            + context.RelevantPreferences.Items.Sum(p => p.PreferenceText.Length)
            + context.RelevantFacts.Items.Sum(f => f.Subject.Length + f.Predicate.Length + f.Object.Length)
            // The look-ahead sections render too, so they count (empty unless their flags ran).
            + context.WindowFacts.Items.Concat(context.UpcomingFacts.Items).Concat(context.OverlappingFacts.Items)
                .Sum(f => f.Subject.Length + f.Predicate.Length + f.Object.Length)
            + context.SimilarTraces.Items.Sum(t => t.Task.Length)
            + (context.GraphRagContext?.Length ?? 0);

        var budget = _options.ContextBudget;
        int? estimatedTokens = null;
        if (budget.MaxTokens.HasValue)
            estimatedTokens = estimatedChars / 4;

        if (activity is not null)
        {
            activity.SetTag("memory.recall.items", totalItems);
            activity.SetTag("memory.recall.chars", estimatedChars);
            activity.SetTag("memory.recall.truncated", context.Truncated);

            // Per-category counts, not just the total. A total alone cannot distinguish "recall is
            // working" from "one category silently returned nothing" — which is exactly the failure a
            // similarity threshold or a missing index produces, and it is invisible in an aggregate.
            activity.SetTag("memory.recall.recent", context.RecentMessages.Items.Count);
            activity.SetTag("memory.recall.relevant", context.RelevantMessages.Items.Count);
            activity.SetTag("memory.recall.entities", context.RelevantEntities.Items.Count);
            activity.SetTag("memory.recall.facts", context.RelevantFacts.Items.Count);
            activity.SetTag("memory.recall.preferences", context.RelevantPreferences.Items.Count);
            activity.SetTag("memory.recall.traces", context.SimilarTraces.Items.Count);
        }

        context = context with { Route = RoutePlan(request, context, validAsOf: null, knownAsOf: null, fromQuestion: false, routed) };
        EmitRoute(activity, context.Route);

        return new RecallResult
        {
            Context = context,
            TotalItemsRetrieved = totalItems,
            EstimatedTokenCount = estimatedTokens,
            Truncated = context.Truncated,
            // RecallOptions.LatencyBudget documents this key; it was set on the context and never here (fixed in 2.0.0).
            Metadata = context.LatencyBudgetExceeded
                ? new Dictionary<string, object> { ["latencyBudgetExceeded"] = true }
                : new Dictionary<string, object>(),
        };
    }

    /// <summary>PLAN 40.20: the four routing decisions this recall made, side by side.</summary>
    private MemoryRoutePlan RoutePlan(
        RecallRequest request, MemoryContext context, DateTimeOffset? validAsOf, DateTimeOffset? knownAsOf, bool fromQuestion,
        MemoryRoute? routed = null)
    {
        var recall = MemoryContextAssembler.EffectiveRecall(request.Options, _options.Recall);
        return new MemoryRoutePlan
        {
            Recall = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["facts"] = recall.MaxFacts,
                ["entities"] = recall.MaxEntities,
                ["preferences"] = recall.MaxPreferences,
                ["relationships"] = recall.MaxRelationships,
                ["relevant_messages"] = recall.MaxRelevantMessages,
                ["recent_messages"] = recall.MaxRecentMessages,
                ["traces"] = recall.MaxTraces,
            },
            Time = validAsOf is null ? MemoryRoutePlan.TimeNow : fromQuestion ? MemoryRoutePlan.TimeFromQuestion : MemoryRoutePlan.TimeRequested,
            ValidAsOf = validAsOf,
            KnownAsOf = knownAsOf,
            Split = context.FanOutReport?.GateFired == true,
            SplitRules = context.FanOutReport?.FiredRules ?? [],
            SubQueries = context.FanOutReport?.SubQueries.Count ?? 0,
            BudgetMaxTokens = _options.ContextBudget.MaxTokens,
            BudgetMaxCharacters = _options.ContextBudget.MaxCharacters,
            Truncated = context.Truncated,
            Routed = routed,
        };
    }

    /// <summary>40.56: the router's route for this request, or null when routing is off (every kind is read).</summary>
    private MemoryRoute? RouteQuestion(RecallRequest request)
    {
        if (!_options.Routing.Enabled || _router is null) return null;
        using var span = AgentMemoryDiagnostics.Source.StartActivity(MemoryTelemetry.RouteSpan);
        var route = _router.Route(request.Question ?? request.Query);
        span?.SetTag(MemoryTelemetry.RouteKinds, route.Recall ? string.Join(",", route.Kinds) : "none");
        return route;
    }

    /// <summary>
    /// R2, restrict only: a kind the router did not choose gets cap 0, a chosen kind keeps the configured cap. Applied to the
    /// effective caps (a request on the shared default reads the host's configured ones), so routing never reverts a host's
    /// caps to the library's. Recent messages, traces and due items are not routed.
    /// </summary>
    internal static RecallRequest Restricted(RecallRequest request, MemoryRoute route, RecallOptions configured)
    {
        var caps = MemoryContextAssembler.EffectiveRecall(request.Options, configured);
        bool Reads(string kind) => route.Recall && route.Kinds.Contains(kind);
        return request with
        {
            Options = caps with
            {
                MaxFacts = Reads(MemoryRoute.Facts) ? caps.MaxFacts : 0,
                MaxEntities = Reads(MemoryRoute.Graph) ? caps.MaxEntities : 0,
                MaxRelationships = Reads(MemoryRoute.Graph) ? caps.MaxRelationships : 0,
                MaxGraphRagItems = Reads(MemoryRoute.Graph) ? caps.MaxGraphRagItems : 0,
                MaxPreferences = Reads(MemoryRoute.Preferences) ? caps.MaxPreferences : 0,
                MaxRelevantMessages = Reads(MemoryRoute.Messages) ? caps.MaxRelevantMessages : 0,
            },
        };
    }

    private RecallRequest Restricted(RecallRequest request, MemoryRoute route) => Restricted(request, route, _options.Recall);

    /// <summary>A question the router sends nowhere: an empty context, with the route on its plan.</summary>
    private RecallResult Unrecalled(RecallRequest request, MemoryRoute routed, System.Diagnostics.Activity? activity)
    {
        var context = new MemoryContext { SessionId = request.SessionId, AssembledAtUtc = _clock.GetUtcNow() };
        context = context with { Route = RoutePlan(request, context, validAsOf: null, knownAsOf: null, fromQuestion: false, routed) };
        EmitRoute(activity, context.Route);
        return new RecallResult { Context = context, TotalItemsRetrieved = 0, EstimatedTokenCount = 0 };
    }

    /// <summary>The plan as one <c>memory.route.plan</c> event, so a trace reads the four decisions together.</summary>
    private static void EmitRoute(System.Diagnostics.Activity? activity, MemoryRoutePlan? route)
    {
        if (activity is null || route is null) return;
        var tags = new System.Diagnostics.ActivityTagsCollection
        {
            [MemoryTelemetry.RouteRecall] = string.Join(",", route.Recall.Where(pair => pair.Value > 0).Select(pair => $"{pair.Key}:{pair.Value}")),
            [MemoryTelemetry.RouteTime] = route.Time,
            [MemoryTelemetry.RouteFanOutFired] = route.Split,
            [MemoryTelemetry.RouteFanOutLegs] = route.SubQueries,
            [MemoryTelemetry.RouteBudgetTruncated] = route.Truncated,
        };
        if (route.ValidAsOf is { } validAsOf) tags[MemoryTelemetry.RouteTemporalAsOf] = validAsOf.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        if (route.KnownAsOf is { } knownAsOf) tags[MemoryTelemetry.RouteTemporalKnownAsOf] = knownAsOf.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        if (route.SplitRules.Count > 0) tags[MemoryTelemetry.RouteFanOutRules] = string.Join(",", route.SplitRules);
        if (route.BudgetMaxTokens is { } maxTokens) tags[MemoryTelemetry.RouteBudgetMaxTokens] = maxTokens;
        if (route.BudgetMaxCharacters is { } maxCharacters) tags[MemoryTelemetry.RouteBudgetMaxCharacters] = maxCharacters;
        if (route.Routed is { } routed) tags[MemoryTelemetry.RouteKinds] = routed.Recall ? string.Join(",", routed.Kinds) : "none";
        activity.AddEvent(new System.Diagnostics.ActivityEvent(MemoryTelemetry.RoutePlanEvent, tags: tags));
    }

    /// <inheritdoc/>
    public async Task<RecallResult> RecallAsOfAsync(
        RecallRequest request,
        DateTimeOffset asOf,
        DateTimeOffset? systemAsOf = null,
        CancellationToken cancellationToken = default)
    {
        // The same parent span as RecallAsync, so the route plan lands on memory.recall.total for a direct as-of
        // call too (the MCP tool memory_recall_as_of is one), never on whatever span happens to be ambient.
        using var activity = AgentMemoryDiagnostics.Source.StartActivity("memory.recall.total");
        ArgumentNullException.ThrowIfNull(request);
        var routed = RouteQuestion(request);
        if (routed is not null)
        {
            request = Restricted(request, routed);
            if (!routed.Recall) return Unrecalled(request, routed, activity);
        }
        // Single-clock recall == bitemporal recall with both clocks equal (D6): default systemAsOf to asOf.
        return await RecallAsOfCoreAsync(request, asOf, systemAsOf ?? asOf, activity, cancellationToken, routed: routed).ConfigureAwait(false);
    }

    /// <summary>
    /// IKB-TIER2-CONFIRM (22 Nov 2026): the temporal route turns a live request into an as-of one, and the as-of assembler
    /// refuses <see cref="RecallOptions.EventDetails"/> and <see cref="RecallOptions.PersonDetails"/> (they expand identity
    /// as it is now and have no as-of form). Every tier 2 run lost its whole context to that on "which Córdoba am I flying
    /// to in May?". A request the route made as-of drops the two and says so on the span; a caller who asks for as-of with
    /// them still gets the refusal.
    /// </summary>
    private RecallRequest WithoutLiveOnlyDetails(RecallRequest request, System.Diagnostics.Activity? activity)
    {
        var effective = MemoryContextAssembler.EffectiveRecall(request.Options, _options.Recall);
        if (effective.EventDetails != true && effective.PersonDetails != true) return request;
        activity?.SetTag("memory.recall.as_of_without",
            string.Join(',', new[] { effective.EventDetails == true ? "event_details" : null, effective.PersonDetails == true ? "person_details" : null }
                .Where(name => name is not null)));
        _logger.LogDebug("The question names a past time; event and person details apply to live recall only and are left out.");
        return request with { Options = effective with { EventDetails = false, PersonDetails = false } };
    }

    private async Task<RecallResult> RecallAsOfCoreAsync(
        RecallRequest request,
        DateTimeOffset validAsOf,
        DateTimeOffset systemAsOf,
        System.Diagnostics.Activity? activity,
        CancellationToken cancellationToken = default,
        DateTimeOffset? resolvedFromQuery = null,
        bool transactionClockIsNow = false,
        MemoryRoute? routed = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        _logger.LogDebug(
            "Recalling memory for session {SessionId} validAsOf {ValidAsOf} systemAsOf {SystemAsOf}",
            request.SessionId, validAsOf, systemAsOf);
        var context = await _assembler.AssembleContextAsOfAsync(request, validAsOf, systemAsOf, cancellationToken).ConfigureAwait(false);

        // Stamped only on the auto-routed path, so a caller can tell "the parser fired" from "I asked
        // for a date". Without that distinction, enabling query-time resolution and observing nothing
        // is indistinguishable from it never having been reached.
        if (resolvedFromQuery is { } resolved)
            context = context with { ResolvedTemporalAsOf = resolved };
        // KnownAsOf is "when not now": a question routed on the valid clock alone reads the transaction clock at the
        // caller's now, which the plan leaves out rather than report as a moment someone asked for.
        context = context with
        {
            Route = RoutePlan(request, context, validAsOf, transactionClockIsNow ? null : systemAsOf, fromQuestion: resolvedFromQuery is not null, routed),
        };
        EmitRoute(activity, context.Route);

        // Count every populated section so TotalItemsRetrieved matches the documented "across all sections"
        // contract and the live RecallAsync path. SimilarTraces and (B-6) RelevantMessages are populated on the as-of
        // path too, so both are included.
        int totalItems = context.RecentMessages.Items.Count
            // EVIDENCE-EDITOR: counted for the formatter's zero-items early return, as the reminders below are; empty unless
            // the editor ran.
            + context.EditedEvidence.Count
            + context.RelevantMessages.Items.Count
            + context.RelevantEntities.Items.Count
            + context.RelevantPreferences.Items.Count
            + context.RelevantFacts.Items.Count
            + context.SimilarTraces.Items.Count;

        return new RecallResult
        {
            Context = context,
            TotalItemsRetrieved = totalItems,
            Truncated = context.Truncated,
            // "asOf" retained as the valid-time alias for backward compatibility; both clocks recorded.
            Metadata = new Dictionary<string, object>
            {
                ["asOf"] = validAsOf,
                ["validAsOf"] = validAsOf,
                ["systemAsOf"] = systemAsOf
            }
        };
    }

    /// <inheritdoc/>
    public async Task<Message> AddMessageAsync(
        string sessionId,
        string conversationId,
        string role,
        string content,
        IReadOnlyDictionary<string, object>? metadata = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        ArgumentNullException.ThrowIfNull(content);

        var message = new Message
        {
            MessageId = _idGenerator.GenerateId(),
            SessionId = sessionId,
            ConversationId = conversationId,
            Role = role,
            Content = content,
            TimestampUtc = _clock.GetUtcNow(),
            Metadata = metadata ?? new Dictionary<string, object>()
        };

        return await _shortTerm.AddMessageAsync(message, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<Message> AddMessageWithIdAsync(
        string sessionId,
        string conversationId,
        string role,
        string content,
        string messageId,
        IReadOnlyDictionary<string, object>? metadata = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        ArgumentNullException.ThrowIfNull(content);

        var message = new Message
        {
            MessageId = messageId,
            SessionId = sessionId,
            ConversationId = conversationId,
            Role = role,
            Content = content,
            TimestampUtc = _clock.GetUtcNow(),
            Metadata = metadata ?? new Dictionary<string, object>()
        };

        return await _shortTerm.AddMessageAsync(message, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<Message>> AddMessagesAsync(
        IEnumerable<Message> messages,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return _shortTerm.AddMessagesAsync(messages, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<ExtractionResult> ExtractAndPersistAsync(
        ExtractionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Extraction.ExtractionInputValidation.Validate(request);
        _logger.LogDebug("Extracting and persisting memory for session {SessionId}", request.SessionId);

        // 37.4. A turn that only asks waits, stored, for the owner's next turn that tells something (in any session: a
        // session that ends on a question is taken along by the next one). Held for the owner, never another's.
        IReadOnlyList<string> released = [];
        if (request.DeferIfOnlyAsking && _messageRepository is not null && request.Messages.Count > 0)
        {
            var heldFor = !string.IsNullOrWhiteSpace(request.UserId) ? "owner:" + request.UserId : "session:" + request.SessionId;
            try
            {
                var max = Math.Max(1, _options.Extraction.MaxDeferredTurns);
                // Turns are counted as the user's messages; read generously so no waiting message is left unread.
                var waiting = await _messageRepository.GetExtractionDeferredAsync(heldFor, max * 8, cancellationToken)
                    .ConfigureAwait(false);
                var ids = request.Messages.Select(message => message.MessageId).ToHashSet(StringComparer.Ordinal);
                var held = waiting.Where(message => !ids.Contains(message.MessageId)).ToList();
                var heldTurns = held.Count(message => string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase));
                if (Extraction.ExtractionNoveltyGate.OnlyAsks(request.Messages) && heldTurns + 1 < max)
                {
                    await _messageRepository.SetExtractionDeferredAsync(ids, heldFor, cancellationToken).ConfigureAwait(false);
                    _logger.LogDebug("Extraction deferred: the turn only asks ({Waiting} turn(s) now waiting in session {SessionId}).",
                        held.Count + 1, request.SessionId);
                    return new ExtractionResult
                    {
                        Metadata = new Dictionary<string, object> { [DeferredMetadataKey] = true },
                    };
                }
                if (held.Count > 0)
                {
                    // What waited was said first: it comes first, as targets, never as context.
                    released = [.. held.Select(message => message.MessageId)];
                    request = request with { Messages = [.. held, .. request.Messages] };
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                // The store cannot hold a turn (not supported, or failing now): extract it now, as before. Never lost.
                if (ex is not NotSupportedException)
                    _logger.LogWarning(ex, "Deferring or releasing turns failed for {HeldFor}; the turn is extracted now.", heldFor);
                released = [];
            }
        }

        // The private turn reader must authorize the window before loading any context.
        if (_identity?.OwnerOnlyConversationEvidence == true && request.InputMode == ExtractionInputMode.ConversationTurn)
        {
            if (_extraction is not MemoryExtractionPipeline pipeline || !pipeline.ReadsOwnedTurn(request))
                throw new InvalidOperationException("Private conversation evidence requires the built-in extraction pipeline.");
        }
        else
            request = await WithExtractionContextAsync(request, cancellationToken).ConfigureAwait(false);
        var result = await _extraction.ExtractAsync(request, cancellationToken).ConfigureAwait(false);

        // Unmarked only once extracted: a failed extraction leaves them waiting for the next telling turn.
        if (released.Count > 0 && result.Status != IngestionStatus.Failed)
        {
            try
            {
                await _messageRepository!.SetExtractionDeferredAsync(released, heldFor: null, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not unmark {Count} extracted turn(s) in session {SessionId}; they may be extracted again.",
                    released.Count, request.SessionId);
            }
        }
        return result;
    }

    /// <summary>37.4. Result metadata key set (true) when a turn was held for later extraction.</summary>
    internal const string DeferredMetadataKey = ExtractionResult.DeferredMetadataKey;

    /// <summary>
    /// Attaches the preceding turns an extractor may read to resolve references (E2).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Filled in <b>here</b> rather than at each call site because this is the one chokepoint every
    /// incremental extraction passes through — the Agent Framework provider, the Microsoft memory
    /// facade and the MCP ingest tool all arrive at this method. Resolving it per caller would make
    /// the window depend on which host was used, which is the failure this codebase has hit
    /// repeatedly: a setting only some components respect is worse than no setting.
    /// </para>
    /// <para>
    /// An explicitly supplied context always wins — a caller that knows the conversation better than
    /// a recency query does should not be second-guessed.
    /// </para>
    /// </remarks>
    private async Task<ExtractionRequest> WithExtractionContextAsync(
        ExtractionRequest request,
        CancellationToken cancellationToken)
    {
        // ILC-25: while evidence-based identity runs it reads at least its own context turns (IdentityResolutionOptions.ContextTurns).
        var wanted = _identity?.ContextTurns(_options.Extraction.ExtractionContextTurns) ?? _options.Extraction.ExtractionContextTurns;
        if (wanted <= 0
            || request.ContextMessages.Count > 0
            || request.Messages.Count == 0)
        {
            return request;
        }

        var targetIds = request.Messages.Select(m => m.MessageId).ToHashSet(StringComparer.Ordinal);

        // Over-fetch by the batch size: the most recent stored messages usually ARE the batch, so
        // asking for exactly N would return N turns of which most are excluded and leave the window
        // short without reporting it.
        var recent = await _shortTerm.GetRecentMessagesAsync(
            request.SessionId, wanted + request.Messages.Count, cancellationToken).ConfigureAwait(false);

        // The batch itself is never context. Its turns are the targets, and a message appearing in
        // both would be handed to the model twice -- once as "do not extract from this".
        // And only what came BEFORE them: extracted after the turn (ExtractInBackground), the newest
        // stored messages can be LATER turns, and references would resolve against the future.
        // Up to the LAST target: turns that waited (37.4) come first among the targets, and what was said between them
        // and the turn that released them (the agent's replies) is exactly the context that resolves them.
        var latestTarget = request.Messages.Max(m => m.TimestampUtc);
        var context = recent
            .Where(m => !targetIds.Contains(m.MessageId) && m.TimestampUtc <= latestTarget)
            .TakeLast(wanted)
            .ToList();

        if (context.Count == 0) return request;

        _logger.LogDebug(
            "Extraction window: {Targets} target turn(s) with {Context} turn(s) of read-only context (E2).",
            request.Messages.Count, context.Count);

        return request with { ContextMessages = context };
    }

    /// <inheritdoc/>
    public Task ClearSessionAsync(
        string sessionId,
        string? ownerId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        _logger.LogDebug("Clearing session {SessionId}, owner={Owner}", sessionId, ownerId);
        return _shortTerm.ClearSessionAsync(sessionId, ownerId, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task ExtractFromSessionAsync(
        string sessionId,
        string? userId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        _logger.LogDebug("Retroactive extraction for session {SessionId}, owner={Owner}", sessionId, userId);

        // Must use the uncapped, chronological session fetch: routing this through GetRecentMessagesAsync
        // would silently clamp to MaxMessagesPerQuery (default 100) and drop the oldest messages of a long
        // session, so the bulk of its knowledge would never be extracted.
        var messages = await _shortTerm.GetAllSessionMessagesAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (messages.Count == 0)
        {
            _logger.LogDebug("No messages found for session {SessionId} — skipping extraction.", sessionId);
            return;
        }

        await _extraction.ExtractAsync(
            new ExtractionRequest { Messages = messages, SessionId = sessionId, UserId = userId },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task ExtractFromConversationAsync(
        string conversationId,
        string? userId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        _logger.LogDebug("Retroactive extraction for conversation {ConversationId}, owner={Owner}", conversationId, userId);

        var messages = await _shortTerm.GetConversationMessagesAsync(conversationId, cancellationToken).ConfigureAwait(false);
        if (messages.Count == 0)
        {
            _logger.LogDebug("No messages found for conversation {ConversationId} — skipping extraction.", conversationId);
            return;
        }

        // R1: when the caller doesn't supply an owner, derive it from the conversation's stored owner
        // (Conversation.UserId) so retroactive extraction of an owned conversation is owner-stamped
        // rather than persisted as shared/global. Requires the conversation repository to be available;
        // when it isn't (graph-less/test setups), fall back to the explicit userId (or null = shared).
        var ownerId = userId;
        if (string.IsNullOrEmpty(ownerId) && _conversationRepository is not null)
        {
            var conversation = await _conversationRepository.GetByIdAsync(conversationId, cancellationToken).ConfigureAwait(false);
            ownerId = conversation?.UserId;
        }

        var sessionId = messages[0].SessionId;
        await _extraction.ExtractAsync(
            new ExtractionRequest { Messages = messages, SessionId = sessionId, UserId = ownerId },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<int> GenerateEmbeddingsBatchAsync(
        MemoryNodeKind nodeKind,
        int batchSize = 100,
        CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Batch embedding generation for {NodeKind}, batchSize={BatchSize}", nodeKind, batchSize);

        return nodeKind switch
        {
            MemoryNodeKind.Entity     => await BackfillEntityEmbeddingsAsync(batchSize, cancellationToken).ConfigureAwait(false),
            MemoryNodeKind.Fact       => await BackfillFactEmbeddingsAsync(batchSize, cancellationToken).ConfigureAwait(false),
            MemoryNodeKind.Preference => await BackfillPreferenceEmbeddingsAsync(batchSize, cancellationToken).ConfigureAwait(false),
            _ => throw new ArgumentOutOfRangeException(nameof(nodeKind), nodeKind, "Unknown MemoryNodeKind.")
        };
    }

    private async Task<int> BackfillEntityEmbeddingsAsync(int batchSize, CancellationToken cancellationToken)
    {
        int total = 0;
        PagedResult<Entity> page;
        do
        {
            page = await _entityRepository.GetPageWithoutEmbeddingAsync(batchSize, cancellationToken).ConfigureAwait(false);
            int embeddedThisPage = 0;
            foreach (var entity in page.Items)
            {
                var embedding = await _embeddingOrchestrator.EmbedEntityAsync(entity.Name, cancellationToken).ConfigureAwait(false);
                await _entityRepository.UpdateEmbeddingAsync(entity.EntityId, embedding, cancellationToken).ConfigureAwait(false);
                // Count only nodes actually updated: the repo skips persisting an empty (degraded) embedding,
                // so a skipped node must not inflate the "nodes updated" return value.
                if (embedding.Length > 0) { total++; embeddedThisPage++; }
            }

            if (StalledOnPage(page.Items.Count, embeddedThisPage, "Entity")) break;
        } while (page.HasNextPage);

        _logger.LogInformation("Back-filled embeddings for {Count} Entity nodes.", total);
        return total;
    }

    private async Task<int> BackfillFactEmbeddingsAsync(int batchSize, CancellationToken cancellationToken)
    {
        int total = 0;
        PagedResult<Fact> page;
        do
        {
            page = await _factRepository.GetPageWithoutEmbeddingAsync(batchSize, cancellationToken).ConfigureAwait(false);
            int embeddedThisPage = 0;
            foreach (var fact in page.Items)
            {
                var embedding = await _embeddingOrchestrator.EmbedFactAsync(fact.Subject, fact.Predicate, fact.Object, cancellationToken).ConfigureAwait(false);
                await _factRepository.UpdateEmbeddingAsync(fact.FactId, embedding, cancellationToken).ConfigureAwait(false);
                // Count only nodes actually updated (the repo skips persisting an empty/degraded embedding).
                if (embedding.Length > 0) { total++; embeddedThisPage++; }
            }

            if (StalledOnPage(page.Items.Count, embeddedThisPage, "Fact")) break;
        } while (page.HasNextPage);

        _logger.LogInformation("Back-filled embeddings for {Count} Fact nodes.", total);
        return total;
    }

    private async Task<int> BackfillPreferenceEmbeddingsAsync(int batchSize, CancellationToken cancellationToken)
    {
        int total = 0;
        PagedResult<Preference> page;
        do
        {
            page = await _preferenceRepository.GetPageWithoutEmbeddingAsync(batchSize, cancellationToken).ConfigureAwait(false);
            int embeddedThisPage = 0;
            foreach (var pref in page.Items)
            {
                var embedding = await _embeddingOrchestrator.EmbedPreferenceAsync(pref.PreferenceText, cancellationToken).ConfigureAwait(false);
                await _preferenceRepository.UpdateEmbeddingAsync(pref.PreferenceId, embedding, cancellationToken).ConfigureAwait(false);
                // Count only nodes actually updated (the repo skips persisting an empty/degraded embedding).
                if (embedding.Length > 0) { total++; embeddedThisPage++; }
            }

            if (StalledOnPage(page.Items.Count, embeddedThisPage, "Preference")) break;
        } while (page.HasNextPage);

        _logger.LogInformation("Back-filled embeddings for {Count} Preference nodes.", total);
        return total;
    }

    // Forward-progress guard for the predicate-paged backfill loops (GetPageWithoutEmbedding has no cursor:
    // it re-selects `WHERE embedding IS NULL LIMIT n`). A node only leaves that set once it acquires a
    // non-empty embedding; the orchestrator degrades to an EMPTY vector on generation failure and the repo
    // deliberately skips writing an empty embedding (keeping the node re-queueable). So if a page returns
    // nodes but NONE were embedded, the remaining null nodes are un-embeddable this run (bad key / dimension
    // mismatch / provider outage) — stop instead of looping forever on the identical page.
    private bool StalledOnPage(int pageItemCount, int embeddedThisPage, string label)
    {
        if (pageItemCount > 0 && embeddedThisPage == 0)
        {
            _logger.LogWarning(
                "Embedding back-fill for {Label} made no progress on a page of {Count} node(s) — embedding " +
                "generation is failing; stopping the back-fill to avoid an unbounded retry loop.",
                label, pageItemCount);
            return true;
        }
        return false;
    }

    /// <summary>
    /// The entity/fact/preference ids one recall touched (30.12).
    /// </summary>
    /// <remarks>
    /// Extracted so the queued path and the inline path build the identical list from the identical
    /// sections. Two copies of "which nodes did this recall touch" is how one path quietly stops
    /// counting a section the other still counts, and the symptom would be a decay curve that differs by
    /// which flag a host set.
    /// </remarks>
    internal static List<(string NodeId, MemoryNodeKind NodeKind)> CollectAccessedNodes(MemoryContext context)
    {
        var nodes = new List<(string NodeId, MemoryNodeKind NodeKind)>(
            context.RelevantEntities.Items.Count
            + context.RelevantFacts.Items.Count
            + context.RelevantPreferences.Items.Count);

        foreach (var entity in context.RelevantEntities.Items)
            nodes.Add((entity.EntityId, MemoryNodeKind.Entity));

        foreach (var fact in context.RelevantFacts.Items)
            nodes.Add((fact.FactId, MemoryNodeKind.Fact));

        // A fact recalled in a look-ahead section was recalled: it is moved out of RelevantFacts, so without this it would
        // stop counting as accessed and decay as if never read. Each fact once. Empty sections add nothing.
        var seen = context.RelevantFacts.Items.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
        foreach (var fact in context.WindowFacts.Items.Concat(context.UpcomingFacts.Items).Concat(context.OverlappingFacts.Items))
        {
            if (seen.Add(fact.FactId)) nodes.Add((fact.FactId, MemoryNodeKind.Fact));
        }

        foreach (var pref in context.RelevantPreferences.Items)
            nodes.Add((pref.PreferenceId, MemoryNodeKind.Preference));

        return nodes;
    }

    private async Task UpdateAccessTimestampsAsync(MemoryContext context, CancellationToken cancellationToken)
    {
        // Spanned separately from the rest of recall because this is a WRITE burst on the pre-model read
        // path: one update per recalled entity/fact/preference, each its own transaction in the Neo4j
        // adapter. At shipped RecallOptions defaults that is up to 25 write transactions before the model
        // is invoked. The span makes that cost attributable instead of hiding inside total recall time.
        using var activity = AgentMemoryDiagnostics.Source.StartActivity("memory.recall.access_tracking");
        try
        {
            // One batched call rather than one call per recalled item. The previous form fanned out into
            // a task per item, and the Neo4j adapter turned each into its own session and write
            // transaction — measured at 25 write transactions per default recall, all awaited before the
            // model was invoked. The batch API is a default interface method that falls back to exactly
            // that loop, so an implementation which cannot batch is unaffected.
            var nodes = CollectAccessedNodes(context);

            activity?.SetTag("memory.access_tracking.items", nodes.Count);
            activity?.SetTag("memory.access_tracking.mode", "awaited");

            // DRT-5b (T-2, T-3): a store that records reads with their time is given the context's, so the awaited write
            // stores what the queue would: read_at is the recall's AssembledAtUtc, not the moment of the write.
            if (nodes.Count > 0 && _decayService is IMemoryReadRecorder recorder)
                await recorder.RecordReadsAsync([new MemoryRead(nodes, context.AssembledAtUtc)], cancellationToken).ConfigureAwait(false);
            else if (nodes.Count > 0)
                await _decayService!.UpdateAccessTimestampsAsync(nodes, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to update access timestamps for recalled memories");
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// <b>The upper bound is read from the clock ONCE</b> and passed to all three repositories, then
    /// handed back as <c>TakenAtUtc</c>. That is what makes consecutive deltas partition time exactly:
    /// a write landing during the read with <c>created_at &gt; until</c> falls into the NEXT delta
    /// rather than being lost to read skew. Reading the clock per repository would open a gap between
    /// them that nothing could later reconstruct.
    /// </para>
    /// <para>
    /// A future checkpoint is caller error, not an empty delta -- returning "nothing changed" for a
    /// nonsensical window is the reassuring-fabrication failure again.
    /// </para>
    /// </remarks>
    public async Task<MemoryDelta> RecallChangedSinceAsync(
        MemoryDeltaRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var until = _clock.GetUtcNow();
        if (request.Since >= until)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                $"Delta window start {request.Since:O} is not before now ({until:O}). A future or "
                + "present checkpoint is a caller error, not an empty delta.");
        }

        // A delta reads the repositories directly, so it must resolve its own scope -- the assembler,
        // which does this for every other read, is not in the path. Passing request.Scope straight
        // through would hand a caller who supplied only a UserId an unfiltered, cross-owner answer: the
        // ClearSession owner-leak (#56) in a new place.
        var scope = ResolveDeltaScope(request);

        var cap = request.MaxItemsPerSection;
        var factsTask = _factRepository.ListChangedInWindowAsync(
            request.Since, until, scope, cap, cancellationToken);
        var preferencesTask = _preferenceRepository.ListChangedInWindowAsync(
            request.Since, until, scope, cap, cancellationToken);
        var entitiesTask = _entityRepository.ListCreatedInWindowAsync(
            request.Since, until, scope, cap, cancellationToken);

        var facts = await factsTask.ConfigureAwait(false);
        var preferences = await preferencesTask.ConfigureAwait(false);
        var entities = await entitiesTask.ConfigureAwait(false);

        // Truncation is REPORTED, never silent: a caller told nothing would believe they had seen
        // every change in the window.
        var truncated = new List<string>();
        void Note(string name, int count) { if (count >= cap) truncated.Add(name); }
        Note(nameof(MemoryDelta.NewFacts), facts.NewFacts.Count);
        Note(nameof(MemoryDelta.SupersededPairs), facts.SupersededPairs.Count);
        Note(nameof(MemoryDelta.InvalidatedFacts), facts.InvalidatedFacts.Count);
        Note(nameof(MemoryDelta.ExpiredValidity), facts.ExpiredValidity.Count);
        Note(nameof(MemoryDelta.NewlyDueProspective), facts.NewlyDueProspective.Count);
        Note(nameof(MemoryDelta.NewPreferences), preferences.NewPreferences.Count);
        Note(nameof(MemoryDelta.SupersededPreferences), preferences.SupersededPreferences.Count);
        Note(nameof(MemoryDelta.NewEntities), entities.Count);

        return new MemoryDelta
        {
            Since = request.Since,
            TakenAtUtc = until,
            NewFacts = facts.NewFacts,
            SupersededPairs = facts.SupersededPairs,
            InvalidatedFacts = facts.InvalidatedFacts,
            ExpiredValidity = facts.ExpiredValidity,
            NewlyDueProspective = facts.NewlyDueProspective,
            NewPreferences = preferences.NewPreferences,
            SupersededPreferences = preferences.SupersededPreferences,
            NewEntities = entities,
            TruncatedSections = truncated,
        };
    }

    /// <summary>
    /// Resolves the owner scope a delta read runs under.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Delegates to <see cref="IMemoryIsolationPolicy"/> when one was supplied — that is the only path
    /// that enforces <see cref="MemoryIsolationMode.StrictMultiTenant"/>, and it is the path every
    /// DI-built host takes.
    /// </para>
    /// <para>
    /// The fallback exists solely for a hand-constructed <see cref="MemoryService"/> and reproduces what
    /// the default policy does in single-tenant mode: an explicit scope wins, else the owner, else
    /// global. It deliberately does <b>not</b> silently pass a null scope through to the repositories.
    /// </para>
    /// </remarks>
    private MemoryScope ResolveDeltaScope(MemoryDeltaRequest request)
    {
        if (_isolationPolicy is not null)
        {
            return _isolationPolicy.ResolveReadScope(
                request.Scope, request.UserId, nameof(RecallChangedSinceAsync), MemoryOperationAccess.Tenant);
        }

        return request.Scope
            ?? (string.IsNullOrEmpty(request.UserId) ? MemoryScope.Global : MemoryScope.For(request.UserId));
    }
}
