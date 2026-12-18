using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using AgentMemory.Abstractions.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentMemory.Gate;

/// <summary>
/// Recall with the gate: every memory type searched wide, the judges score every memory found, and only what reaches the
/// threshold reaches the prompt. <see cref="MemoryGateMode.Floor"/> is recall as without the gate (and the fallback when
/// no judge answers in time); <see cref="MemoryGateMode.Everything"/> delivers everything found.
/// </summary>
/// <remarks>
/// <para>
/// The context says what happened in <see cref="MemoryContext.Metadata"/>: <c>gate</c> (judge, floor, everything, or
/// floor after a judge failure), <c>gate.reason</c> on a fallback, <c>gate.offered</c> and <c>gate.kept</c>,
/// <c>gate.judgedBy</c> and <c>gate.ms</c> (the judges' time); and, in every mode, a <see cref="MemoryGateTrace"/> under
/// <c>gate.trace</c> with each memory considered, its probability and whether it went in. Each recall is a
/// <c>memory.gate</c> span with the counts (<see cref="MemoryGateTelemetry"/>). Judge mode with no judge configured is the
/// floor, said once in the log.
/// </para>
/// <para>
/// The working memory (the profile and the last messages), the forgotten-topic summaries and GraphRAG pass through
/// untouched: they are always in. Live recall only; an as-of recall is not gated.
/// </para>
/// </remarks>
public sealed class GatedMemoryContextAssembler : IMemoryContextAssembler
{
    private readonly IMemoryContextAssembler _inner;
    private readonly IMemoryGate _gate;
    private readonly IOptions<MemoryGateOptions> _options;
    private readonly RecallOptions _appRecall;
    private readonly TimeProvider? _clock;
    private readonly ILogger<GatedMemoryContextAssembler> _logger;
    private readonly ICompoundQuestionPlanner? _questionPlanner;
    private int _warnedNoJudge;

    /// <summary>The fallback reason when Judge mode has no judge configured.</summary>
    internal const string NoJudge = "no judge is configured (MemoryGateOptions.Judges)";

    /// <summary>Wraps <paramref name="inner"/>, the library's own assembler.</summary>
    public GatedMemoryContextAssembler(
        IMemoryContextAssembler inner, IMemoryGate gate, IOptions<MemoryGateOptions> options,
        ILogger<GatedMemoryContextAssembler> logger, IOptions<MemoryOptions>? memoryOptions = null, IClock? clock = null)
    {
        _inner = inner;
        _gate = gate;
        _options = options;
        _appRecall = memoryOptions?.Value.Recall ?? RecallOptions.Default;
        _clock = clock?.ToTimeProvider();
        _logger = logger;
    }

    /// <summary>Wraps the assembler with an optional compound-question planner.</summary>
    [Experimental("AMGATE001")]
    public GatedMemoryContextAssembler(
        IMemoryContextAssembler inner, IMemoryGate gate, IOptions<MemoryGateOptions> options,
        ILogger<GatedMemoryContextAssembler> logger, IOptions<MemoryOptions>? memoryOptions, IClock? clock,
        ICompoundQuestionPlanner? questionPlanner)
        : this(inner, gate, options, logger, memoryOptions, clock)
    {
        _questionPlanner = questionPlanner;
    }

    /// <inheritdoc />
    public async Task<MemoryContext> AssembleContextAsync(RecallRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            return await AssembleGatedAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Whatever path recall took, a companion search waiting for core's candidates is released.
            request.Companions?.OfferCoreCandidates([]);
        }
    }

    private async Task<MemoryContext> AssembleGatedAsync(RecallRequest request, CancellationToken cancellationToken)
    {
        var o = _options.Value;
        // Only a judging gate offers core's candidates; on the other paths companion searches start at once, without them.
        if (o.Mode != MemoryGateMode.Judge || _gate is SystemOneMemoryGate && !SystemOneMemoryGate.UsableJudges(o).Any())
            request.Companions?.OfferCoreCandidates([]);
        using var span = AgentMemoryDiagnostics.Source.StartActivity(MemoryGateTelemetry.Span);
        span?.SetTag(MemoryGateTelemetry.Mode, Name(o.Mode));
        if (o.Mode == MemoryGateMode.Floor)
            return Floor(await _inner.AssembleContextAsync(request, cancellationToken).ConfigureAwait(false), o, span, "floor", null, 0);
        if (o.Mode == MemoryGateMode.Judge && _gate is SystemOneMemoryGate && !SystemOneMemoryGate.UsableJudges(o).Any())
        {
            // Said once, not every turn: a host that chose Judge and configured no judge gets the floor, and is told so.
            if (Interlocked.Exchange(ref _warnedNoJudge, 1) == 0)
                _logger.LogWarning("Memory gate: Judge mode has no judge configured (MemoryGateOptions.Judges); recall falls back to the similarity floor.");
            return Floor(await _inner.AssembleContextAsync(request, cancellationToken).ConfigureAwait(false), o, span,
                "floor (fallback)", NoJudge, 0);
        }
        var options = Wide(request.Options, o);
        bool capture = o is { Mode: MemoryGateMode.Judge, JudgeVerifiedPersonAnswers: true } &&
            options is { PersonActionOnly: true, VerifyRankedPersonActions: true, ValidTime: ValidTimeMode.Current,
                MaxPersonDetailFacts: > 0, MaxRelatedPersonFacts: > 0 };
        var wide = await _inner.AssembleContextAsync(request with
        {
            Options = options, CapturePersonAnswer = capture,
            CaptureActivityExcerpt = capture && o.OmitRejectedPersonActivity && options is { VerifyPersonActionSources: true }
        }, cancellationToken).ConfigureAwait(false);
        var candidates = GateCandidates.Of(wide);
        if (o.Mode == MemoryGateMode.Everything)
            return Mark(wide, o, span, "everything", null, [.. candidates.Select(c => Item(c, null, kept: true))], "", 0);
        var group = capture ? VerifiedAnswerGroup.Create(wide, candidates) : null;
        // A narrow request can drop the pair before judging. Keep the
        // source check for any independent activities still on the page.
        var sourceCheck = group;
        if (wide.VerifiedPersonAnswer is not null) wide = wide with { VerifiedPersonAnswer = null };
        // A two-fact answer needs two slots. Apply the limit only to a
        // proven group. Direct and unrelated searches must still run wide.
        if (group is not null && group.Count > Requested(request.Options).MaxFacts)
        {
            wide = group.WithoutAnswer(wide);
            candidates = GateCandidates.Of(wide);
            group = null;
            if (sourceCheck?.HasIndependentActivities != true) sourceCheck = null;
        }
        // What core found, for companion searches that look with it (Extensibility 0.13 §K4, S2), before they are awaited.
        request.Companions?.OfferCoreCandidates([.. candidates.Select(c => c.Candidate.Text)]);
        // Companions get their own wait, bounded like the judge: a slow module search costs its own items, never the core
        // judgement (sharing the judge's timeout would have sent core memories to the floor).
        var companions = await CompanionsAsync(request, candidates, o.Timeout, cancellationToken).ConfigureAwait(false);
        if (group is not null) candidates = group.ShareDecision(candidates);
        var offered = group is null ? candidates : candidates.DistinctBy(c => c.Candidate.Key).ToArray();
        if (candidates.Count == 0 && companions.Count == 0)
            return Mark(wide, o, span, "judge", null, [], "", 0);

        string reason;
        var companionsSent = 0;
        var watch = Stopwatch.StartNew();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            // The System One gate keeps its own deadline (o.Timeout) and returns what its judges answered by then: it is given
            // a moment past it to blend. Any other gate is cancelled at the deadline, and recall takes the floor.
            timeout.CancelAfter(_gate is SystemOneMemoryGate ? o.Timeout + DeadlineGrace : o.Timeout);
            // Retrieval can join several user messages. Judge an offered
            // answer against the turn that identified the relationship.
            // The planner and the conversation must agree on that turn.
            string turn = group is not null && !string.IsNullOrWhiteSpace(request.Question)
                ? request.Question : request.Query;
            var gateRequest = new MemoryGateRequest(
                turn, Conversation(wide, turn), _clock?.GetUtcNow() ?? DateTimeOffset.UtcNow,
                [.. offered.Select(c => c.Candidate), .. companions]);
            companionsSent = companions.Count;
            var baseline = _gate.DecideAsync(gateRequest, timeout.Token);
            var decision = o.CompoundQuestions
                ? await baseline.WaitAsync(timeout.Token).ConfigureAwait(false)
                : await baseline.ConfigureAwait(false);
            CompoundQuestionTrace? compound = null;
            if (o.CompoundQuestions)
                (decision, compound) = await CompoundGateCoordinator.ExpandAsync(
                    gateRequest, decision, _gate, _questionPlanner, o.Threshold, timeout.Token, cancellationToken).ConfigureAwait(false);
            // A memory type no judge answered before the deadline (none of its memories has a probability) takes the
            // similarity floor's memories of that type: the recall without the gate, asked only when it is needed.
            var floorTypes = candidates
                .GroupBy(c => c.Candidate.MemoryType, StringComparer.Ordinal)
                .Where(type => type.All(c => !decision.Probabilities.ContainsKey(c.Candidate.Key)))
                .Select(type => type.Key)
                .Order(StringComparer.Ordinal)
                .ToList();
            var floorKept = new HashSet<string>(StringComparer.Ordinal);
            var floorFacts = sourceCheck is null ? floorKept : new HashSet<string>(StringComparer.Ordinal);
            bool floorGroup = false;
            if (floorTypes.Count > 0)
            {
                var floorRequest = group is null ? request : request with { CapturePersonAnswer = true };
                var floorContext = await _inner.AssembleContextAsync(floorRequest, cancellationToken).ConfigureAwait(false);
                floorGroup = group?.MatchesFloor(floorContext) == true;
                foreach (var e in GateCandidates.Of(floorContext))
                    if (floorTypes.Contains(e.Candidate.MemoryType, StringComparer.Ordinal))
                        (e.Candidate.MemoryType == "semantic" ? floorFacts : floorKept).Add(e.ItemId);
                sourceCheck?.CheckIndependentFloor(floorContext, floorFacts);
                _logger.LogInformation("Memory gate: no judge answered {Types} in time; {Count} of their memories are the similarity floor's.",
                    string.Join(", ", floorTypes), floorKept.Count + (sourceCheck is null ? 0 : floorFacts.Count));
            }
            var unanswered = candidates.Count(c => !decision.Probabilities.ContainsKey(c.Candidate.Key)
                && !floorTypes.Contains(c.Candidate.MemoryType, StringComparer.Ordinal));
            if (unanswered > 0)
                _logger.LogWarning("Memory gate: the judges left {Unanswered} of {Offered} memories unanswered; they are left out.",
                    unanswered, candidates.Count);
            // Each memory is held to its own bar when the gate set one (one judge alone, measured at a bar of its own).
            double Bar(string key) => decision.Thresholds is { } bars && bars.TryGetValue(key, out var bar) ? bar : o.Threshold;
            // Group decisions apply only inside RelevantFacts. Another
            // section can use the same persistent ID for a different item.
            var kept = new HashSet<string>(StringComparer.Ordinal);
            var keptFacts = sourceCheck is null ? kept : new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> Selection(GateCandidates.Entry c) => c.Candidate.MemoryType == "semantic" ? keptFacts : kept;
            foreach (var c in candidates)
            {
                bool include = decision.Probabilities.TryGetValue(c.Candidate.Key, out var score)
                    ? score >= Bar(c.Candidate.Key)
                    : floorTypes.Contains(c.Candidate.MemoryType, StringComparer.Ordinal) &&
                        (group?.Includes(c) == true ? floorGroup :
                            (c.Candidate.MemoryType == "semantic" ? floorFacts : floorKept).Contains(c.ItemId));
                if (include) Selection(c).Add(c.ItemId);
            }
            // A partial vote may keep only an independent activity.
            // A type-wide fallback already checked the group on a fresh page.
            if (sourceCheck is not null)
                await sourceCheck.RecheckAsync(keptFacts, group is not null && decision.Probabilities.ContainsKey(group.QuestionKey),
                    timeout.Token, cancellationToken).ConfigureAwait(false);
            List<MemoryGateTraceItem> items = [.. candidates.Select(c => Item(c,
                decision.Probabilities.TryGetValue(c.Candidate.Key, out var p) ? p : null, Selection(c).Contains(c.ItemId)))];
            _logger.LogInformation("Memory gate: kept {Kept} of {Offered} memories at P >= {Threshold} (judged by {Judges} in {Ms} ms).",
                items.Count(i => i.Kept), items.Count, o.Threshold, decision.AnsweredBy, watch.ElapsedMilliseconds);
            List<(string Key, object Value)> more =
                [(RecallCompanions.JudgedByMetadataKey, decision.AnsweredBy), ("gate.ms", (int)watch.ElapsedMilliseconds)];
            if (decision.Late.Count > 0) more.Add(("gate.late", string.Join("+", decision.Late)));
            if (floorTypes.Count > 0) more.Add(("gate.floorTypes", string.Join(",", floorTypes)));
            var selected = GateCandidates.Keep(wide, kept, keptFacts);
            if (o.OmitRejectedPersonActivity && group is not null &&
                (group.Count == 2 || group.Count == 3 && options is
                    { IncludeRelatedActivities: true, IncludeAdditivePersonActions: true }) &&
                options is { VerifyPersonActionSources: true, Scope: { HasOwnerFilter: true, IncludeShared: false } scope } &&
                decision.Probabilities.TryGetValue(group.QuestionKey, out var vote) && vote is >= 0 and <= 1 &&
                Bar(group.QuestionKey) is >= 0 and <= 1 && vote < Bar(group.QuestionKey))
            {
                selected = group.ExcerptActivity(wide, selected, request, scope.OwnerId!, out int copies);
                if (copies != 0) more.Add(("gate.activityExcerpts", copies));
            }
            var result = WithDeadline(
                Mark(selected, o, span, "judge", null, items, decision.AnsweredBy, watch.ElapsedMilliseconds, [.. more]),
                span, decision.Late, floorTypes);
            if (companions.Count > 0)
            {
                // The caller owns companions: their scores go back whole, and it applies its own threshold and bounds.
                var decided = companions.Where(c => decision.Probabilities.ContainsKey(c.Key))
                    .ToDictionary(c => c.Key, c => decision.Probabilities[c.Key], StringComparer.Ordinal);
                span?.SetTag(MemoryGateTelemetry.CompanionsJudged, decided.Count);
                result = WithCompanionsOffered(result with { CompanionDecisions = decided }, companions.Count);
            }
            return compound is null ? result : result with
            {
                Metadata = new Dictionary<string, object>(result.Metadata, StringComparer.Ordinal)
                {
                    [CompoundQuestionTrace.MetadataKey] = compound,
                },
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            reason = $"the judges did not answer within {o.Timeout.TotalMilliseconds:0} ms";
            span?.SetTag(MemoryGateTelemetry.Fallback, "timeout");
            _logger.LogWarning("Memory gate: {Reason}; recall falls back to the similarity floor.", reason);
        }
        catch (OperationCanceledException) { throw; }
        catch (TimeoutException) when (!cancellationToken.IsCancellationRequested)
        {
            // The gate's own deadline came and no judge had answered anything.
            reason = $"the judges did not answer within {o.Timeout.TotalMilliseconds:0} ms";
            span?.SetTag(MemoryGateTelemetry.Fallback, "timeout");
            _logger.LogWarning("Memory gate: {Reason}; recall falls back to the similarity floor.", reason);
        }
        catch (JudgeCoolingDownException ex)
        {
            reason = ex.Message;
            span?.SetTag(MemoryGateTelemetry.Fallback, "cooldown");
            _logger.LogDebug("Memory gate: {Reason}; recall takes the similarity floor.", reason);
        }
        catch (Exception ex)
        {
            reason = ex.Message;
            span?.SetTag(MemoryGateTelemetry.Fallback, ex.GetType().Name);
            _logger.LogWarning(ex, "The memory gate failed; recall falls back to the similarity floor.");
        }
        var floor = await _inner.AssembleContextAsync(request, cancellationToken).ConfigureAwait(false);
        var fallback = Floor(floor, o, span, "floor (fallback)", reason, watch.ElapsedMilliseconds);
        // Companions the failed call carried were offered to a judge, though none decided them.
        return companionsSent > 0 ? WithCompanionsOffered(fallback, companionsSent) : fallback;
    }

    /// <summary>
    /// How long past <see cref="MemoryGateOptions.Timeout"/> the System One gate, which keeps its own deadline, is given to
    /// blend what its judges answered before the call is cancelled as a whole.
    /// </summary>
    internal static readonly TimeSpan DeadlineGrace = TimeSpan.FromMilliseconds(250);

    /// <summary>The trace and the span say who was late at the deadline and which memory types took the floor.</summary>
    private static MemoryContext WithDeadline(MemoryContext context, Activity? span, IReadOnlyList<string> late, IReadOnlyList<string> floorTypes)
    {
        if (late.Count == 0 && floorTypes.Count == 0) return context;
        if (late.Count > 0) span?.SetTag(MemoryGateTelemetry.Late, string.Join("+", late));
        if (floorTypes.Count > 0) span?.SetTag(MemoryGateTelemetry.FloorTypes, string.Join(",", floorTypes));
        var trace = (MemoryGateTrace)context.Metadata[MemoryGateTrace.MetadataKey];
        return context with
        {
            Metadata = new Dictionary<string, object>(context.Metadata, StringComparer.Ordinal)
            {
                [MemoryGateTrace.MetadataKey] = trace with { LateJudges = [.. late], FloorTypes = [.. floorTypes] },
            },
        };
    }

    private static MemoryContext WithCompanionsOffered(MemoryContext context, int count) => context with
    {
        Metadata = new Dictionary<string, object>(context.Metadata, StringComparer.Ordinal) { [RecallCompanions.OfferedMetadataKey] = count },
    };

    /// <summary>
    /// The request's companions, awaited after the gate's own search for at most the gate's timeout, minus any whose key is
    /// empty, repeated or a core memory's. A companion task that fails or is late costs the companions only: core memories
    /// are judged alone, exactly as without them.
    /// </summary>
    private async Task<IReadOnlyList<MemoryGateCandidate>> CompanionsAsync(RecallRequest request,
        IReadOnlyList<GateCandidates.Entry> core, TimeSpan wait, CancellationToken caller)
    {
        if (request.Companions is not { } companions) return [];
        IReadOnlyList<MemoryGateCandidate> offered;
        try
        {
            offered = await companions.Candidates.WaitAsync(wait, caller).ConfigureAwait(false) ?? [];
        }
        catch (OperationCanceledException) when (caller.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning("Memory gate: companions were not ready ({Reason}); core memories are judged alone.",
                ex is TimeoutException ? "timeout" : ex.GetType().Name);
            return [];
        }
        var taken = core.Select(c => c.Candidate.Key).ToHashSet(StringComparer.Ordinal);
        var kept = new List<MemoryGateCandidate>(offered.Count);
        foreach (var candidate in offered)
            if (candidate is { Key.Length: > 0, Text: not null } && taken.Add(candidate.Key)) kept.Add(candidate with { Companion = true });
        if (kept.Count < offered.Count)
            _logger.LogWarning("Memory gate: {Dropped} of {Offered} companions had an empty or repeated key and were not judged.",
                offered.Count - kept.Count, offered.Count);
        return kept;
    }

    /// <inheritdoc />
    public Task<MemoryContext> AssembleContextAsOfAsync(
        RecallRequest request, DateTimeOffset asOf, DateTimeOffset? systemAsOf = null, CancellationToken cancellationToken = default) =>
        _inner.AssembleContextAsOfAsync(request, asOf, systemAsOf, cancellationToken);

    /// <summary>
    /// The request's recall, opened: no similarity floor and <see cref="MemoryGateOptions.WideLimit"/> a type, so the judges
    /// see everything the types find. Starts from the application's recall when the request did not set its own.
    /// </summary>
    internal RecallOptions Wide(RecallOptions requested, MemoryGateOptions o)
    {
        var basis = Requested(requested);
        var n = o.WideLimit;
        return basis with
        {
            MinSimilarityScore = 0,
            MinTraceSimilarityScore = 0,
            MaxFacts = Math.Max(basis.MaxFacts, n),
            SuppressLiteralActivitySet = basis.SuppressLiteralActivitySet || basis.IncludeAdditivePersonActions &&
                (basis.MaxFacts < 3 || o.Mode == MemoryGateMode.Judge && !o.JudgeVerifiedPersonAnswers),
            MaxEntities = Math.Max(basis.MaxEntities, n),
            MaxPreferences = Math.Max(basis.MaxPreferences, n),
            MaxRelevantMessages = Math.Max(basis.MaxRelevantMessages, n),
            MaxRelationships = Math.Max(basis.MaxRelationships, n),
            MaxTraces = Math.Max(basis.MaxTraces, n),
        };
    }

    private RecallOptions Requested(RecallOptions requested) =>
        ReferenceEquals(requested, RecallOptions.Default) ? _appRecall : requested;

    /// <summary>The turns before this one, oldest first, as the judge reads them (the last four).</summary>
    internal static IReadOnlyList<MemoryGateTurn> Conversation(MemoryContext context, string turn) =>
        [.. context.RecentMessages.Items
            .Where(m => !string.Equals(m.Content, turn, StringComparison.Ordinal))
            .OrderBy(m => m.TimestampUtc)
            .TakeLast(4)
            .Select(m => new MemoryGateTurn(m.Role, m.Content))];

    private static string Name(MemoryGateMode mode) => mode switch
    {
        MemoryGateMode.Floor => "floor",
        MemoryGateMode.Judge => "judge",
        MemoryGateMode.Everything => "everything",
        _ => mode.ToString(),
    };

    private static MemoryGateTraceItem Item(GateCandidates.Entry c, double? probability, bool kept) =>
        new(c.ItemId, c.Candidate.MemoryType, c.Candidate.Text, probability, kept);

    /// <summary>The floor's context as it is (every memory it found goes in), marked; a fallback says why.</summary>
    private static MemoryContext Floor(MemoryContext floor, MemoryGateOptions o, Activity? span, string gate, string? reason, long ms)
    {
        List<MemoryGateTraceItem> items = [.. GateCandidates.Of(floor).Select(c => Item(c, null, kept: true))];
        if (reason is null)
            return Mark(floor, o, span, gate, null, items, "", 0);
        if (ReferenceEquals(reason, NoJudge)) span?.SetTag(MemoryGateTelemetry.Fallback, "no-judge");
        return Mark(floor, o, span, gate, reason, items, "", ms, ("gate.reason", reason), ("gate.ms", (int)ms));
    }

    /// <summary>
    /// The context with what happened: the metadata keys, the <see cref="MemoryGateTrace"/> under
    /// <see cref="MemoryGateTrace.MetadataKey"/>, and the span's counts, all counted from the trace's items (a memory in two
    /// sections, due and relevant, is two entries in the prompt and counts twice everywhere).
    /// </summary>
    private static MemoryContext Mark(
        MemoryContext context, MemoryGateOptions o, Activity? span, string gate, string? reason, IReadOnlyList<MemoryGateTraceItem> items,
        string answeredBy, long ms, params (string Key, object Value)[] more)
    {
        var kept = items.Count(i => i.Kept);
        var trace = new MemoryGateTrace(o.Mode, gate, reason, o.Mode == MemoryGateMode.Judge ? o.Threshold : 0, items.Count, kept,
            answeredBy, ms, items);
        if (span is not null)
        {
            span.SetTag(MemoryGateTelemetry.Outcome, gate);
            span.SetTag(MemoryGateTelemetry.Offered, items.Count);
            span.SetTag(MemoryGateTelemetry.Kept, kept);
            if (answeredBy.Length > 0) span.SetTag(MemoryGateTelemetry.JudgedBy, answeredBy);
            if (ms > 0) span.SetTag(MemoryGateTelemetry.JudgeMilliseconds, ms);
        }
        var metadata = new Dictionary<string, object>(context.Metadata, StringComparer.Ordinal)
        {
            ["gate"] = gate,
            ["gate.offered"] = items.Count,
            ["gate.kept"] = kept,
            [MemoryGateTrace.MetadataKey] = trace,
        };
        foreach (var (key, value) in more)
            metadata[key] = value;
        return context with { Metadata = metadata };
    }
}
