using System.Diagnostics;
﻿using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AgentMemory.Abstractions.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Exceptions;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Services.Budgeting;

namespace AgentMemory.Core.Services;

/// <summary>
/// Assembles memory context from multiple memory layers for a recall request.
/// </summary>
internal sealed partial class MemoryContextAssembler : IMemoryContextAssembler
{
    private readonly IShortTermMemoryService _shortTerm;
    private readonly ILongTermMemoryService _longTerm;
    private readonly IReasoningMemoryService _reasoning;
    private readonly IGraphRagContextSource? _graphRag;
    private readonly IEmbeddingOrchestrator _embeddingOrchestrator;
    private readonly TimeProvider _clock;
    private readonly MemoryOptions _options;
    private readonly IWritableMemoryRankingContext? _rankingContext;
    private readonly IReadOnlyList<IMemoryReranker> _rerankers;
    private readonly Projection.MemoryContextProjector _projector;
    private readonly ISubQueryDeriver? _subQueryDeriver;
    private readonly Resolution.IdentityActivation? _identity;
    private readonly IWorkingMemoryService? _workingMemory;
    private readonly IReadOnlyDictionary<TruncationStrategy, ITruncationStrategy> _truncationStrategies;
    private readonly ILogger<MemoryContextAssembler> _logger;
    private readonly IMemoryIsolationPolicy _isolationPolicy;
    private readonly bool _strictMessages;
    // RECALL-LINE-JUDGE: the identity reader and the message read it shows sentences from; both optional, both read only
    // when RecallOptions.NamesakeLineJudge is on.
    private readonly IIdentityAdjudicator? _lineJudge;
    private readonly IMessageRepository? _messages;
    // EVIDENCE-EDITOR: the refused same-name records; optional, and read only when RecallOptions.ContestedEvidenceEditor is on.
    private readonly IIdentityDecisionRepository? _identityDecisions;
    private readonly IPassageRelevanceScorer? _passageScorer;
    // TRACE-2b: the opt-in identity trace sink; null when none is registered, and then no capture below builds anything.
    private readonly IIdentityTraceSink? _trace;

    /// <summary>
    /// Initializes a new instance of the <see cref="MemoryContextAssembler"/> class with the built-in
    /// context-budget truncation strategies.
    /// </summary>
    public MemoryContextAssembler(
        IShortTermMemoryService shortTerm,
        ILongTermMemoryService longTerm,
        IReasoningMemoryService reasoning,
        IGraphRagContextSource? graphRag,
        IEmbeddingOrchestrator embeddingOrchestrator,
        TimeProvider clock,
        IOptions<MemoryOptions> options,
        ILogger<MemoryContextAssembler> logger,
        IMemoryIsolationPolicy isolationPolicy,
        IWritableMemoryRankingContext? rankingContext = null)
        : this(shortTerm, longTerm, reasoning, graphRag, embeddingOrchestrator, clock, options, logger,
            isolationPolicy, rankingContext, truncationStrategies: null)
    {
    }

    /// <summary>
    /// Initializes a new instance with a custom set of <see cref="ITruncationStrategy"/> implementations
    /// (the DI path). Any supplied strategy overrides the built-in default for its
    /// <see cref="ITruncationStrategy.Strategy"/> value; the four built-ins always remain present as a
    /// fallback (so <see cref="TruncationStrategy.OldestFirst"/> is guaranteed for the unknown-strategy
    /// default). <paramref name="truncationStrategies"/> null ⇒ built-ins only.
    /// </summary>
    internal MemoryContextAssembler(
        IShortTermMemoryService shortTerm,
        ILongTermMemoryService longTerm,
        IReasoningMemoryService reasoning,
        IGraphRagContextSource? graphRag,
        IEmbeddingOrchestrator embeddingOrchestrator,
        TimeProvider clock,
        IOptions<MemoryOptions> options,
        ILogger<MemoryContextAssembler> logger,
        IMemoryIsolationPolicy isolationPolicy,
        IWritableMemoryRankingContext? rankingContext,
        IEnumerable<ITruncationStrategy>? truncationStrategies,
        IEnumerable<IMemoryReranker>? rerankers = null,
        IEnumerable<Projection.IProjectionFeature>? projectionFeatures = null,
        IWorkingMemoryService? workingMemory = null,
        // 30.10. Optional and last, the same shape as every other feature seam here: a host that has
        // not registered a deriver keeps the exact previous construction, and the planner never runs.
        ISubQueryDeriver? subQueryDeriver = null,
        // ILC-25: event details follow identity unless a caller chose; absent, only an explicit true reads them.
        Resolution.IdentityActivation? identity = null,
        // RECALL-LINE-JUDGE: optional and last; a host with no adjudicator registered never judges a line.
        IIdentityAdjudicator? lineJudge = null,
        IMessageRepository? messages = null,
        // AREAS-P3-RERANK: optional and last; a host with no scorer registered never fetches a deeper fact pool.
        IPassageRelevanceScorer? passageScorer = null,
        IOptions<MemoryIsolationOptions>? isolationOptions = null,
        // EVIDENCE-EDITOR: optional and last; without it the editor's gate reads no refused records.
        IIdentityDecisionRepository? identityDecisions = null,
        // TRACE-2b: optional and last; a host with no sink registered builds no record and does no extra work.
        IIdentityTraceSink? trace = null)
    {
        _shortTerm = shortTerm;
        _longTerm = longTerm;
        _reasoning = reasoning;
        _graphRag = graphRag;
        _embeddingOrchestrator = embeddingOrchestrator;
        _clock = clock;
        _options = options.Value;
        // Use the same isolation configuration as the policy. Direct construction
        // without the DI registration falls back to the host's memory options.
        _strictMessages = (isolationOptions?.Value ?? options.Value.Isolation).Mode == MemoryIsolationMode.StrictMultiTenant;
        _rankingContext = rankingContext;
        // 17.4b. Materialised once: each reranker owns an IsEnabled gate reading MemoryOptions, and
        // both ship false, so an ordinary recall pays one enumeration of an empty-or-disabled list.
        _rerankers = rerankers?.ToArray() ?? [];
        // 30.2. Same shape as the rerankers above and for the same reason: registered unconditionally,
        // each owning its own IsEnabled gate, all flags off by default. Null (the non-DI ctor) means no
        // projection is possible at all, which is the byte-identical path.
        _projector = new Projection.MemoryContextProjector(projectionFeatures ?? []);
        _subQueryDeriver = subQueryDeriver;
        _identity = identity;
        _workingMemory = workingMemory;
        _lineJudge = lineJudge;
        _messages = messages;
        _passageScorer = passageScorer;
        _identityDecisions = identityDecisions;
        _trace = trace;
        _truncationStrategies = BuildStrategyMap(truncationStrategies);
        _logger = logger;
        _isolationPolicy = isolationPolicy;
        // PLAN 40.7 (F1), review: firing reads a fact's valid-time window, so with valid time ignored live recall never
        // fires while the flag reads as on. Said once per process, not refused: 1.6 accepted the combination, and as-of
        // recall fires without that gate.
        if (_options.Recall.ProspectiveFiring && _options.Recall.ValidTime != ValidTimeMode.Current &&
            Interlocked.Exchange(ref _firingWarned, 1) == 0)
        {
            _logger.LogWarning(
                "MemoryOptions.Recall.ProspectiveFiring is on but Recall.ValidTime is {ValidTime}: live recall reads no "
                + "valid-time window and will never fire due items. Set Recall.ValidTime = ValidTimeMode.Current to fire.",
                _options.Recall.ValidTime);
        }
    }

    private static int _firingWarned;

    /// <summary>
    /// The projection options in force: the request's when it set them, otherwise the application's.
    /// </summary>
    /// <remarks>
    /// The 25.2 inheritance pattern applied one level down. Reference equality against the singleton is
    /// precisely "the caller left this alone", and because <c>MemoryOptions.Projection</c> also defaults
    /// to that same instance, an unconfigured application resolves to the all-off default and nothing
    /// changes.
    /// </remarks>
    /// <remarks>
    /// Takes the requested value rather than the whole <see cref="RecallOptions"/> so that BOTH recall
    /// paths read <c>recallOpts.Projection</c> at their own call site. That is not cosmetic: the as-of
    /// divergence guard establishes "does this path honour this option" by reading the source, and a
    /// helper that hid the reference would report a divergence that does not exist — or, far worse,
    /// would hide a real one later.
    /// </remarks>
    private MemoryProjectionOptions ResolveProjectionOptions(MemoryProjectionOptions requested) =>
        ReferenceEquals(requested, MemoryProjectionOptions.Default)
            ? _options.Projection
            : requested;

    /// <summary>
    /// Runs projection over the post-budget context, or returns null when nothing is enabled.
    /// </summary>
    /// <remarks>
    /// Called after truncation on purpose: the two read-performing features then pay only for items
    /// that actually reached the prompt, rather than for everything retrieval happened to return.
    /// </remarks>
    private Task<ProjectedContext?> ProjectAsync(
        MemoryProjectionOptions projectionOpts,
        MemoryScope? scope,
        IReadOnlyList<Entity> entities,
        IReadOnlyList<Fact> facts,
        IReadOnlyList<Preference> preferences,
        IReadOnlyList<ReasoningTrace> traces,
        IReadOnlyList<Message> recentMessages,
        IReadOnlyList<Message> relevantMessages,
        IReadOnlyList<(Entity Entity, double Score)> entityScores,
        IReadOnlyList<(Fact Fact, double Score)> factScores,
        IReadOnlyList<(Preference Preference, double Score)> preferenceScores,
        IReadOnlyList<(ReasoningTrace Trace, double Score)> traceScores,
        CancellationToken cancellationToken) =>
        _projector.ProjectAsync(
            new Projection.ProjectionState
            {
                Options = projectionOpts,
                Scope = scope,
                Entities = entities,
                Facts = facts,
                Preferences = preferences,
                Traces = traces,
                RecentMessages = recentMessages,
                RelevantMessages = relevantMessages,
                EntityScores = entityScores,
                FactScores = factScores,
                PreferenceScores = preferenceScores,
                TraceScores = traceScores,
            },
            cancellationToken);

    // Start from the four built-in strategies (so the OldestFirst fallback is always available even when
    // DI passes an empty enumerable), then let any injected strategy override the default for its key.
    private static IReadOnlyDictionary<TruncationStrategy, ITruncationStrategy> BuildStrategyMap(
        IEnumerable<ITruncationStrategy>? injected)
    {
        var map = new Dictionary<TruncationStrategy, ITruncationStrategy>
        {
            [TruncationStrategy.OldestFirst] = new OldestFirstTruncationStrategy(),
            [TruncationStrategy.LowestScoreFirst] = new LowestScoreFirstTruncationStrategy(),
            [TruncationStrategy.Proportional] = new ProportionalTruncationStrategy(),
            [TruncationStrategy.Fail] = new FailTruncationStrategy(),
        };

        if (injected is not null)
            foreach (var strategy in injected)
                map[strategy.Strategy] = strategy;

        return map;
    }

    /// <summary>
    /// Drops the no-direct-match block for one section, when a tombstone will speak for it instead.
    /// </summary>
    /// <remarks>
    /// Returns the projection unchanged when there is nothing to drop, including the common case of no
    /// projection at all — so with legible forgetting off this is never reached, and with it on but no
    /// projection features enabled it is a no-op.
    /// </remarks>
    private static ProjectedContext? SuppressNoDirectMatch(
        ProjectedContext? projection, string sectionKey)
    {
        if (projection is null || projection.Blocks.Count == 0) return projection;

        var kept = projection.Blocks
            .Where(block => !(block.Kind == ProjectedBlockKind.NoDirectMatch
                              && string.Equals(block.SectionKey, sectionKey, StringComparison.Ordinal)))
            .ToArray();

        if (kept.Length == projection.Blocks.Count) return projection;

        // A projection whose only content was that one block becomes null, not an empty shell: null is
        // what every surface already treats as "take the pre-projection path".
        return kept.Length == 0 && projection.Annotations.Count == 0 && projection.SectionOrder.Count == 0
            ? null
            : projection with { Blocks = kept };
    }

    /// <summary>
    /// Asks what the system used to know about this, when it turns out to know nothing (30.8).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Three gates, and each one is load-bearing.</b> The flag, because this is off by default and
    /// off must cost nothing. A query embedding, because a turn narrowed to skip embedding must not
    /// have one reintroduced by a diagnostic — that would undo the embedding-gating saving outright.
    /// And <b>thinness</b>: the probe runs only when the fact section came back empty from a search
    /// that actually ran. A recall that answered the question has nothing to apologise for, and a
    /// section that was never searched has not established an absence.
    /// </para>
    /// <para>
    /// <b>One summary, not a list.</b> Aggregating to the single dominant subject is what keeps this a
    /// stated absence rather than a second retrieval channel: "I no longer have details on X" is
    /// actionable, while three competing half-forgotten topics is just noise about noise.
    /// </para>
    /// <para>
    /// Failures degrade to silence. A probe that cannot run leaves the answer exactly as it would have
    /// been without the feature, which is the correct failure direction for a meta-memory surface.
    /// </para>
    /// </remarks>
    /// <summary>
    /// 36.3. The shared budget this recall's vector searches ran under, or null when shared memory shares
    /// the owner's budget. Asked of the service's own rule, so the searches, the fan-out merge and the
    /// context's label cannot disagree about whether the split happened.
    /// </summary>
    /// <summary>
    /// 36.7. The live relationships touching <paramref name="entities"/>. Best-effort, like every enrichment of a
    /// recall: a store that cannot read them, or a read that fails, leaves the section empty, never the recall.
    /// </summary>
    private async Task<IReadOnlyList<RecalledRelationship>> RelationshipsAmongAsync(
        IReadOnlyList<Entity> entities, IReadOnlyList<string> boundIds, IReadOnlyList<string> factNames, int limit,
        MemoryScope? scope, CancellationToken cancellationToken)
    {
        try
        {
            var ids = entities.Select(entity => entity.EntityId).Concat(boundIds).Distinct(StringComparer.Ordinal).ToList();
            return await TimedAsync("memory.recall.relationships", () => factNames.Count == 0
                    ? _longTerm.GetRelationshipsAmongAsync(ids, limit, _clock.GetUtcNow(), scope, cancellationToken)
                    : _longTerm.GetRelationshipsAroundAsync(ids, factNames, limit, _clock.GetUtcNow(), scope, cancellationToken))
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (NotSupportedException) { return Array.Empty<RecalledRelationship>(); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Relationship recall failed; the context carries none.");
            return Array.Empty<RecalledRelationship>();
        }
    }

    /// <summary>
    /// <see cref="RecallOptions.RelationshipsByBoundIdentity"/>: the entities the recalled facts are bound
    /// to (an identity binding, or ABOUT), in fact order, and the names of the facts bound to none. A read that fails, or
    /// a store that cannot tell, leaves every fact's names, as without the option.
    /// </summary>
    private async Task<(IReadOnlyList<string> Ids, IReadOnlyList<string> Names)> BoundRelationshipEndsAsync(
        IReadOnlyList<Fact> facts, MemoryScope? scope, CancellationToken cancellationToken)
    {
        try
        {
            var links = await TimedAsync("memory.recall.relationships.bound", () => _longTerm.GetRecalledItemEntitiesAsync(
                facts.Select(f => f.FactId).ToList(), [], scope, cancellationToken)).ConfigureAwait(false);
            var byFact = links.GroupBy(l => l.ItemId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Select(l => l.Entity.EntityId).ToList(), StringComparer.Ordinal);
            var ids = facts.SelectMany(f => byFact.TryGetValue(f.FactId, out var bound) ? bound : [])
                .Distinct(StringComparer.Ordinal).ToList();
            Activity.Current?.SetTag("memory.recall.relationships.bound_facts", facts.Count(f => byFact.ContainsKey(f.FactId)));
            return (ids, NamesIn([.. facts.Where(f => !byFact.ContainsKey(f.FactId))]));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reading the recalled facts' bound entities failed; their connections are found by name.");
            return ([], NamesIn(facts));
        }
    }

    // Expanded, derived and third-party rows can arrive without a provider-side validity gate.
    // Keep the same start precedence and exclusive end as the Neo4j live vector query.
    private static (IReadOnlyList<Fact> Facts, IReadOnlyList<(Fact Fact, double Score)> Scores) KeepCurrent(
        IReadOnlyList<Fact> facts, IReadOnlyList<(Fact Fact, double Score)> scores, DateTimeOffset now)
    {
        static bool Current(Fact fact, DateTimeOffset at) =>
            ((fact.ValidFrom ?? fact.OccurredOn) is not { } from || from <= at)
            && (fact.ValidUntil is not { } until || until > at);

        if (facts.All(f => Current(f, now))) return (facts, scores);
        return (facts.Where(f => Current(f, now)).ToArray(), scores.Where(s => Current(s.Fact, now)).ToArray());
    }

    /// <summary><see cref="ValueHandOver"/>, with the scores filtered in lockstep (a score for a dropped fact would point at nothing).</summary>
    private static (IReadOnlyList<Fact> Facts, IReadOnlyList<(Fact Fact, double Score)> Scores) HandOver(
        IReadOnlyList<Fact> facts, IReadOnlyList<(Fact Fact, double Score)> scores, DateTimeOffset at)
    {
        var current = ValueHandOver.Current(facts, at);
        if (current.Count == facts.Count) return (facts, scores);
        var kept = current.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
        return (current, scores.Where(s => kept.Contains(s.Fact.FactId)).ToArray());
    }

    /// <summary>
    /// <see cref="HandOver"/> again after event and person details, over the relevant facts and the
    /// dated sections together, dropping only from the relevant facts (and their scores) what is no longer current.
    /// </summary>
    private static (IReadOnlyList<Fact> Facts, IReadOnlyList<(Fact Fact, double Score)> Scores) HandOverWithDated(
        IReadOnlyList<Fact> facts, IReadOnlyList<(Fact Fact, double Score)> scores, LookAheadResult lookAhead,
        ProspectiveDueResult due, IReadOnlyDictionary<string, string> personSubjects, DateTimeOffset at)
    {
        if (facts.Count == 0) return (facts, scores);
        var dated = lookAhead.Window.Concat(lookAhead.Upcoming).Concat(lookAhead.Overlapping).Concat(due.Due).Concat(due.Expiring);
        // REV2-5: a named person's facts compete as one subject whatever spelling they were said with.
        Fact Person(Fact fact) => personSubjects.TryGetValue(MemoryTripleCanonicalizer.CanonicalValue(fact.Subject), out var person)
            ? fact with { Subject = "\u0001person " + person } : fact;
        var current = ValueHandOver.Current([.. facts.Concat(dated).Select(Person)], at).Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
        if (facts.All(f => current.Contains(f.FactId))) return (facts, scores);
        return ([.. facts.Where(f => current.Contains(f.FactId))], scores.Where(s => current.Contains(s.Fact.FactId)).ToArray());
    }

    /// <summary>The names the recalled facts are about (subjects and objects), not "user", at most 40.</summary>
    internal static IReadOnlyList<string> NamesIn(IReadOnlyList<Fact> facts) =>
        [.. facts.SelectMany(fact => new[] { fact.Subject, fact.Object })
            .Where(name => !string.IsNullOrWhiteSpace(name) && name.Trim().Length > 1 &&
                           !Extraction.MemoryUserNames.IsSelf(name))
            .Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(40)];

    private static int? SharedBudgetFor(MemoryScope? scope, int? sharedRecallBudget) =>
        LongTermMemoryService.SplitsShared(sharedRecallBudget, scope) ? sharedRecallBudget : null;

    private async Task<IReadOnlyList<ForgottenTopicSummary>> ProbeForgottenAsync(
        RecallOptions recallOpts,
        float[]? queryEmbedding,
        IReadOnlyList<Fact> facts,
        MemoryScope? scope,
        double minScore,
        CancellationToken cancellationToken)
    {
        // Five DIFFERENT outcomes previously collapsed into one empty list: the option is off, there
        // was no embedding to probe with, the recall was not thin, the budget was zero, or nothing
        // decayed was found. Enabling the feature and observing nothing was therefore
        // indistinguishable from it never having run -- the same reachable-but-unobservable shape
        // this codebase has now found on several paths. Each branch names itself at Debug.
        if (!recallOpts.LegibleForgetting)
            return Array.Empty<ForgottenTopicSummary>();

        if (queryEmbedding is not { Length: > 0 })
        {
            _logger.LogDebug(
                "Legible forgetting skipped: no query embedding to probe tombstones with.");
            return Array.Empty<ForgottenTopicSummary>();
        }

        // The thinness trigger. Searched-and-found-nothing, not merely found-nothing: a recall whose
        // fact budget was zero never asked, and never asking is not the same as an absence.
        if (recallOpts.MaxFacts <= 0)
        {
            _logger.LogDebug(
                "Legible forgetting skipped: MaxFacts is {MaxFacts}, so live facts were never "
                + "searched -- an unasked question is not an absence.", recallOpts.MaxFacts);
            return Array.Empty<ForgottenTopicSummary>();
        }

        if (facts.Count > 0)
        {
            _logger.LogDebug(
                "Legible forgetting skipped: recall returned {FactCount} live fact(s), so it was "
                + "not thin.", facts.Count);
            return Array.Empty<ForgottenTopicSummary>();
        }

        try
        {
            var decayed = await _longTerm.SearchDecayedFactsAsync(
                queryEmbedding, recallOpts.TombstoneProbeTopK, minScore, scope, cancellationToken)
                .ConfigureAwait(false);
            if (decayed.Count == 0)
            {
                _logger.LogDebug(
                    "Legible forgetting ran and found nothing: the tombstone probe returned no "
                    + "decayed facts. This is a MEASURED absence, not a skipped probe.");
                return Array.Empty<ForgottenTopicSummary>();
            }

            // Grouped case-insensitively, the way the graph groups: two spellings of one subject are
            // one topic, and reporting them as two would overstate how much was lost.
            var dominant = decayed
                .Where(f => !string.IsNullOrWhiteSpace(f.Subject))
                .GroupBy(f => f.Subject, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.Ordinal)
                .FirstOrDefault();
            if (dominant is null) return Array.Empty<ForgottenTopicSummary>();

            return
            [
                new ForgottenTopicSummary
                {
                    Topic = dominant.Key,
                    Count = dominant.Count(),
                    OldestUtc = dominant.Min(f => f.CreatedAtUtc),
                    AgedOutUtc = dominant.Max(f => f.InvalidatedAtUtc),
                },
            ];
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Forgotten-topic probe failed; the recall is unaffected.");
            return Array.Empty<ForgottenTopicSummary>();
        }
    }

    /// <summary>
    /// Builds a section's diagnostics from what the retrieval actually did.
    /// </summary>
    /// <remarks>
    /// <paramref name="searched"/> is passed in rather than inferred from the item count, because the
    /// whole point is to separate "searched and found nothing" from "never searched" — and those look
    /// identical from the results alone.
    /// </remarks>
    private static MemoryContextSectionDiagnostics Diagnose<T>(
        bool searched,
        int requestedLimit,
        IReadOnlyList<T> items,
        IReadOnlyList<MemoryContextRankedItem> ranked,
        double minimumScore,
        bool timedOut = false)
    {
        // Scores come from the ranked items, which exist only when the provider could supply them.
        // An unscoreable section reports null rather than a placeholder: zero is a real score.
        double? top = null, low = null;
        if (ranked.Count > 0)
        {
            top = ranked.Max(item => item.Score);
            low = ranked.Min(item => item.Score);
        }

        return new MemoryContextSectionDiagnostics(
            searched, requestedLimit, items.Count, top, low, minimumScore, timedOut);
    }

    /// <summary>
    /// Whether any retrieval selected by <paramref name="recallOpts"/> actually consumes a query vector.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Exactly the five categories whose searches are gated on <c>hasEmbedding</c>. Recent messages are
    /// session-scoped and time-ordered, so they need no vector; GraphRAG builds its own retriever and
    /// starts before this point, so it needs nothing from here either.
    /// </para>
    /// <para>
    /// <b>One definition, deliberately.</b> The live and as-of paths repeat their per-category gates
    /// independently and have already drifted apart once on a single option, so the decision that spans
    /// both lives in one place where a new category cannot be added to one and forgotten in the other.
    /// </para>
    /// </remarks>
    private static bool NeedsQueryEmbedding(RecallOptions recallOpts) =>
        recallOpts.MaxRelevantMessages > 0
        || recallOpts.MaxEntities > 0
        || recallOpts.MaxPreferences > 0
        || recallOpts.MaxFacts > 0
        || recallOpts.MaxTraces > 0;

    /// <inheritdoc/>
    public Task<MemoryContext> AssembleContextAsync(
        RecallRequest request,
        CancellationToken cancellationToken = default)
    {
        // TRACE-2b: with no sink registered the trace is null and the recall runs exactly as before.
        var trace = _trace is null ? null : RecallTrace.Begin(_trace, _clock, request.Question ?? request.Query);
        var run = AssembleContextLiveAsync(request, trace, cancellationToken);
        return trace is null ? run : FinishTraceAsync(run, trace, asOf: false);
    }

    /// <summary>The recall's closing records (what the question was read as, the facts that reached the context) once it has returned.</summary>
    private static async Task<MemoryContext> FinishTraceAsync(Task<MemoryContext> run, RecallTrace trace, bool asOf)
    {
        var context = await run.ConfigureAwait(false);
        try { trace.Finish(context, asOf); }
        catch (Exception) { /* A trace is an observer: it never fails or changes a recall. */ }
        return context;
    }

    private async Task<MemoryContext> AssembleContextLiveAsync(
        RecallRequest request,
        RecallTrace? trace,
        CancellationToken cancellationToken)
    {
        _logger.LogDebug("Assembling memory context for session {SessionId}", request.SessionId);

        // 25.2. `MemoryOptions.Recall` is the APPLICATION's default; `RecallOptions.Default` is the
        // library's. A caller who did not set RecallRequest.Options gets the former, not the latter.
        //
        // Without this the configured value was read by almost nobody: RecallRequest.Options defaults
        // to the static RecallOptions.Default singleton, so a host that tuned recall depth or
        // similarity through MemoryOptions saw no effect on any direct RecallAsync call -- the option
        // bound, validated, and changed nothing.
        //
        // Reference equality is exactly the right test: RecallOptions.Default is a singleton, so this
        // is true precisely when the caller left the property alone. And it is a no-op for anyone who
        // has not configured anything, because MemoryOptions.Recall itself defaults to that same
        // instance -- so the unconfigured path stays byte-identical.
        var recallOpts = EffectiveRecall(request.Options, _options.Recall);
        var projectionOpts = ResolveProjectionOptions(recallOpts.Projection);
        // 30.3. Traces get their own floor. At the shared 0.7 default procedure retrieval NEVER
        // abstains -- every threshold from 0.00 to 0.86 behaves identically, a measured dead zone --
        // and an agent handed a confident wrong procedure executes it where one handed nothing
        // investigates. Null (the default) resolves to MinSimilarityScore, so this is byte-identical.
        var traceMinScore = recallOpts.EffectiveTraceMinScore;
        var minScore = recallOpts.MinSimilarityScore;
        var blendMode = recallOpts.BlendMode;

        // Owner/user scope for long-term recall (R1), resolved through the central isolation policy
        // (#100) instead of an inline fallback: SingleTenant reproduces the old "explicit scope wins,
        // else derive from UserId, else global" behavior exactly; WarnOnUnscoped/StrictMultiTenant add a
        // warning/fail-closed on top for a genuinely unscoped tenant recall.
        var scope = _isolationPolicy.ResolveReadScope(
            recallOpts.Scope, request.UserId, nameof(AssembleContextAsync), MemoryOperationAccess.Tenant);
        if (trace is not null) trace.OwnerId = scope.OwnerId;
        var owned = StrictChat(scope, null);

        var usePeriods = _options.ResolveHistoricalPeriods && blendMode != RetrievalBlendMode.GraphRagOnly
            && _longTerm is LongTermMemoryService { SupportsHistoricalPeriods: true }
            && _options.TemporalQueryClocks == TemporalQueryClocks.ValidTimeOnly;
        TimeWindow? period = null;
        if (usePeriods)
        {
            var text = request.Question ?? request.Query;
            period = request.HistoricalResolution is { } parsed && parsed.Question == text
                && parsed.Reference == request.TemporalReferenceTime
                ? parsed.Window
                : HistoricalPeriodParser.ResolveWindow(text, request.TemporalReferenceTime ?? _clock.GetUtcNow());
        }

        // Resolve an explicit event before starting other work. A timed-out anchor cannot
        // safely fall back to live facts or spend the same budget a second time.
        Stopwatch? budgetClock = null;
        var knownAt = period is null ? default : _clock.GetUtcNow();
        if (usePeriods && period is null
            && recallOpts.MaxFacts > 0 && EventDetailsOn(recallOpts) && recallOpts.MaxEventDetailFacts > 0
            && PeriodEvidence.EventName(request.Question ?? request.Query) is { } eventName)
        {
            knownAt = _clock.GetUtcNow();
            budgetClock = recallOpts.LatencyBudget is null ? null : Stopwatch.StartNew();
            var anchors = await ReadPeriodEvidenceAsync(null, knownAt, scope, recallOpts.LatencyBudget, cancellationToken)
                .ConfigureAwait(false);
            if (anchors.Expired || Remaining(recallOpts.LatencyBudget, budgetClock) <= TimeSpan.Zero)
                return ExpiredPeriod(request, recallOpts, knownAt, null, cancellationToken);
            period = PeriodEvidence.Anchor(eventName, anchors.Rows ?? [], request.TemporalReferenceTime ?? knownAt);
        }
        if (period is not null && recallOpts.LatencyBudget <= TimeSpan.Zero)
            return ExpiredPeriod(request, recallOpts, knownAt, period, cancellationToken);

        // DRT-3 (C-02): the profile block's point-read starts here, beside the searches, instead of after them; it reads
        // the owner's block and nothing the searches write. Awaited where it was before. A recall that fails or returns
        // before then still observes its failure. The AppContext switch AgentMemory.Recall.ProfileBlockAfterSearches
        // restores the previous path.
        var workingMemoryRead = _workingMemory is not null && !string.IsNullOrWhiteSpace(scope.OwnerId) && !ProfileBlockAfterSearches
            ? Observed(_workingMemory.GetAsync(scope.OwnerId!, cancellationToken))
            : null;
        // REFERENT-LANE (RecallOptions.FactSelectionReferentLane): the owner's lines about the owner are read now, beside the fact
        // search, for the anchor call in the fact reader's first read.
        var referentLane = recallOpts.FactSelectionReferentLane > 0 && recallOpts.FactSelectionReader && _lineJudge is not null
            && scope is { HasOwnerFilter: true } && !string.IsNullOrWhiteSpace(scope.OwnerId);
        // RELATION-ANCHOR (RecallOptions.FactSelectionRelationAnchor): the owner's relation lines are read beside the fact search
        // once the query embedding is known (below), for a second anchor call in the fact reader's first read.
        var relationAnchor = recallOpts.FactSelectionRelationAnchor && recallOpts.FactSelectionReader && _lineJudge is not null
            && scope is { HasOwnerFilter: true } && !string.IsNullOrWhiteSpace(scope.OwnerId);
        // PROFILE-GATE (RecallOptions.FactSelectionProfileMinPicks): the outcome also carries how many picks the reader kept.
        // ENTITIES-AFTER-PICKS (RecallOptions.FactSelectionDropsEntities): so does leaving the entities out once a reply was read.
        var factSelection = (recallOpts.FactSelectionProfileMinPicks > 0 || recallOpts.FactSelectionDropsEntities || referentLane || relationAnchor)
            && recallOpts.FactSelectionReader && _lineJudge is not null
            ? new FactSelectionOutcome
            {
                OwnerLines = referentLane ? Observed(ReadOwnerLinesAsync(scope!, _clock.GetUtcNow(), cancellationToken)) : null,
                LaneSize = referentLane ? recallOpts.FactSelectionReferentLane : 0,
                Scope = referentLane || relationAnchor ? scope : null,
                RelationAnchor = relationAnchor,
                RelationEdges = relationAnchor && recallOpts.FactSelectionRelationEdges,
                Together = recallOpts.ReadersTogether,
                Trace = trace,
            }
            : null;

        // Blend policy (spec §5.5 / plan §12.5): decide which sources contribute to the context.
        //   MemoryOnly   → memory layers only; GraphRAG suppressed even when enabled.
        //   GraphRagOnly → GraphRAG only; memory layers (and query embedding) skipped.
        //   others       → both sources (Blended / MemoryThenGraphRag / GraphRagThenMemory).
        bool includeMemory = blendMode != RetrievalBlendMode.GraphRagOnly;
        bool graphRagAvailable = _graphRag != null && _options.EnableGraphRag;
        // #88: a task-aware recall policy that excludes GraphRag from its decision zeroes MaxGraphRagItems
        // -- skip the (potentially expensive) GraphRAG round-trip entirely rather than call into it with
        // TopK=0 (which Neo4jGraphRagContextSource treats as "use the configured default TopK", NOT "return
        // nothing" -- an existing, unrelated quirk this skip sidesteps rather than depends on).
        bool includeGraphRag = blendMode != RetrievalBlendMode.MemoryOnly && graphRagAvailable
            && recallOpts.MaxGraphRagItems > 0;

        if (blendMode == RetrievalBlendMode.GraphRagOnly && !graphRagAvailable)
        {
            _logger.LogWarning(
                "GraphRagOnly blend mode requested for session {SessionId} but GraphRAG is unavailable " +
                "(source not registered or EnableGraphRag=false); returning empty context.",
                request.SessionId);
        }
        else if (blendMode == RetrievalBlendMode.GraphRagOnly && recallOpts.MaxGraphRagItems <= 0)
        {
            // #88: GraphRAG is registered/enabled (graphRagAvailable), but this turn's effective
            // MaxGraphRagItems is zero -- e.g. an automatic recall policy excluded the GraphRag category.
            // GraphRagOnly means nothing else is retrieved either, so without this warning a host combining
            // GraphRagOnly with such a policy would silently get a completely empty context every turn.
            _logger.LogWarning(
                "GraphRagOnly blend mode requested for session {SessionId} but MaxGraphRagItems is {MaxGraphRagItems} " +
                "(excluded by RecallOptions or an automatic recall policy decision); returning empty context.",
                request.SessionId, recallOpts.MaxGraphRagItems);
        }

        // Start GraphRAG retrieval first so it overlaps memory retrieval when both are requested.
        Task<GraphRagContextResult?>? graphRagTask = includeGraphRag
            ? FetchGraphRagAsync(request, recallOpts, scope, cancellationToken)
            : null;

        // Hoisted so the fan-out merge below uses the SAME instance the monolithic sections were
        // retrieved through. Re-deriving it there would let the two halves disagree about whether
        // this provider is scored at all.
        IScoredLongTermSearch? scoredLongTerm = null;
        IScoredMessageSearch? scoredMessages = null;
        IScoredTraceSearch? scoredReasoningHoisted = null;

        IReadOnlyList<Message> recentMessages = Array.Empty<Message>();
        IReadOnlyList<Message> relevantMessages = Array.Empty<Message>();
        IReadOnlyList<(Message Message, double Score)> relevantMessageScores =
            Array.Empty<(Message, double)>();
        // EPISODES-STATUS: started beside the session search, read once the message section is final.
        var pastTask = NoPastMessages;
        Task<IReadOnlyList<(Message Message, double Score)>>? pastRead = null;
        IReadOnlyList<Entity> entities = Array.Empty<Entity>();
        IReadOnlyList<Preference> preferences = Array.Empty<Preference>();
        IReadOnlyList<Fact> facts = Array.Empty<Fact>();
        IReadOnlyList<ReasoningTrace> traces = Array.Empty<ReasoningTrace>();
        // 30.7. Hoisted to this scope for the same reason every sibling above it is: the retrieval is
        // started inside the has-embedding branch, and the result is read after it. Firing itself needs
        // no embedding -- it is a time predicate -- but it is dispatched alongside the searches so it
        // shares their concurrency rather than adding a serial round trip.
        var fireProspective = false;
        var prospective = ProspectiveDueResult.Empty;
        // 30.8. Populated only on a thin recall with the flag on — see ProbeForgottenAsync.
        IReadOnlyList<ForgottenTopicSummary> forgottenTopics = Array.Empty<ForgottenTopicSummary>();
        // The embedding the searches ACTUALLY used, which is not always request.QueryEmbedding — a
        // caller may supply none and have one generated. Kept separate from rerankEmbedding, which
        // deliberately holds only the caller-supplied vector.
        float[]? effectiveQueryEmbedding = null;
        // Hoisted for the reranker context (17.4b): NodeDistanceReranker finds its centroid entity by
        // the SAME query embedding, so handing it null would leave it enabled and inert.
        float[]? rerankEmbedding = request.QueryEmbedding;
        // Retrieval scores per section, populated only on the diagnostics path below. Empty — never a
        // placeholder score — for any section whose provider could not supply one, so a reader can tell
        // "retrieved weakly" apart from "not ranked at all".
        IReadOnlyList<(Entity Entity, double Score)> entityScores = Array.Empty<(Entity, double)>();
        IReadOnlyList<(Preference Preference, double Score)> preferenceScores = Array.Empty<(Preference, double)>();
        IReadOnlyList<(Fact Fact, double Score)> factScores = Array.Empty<(Fact, double)>();
        // KEYED-RECALL: null unless the host named whom the question is about by verified keys.
        var askedIdentity = AskedIdentityFor(request, scope, trace);
        IReadOnlyList<(ReasoningTrace Trace, double Score)> traceScores = Array.Empty<(ReasoningTrace, double)>();

        // Rank 13 bookkeeping, at METHOD scope: the fan-out lives in a nested block and these are read
        // by the diagnostics built after it closes. A section that searched and found nothing and one
        // that never came back produce an identical section; only one means the answer is incomplete.
        var budgetExceeded = false;
        bool droppedRecent = false, droppedRelevant = false, droppedEntities = false,
             droppedPreferences = false, droppedFacts = false, droppedTraces = false;

        // J2.2 resolution, computed once at method scope so it can be both used by the fact search
        // and reported on the context. Which relations a question resolved to is the difference
        // between "expansion had nothing to expand" and "expansion ran and did not help", and those
        // need opposite responses. It was computed inline and discarded, so no report could tell
        // them apart.
        var resolvedQueryRelations = recallOpts.ExpandFactsByPredicate &&
                                     recallOpts.ResolveQueryRelations
            ? MemoryRelationLexicon.Default.ResolveQuestion(request.Query)
            : Array.Empty<string>();

        // Whether the vector searches were reachable at all this recall, hoisted so the diagnostics built
        // after budgeting can distinguish "searched and found nothing" from "never searched". False when
        // memory was excluded by blend mode, or when no embedding was available to search with.
        bool vectorSearchRan = false;
        // The orchestrator returns the same empty vector for a blank query and for a failed generation; only here,
        // knowing the query was not blank and a vector was needed, can the two be told apart.
        bool queryEmbeddingUnavailable = false;

        var currentAt = period is null && recallOpts.ValidTime == ValidTimeMode.Current && includeMemory
            ? _clock.GetUtcNow() : (DateTimeOffset?)null;
        if (includeMemory)
        {
            // Generate embedding if not provided, and ONLY if some retrieval will actually consume it.
            // Every vector search below is gated on its own MaxX > 0 (#88); the embedding was not, so a
            // task-aware policy that narrowed a turn to recent messages alone still paid for a provider
            // round trip whose result nothing read. Remote-shaped that is the single largest recall
            // stage (~120 ms), which made category narrowing *relocate* the cost rather than remove it.
            // Gating it here rather than in the MAF provider also covers the SK adapter, the CLI and the
            // facade, which all reach this method.
            bool needsEmbedding = NeedsQueryEmbedding(recallOpts);

            var queryEmbedding = request.QueryEmbedding
                ?? (needsEmbedding
                    ? await TimedAsync(
                            "memory.recall.embedding",
                            () => _embeddingOrchestrator.EmbedQueryAsync(request.Query, cancellationToken))
                        .ConfigureAwait(false)
                    : Array.Empty<float>());

            // Vector searches require a non-empty embedding. A blank query (e.g. a history-only
            // recall via the chat-history provider) yields an empty embedding — skip the semantic
            // searches rather than issue zero-dimension vector queries (which the index rejects).
            bool hasEmbedding = queryEmbedding is { Length: > 0 };
            vectorSearchRan = hasEmbedding;
            queryEmbeddingUnavailable = request.QueryEmbedding is null && needsEmbedding && !hasEmbedding
                                        && !string.IsNullOrWhiteSpace(request.Query);
            effectiveQueryEmbedding = queryEmbedding;
            // REFERENT-LANE: the referent's facts are ranked by the embedding the fact search used.
            if (factSelection is { LaneSize: > 0 } or { RelationAnchor: true }) factSelection.QueryEmbedding = queryEmbedding;
            // RELATION-ANCHOR: the owner's relation lines, ranked by the same embedding, are read now, beside the fact search.
            if (factSelection is { RelationAnchor: true, Scope: { } relationScope })
                factSelection.RelationLines = Observed(ReadRelationLinesAsync(relationScope, _clock.GetUtcNow(),
                    hasEmbedding ? queryEmbedding : null, factSelection.RelationEdges, cancellationToken));
            static Task<IReadOnlyList<T>> Empty<T>() => Task.FromResult<IReadOnlyList<T>>(Array.Empty<T>());

            // Every long-term/reasoning search below is ranked by the vector index and the service layer
            // then throws the score away, which is why four of the five sections have always shipped an
            // empty RankedItems. The internal scored contracts hand the same result back WITH its scores
            // and WITHOUT a second query. Null when diagnostics are off (the default) or when a custom
            // service implementation does not expose the contract, and every call below is then the
            // pre-existing one — same query, same allocations, same behaviour.
            //
            // 30.2 widens the gate, not the query. Match-quality projection needs the same scores
            // diagnostics needs, and the scored overloads are the SAME Cypher returning the score
            // column the unscored path discards -- same round trips, same allocations. The PUBLIC
            // RankedItems/Diagnostics population below stays gated on IncludeDiagnostics exactly as
            // before, so no existing consumer's payload changes; projection reads the in-scope scored
            // tuples directly.
            // 30.10 (R9, found while writing the on-path test the audit's R7 called for). Fan-out
            // MUST be in this predicate. Without it the default recall takes the unscored monolithic
            // path while the fan-out legs take the scored one, and the merge then compares real cosine
            // similarities from the legs against rank-derived placeholders standing in for the
            // monolithic side -- a leg row at 0.72 outranking a monolithic row whose "0.7" only ever
            // meant "third in the list". Asking for scores whenever the merge might run is what makes
            // the two sides comparable at all.
            var needsScores = recallOpts.IncludeDiagnostics
                || projectionOpts.AnnotateMatchQuality
                || ShouldConsiderFanOut(request);
            scoredLongTerm = needsScores ? _longTerm as IScoredLongTermSearch : null;
            var scoredReasoning = needsScores ? _reasoning as IScoredTraceSearch : null;
            scoredMessages = needsScores ? owned ?? _shortTerm as IScoredMessageSearch : null;
            scoredReasoningHoisted = scoredReasoning;

            // Recent messages need no embedding; the rest are semantic and are gated on hasEmbedding. Each
            // is also gated on its own MaxX > 0 (#88): a task-aware recall policy that excludes a category
            // zeroes its limit, and skipping the call entirely (rather than issuing a LIMIT/TopK 0 query
            // whose result is always empty) is what actually saves the embedding/database work the policy
            // is asking to avoid.
            // Each retrieval is wrapped in a per-category span so a measurement harness can attribute
            // recall time by category rather than seeing one opaque total. TimedAsync invokes its factory
            // synchronously (an async method runs to its first await, and that await IS the factory call),
            // which is what keeps the ranking-context contract below intact — the repositories still read
            // the ambient override while the task is *created*, exactly as they did before.
            var recentTask = recallOpts.MaxRecentMessages > 0
                ? TimedAsync("memory.recall.recent",
                    () => owned is null
                        ? _shortTerm.GetRecentMessagesAsync(request.SessionId, recallOpts.MaxRecentMessages, cancellationToken)
                        : owned.RecentAsync(request.SessionId, recallOpts.MaxRecentMessages, cancellationToken))
                : Empty<Message>();

            var relevantTask = hasEmbedding && recallOpts.MaxRelevantMessages > 0
                ? TimedAsync("memory.recall.messages",
                    () => SearchRelevantMessagesAsync(
                        owned,
                        request.SessionId,
                        queryEmbedding,
                        recallOpts.MaxRelevantMessages,
                        minScore,
                        recallOpts.IncludeDiagnostics,
                        cancellationToken))
                : Task.FromResult(RelevantMessageSearchResult.Empty);
            if (hasEmbedding)
                pastTask = SearchPastMessagesAsync(recallOpts, scope, request.SessionId, request.Question ?? request.Query,
                    queryEmbedding, minScore, asOfUtc: null, Remaining(recallOpts.LatencyBudget, budgetClock), cancellationToken);

            // D3 — apply the per-request query intent (latest/analog) as an ambient ranking override for
            // the long-term vector searches below. The long-term repositories read it synchronously while
            // each task is *created* (before their first await), so we reset it immediately after creating
            // them — there is no await in this region, so the override never leaks past this recall.
            bool overrideRanking = _rankingContext is not null && recallOpts.Intent != RankingIntent.Default;
            if (overrideRanking) _rankingContext!.Current = _options.Ranking.ForIntent(recallOpts.Intent);

            // Each section starts exactly one retrieval: the scored variant when this recall asked for
            // diagnostics and the provider can serve them, the pre-existing unscored one otherwise. The
            // unused handle is a completed Empty task, so nothing is ever retrieved twice.
            bool searchEntities = hasEmbedding && recallOpts.MaxEntities > 0;
            bool searchPreferences = hasEmbedding && recallOpts.MaxPreferences > 0;
            bool searchFacts = hasEmbedding && recallOpts.MaxFacts > 0;
            bool searchTraces = hasEmbedding && recallOpts.MaxTraces > 0;

            var entitiesTask = searchEntities && scoredLongTerm is null
                ? TimedAsync("memory.recall.entities",
                    () => _longTerm.SearchEntitiesAsync(queryEmbedding, EntitySearchLimit(recallOpts), minScore, scope, cancellationToken))
                : Empty<Entity>();
            var entitiesScoredTask = searchEntities && scoredLongTerm is not null
                ? TimedAsync("memory.recall.entities",
                    () => scoredLongTerm!.SearchEntitiesWithScoresAsync(queryEmbedding, EntitySearchLimit(recallOpts), minScore, scope, cancellationToken))
                : null;

            var preferencesTask = searchPreferences && scoredLongTerm is null
                ? TimedAsync("memory.recall.preferences",
                    () => _longTerm.SearchPreferencesAsync(queryEmbedding, recallOpts.MaxPreferences, minScore, scope, cancellationToken))
                : Empty<Preference>();
            var preferencesScoredTask = searchPreferences && scoredLongTerm is not null
                ? TimedAsync("memory.recall.preferences",
                    () => scoredLongTerm!.SearchPreferencesWithScoresAsync(queryEmbedding, recallOpts.MaxPreferences, minScore, scope, cancellationToken))
                : null;

            // The scored fact search takes the widest overload unconditionally because it can: the
            // expansion arguments below are the same values the unscored calls pass, and false/0/empty
            // reproduces the narrow overload exactly.
            // AREAS-P3-RERANK: a deeper pool for the passage scorer to choose from; with the option off, MaxFacts exactly.
            var factLimit = FactSearchLimit(recallOpts.MaxFacts, recallOpts.FactRerankPool, recallOpts.ExpandFactsByPredicate, recallOpts.FactSelectionReader);
            // Current needs the validity-aware overload even when scores are requested internally.
            // Use it for predicate expansion too, so both modes start with the same vector pool.
            var currentSearch = currentAt is not null && (scoredLongTerm is not null || recallOpts.ExpandFactsByPredicate)
                ? _longTerm as IScoredLongTermSearch : null;
            var factsScoredTask = searchFacts && period is not null && _longTerm is LongTermMemoryService historical
                ? TimedAsync("memory.recall.facts",
                    () => historical.SearchPeriodFactsAsync(queryEmbedding, factLimit, minScore, scope,
                        recallOpts, resolvedQueryRelations, period, knownAt, cancellationToken))
                : searchFacts && currentSearch is not null
                ? TimedAsync("memory.recall.facts",
                    () => currentSearch.SearchCurrentFactsWithScoresAsync(
                        queryEmbedding, factLimit, minScore, scope, recallOpts, resolvedQueryRelations, cancellationToken))
                : searchFacts && scoredLongTerm is not null
                ? TimedAsync("memory.recall.facts",
                    () => scoredLongTerm!.SearchFactsWithScoresAsync(
                        queryEmbedding, factLimit, minScore, scope,
                        recallOpts.ExpandFactsByPredicate,
                        recallOpts.ExpandFactsByPredicate ? recallOpts.MaxExpandedFacts : 0,
                        resolvedQueryRelations,
                        cancellationToken))
                : null;

            var factsTask = searchFacts && factsScoredTask is null
                ? TimedAsync("memory.recall.facts",
                    // Only the expansion path takes the wider overload. Off by default, the call is
                    // byte-for-byte the original, so no existing behaviour or contract shifts.
                    // Hoisted out of the call so the decision is observable. Which relations a
                    // question resolved to is the difference between "expansion had nothing to
                    // expand" and "expansion ran and did not help", and the two need opposite
                    // responses. It was computed inline and discarded, so no report could tell them
                    // apart - a multi-session question failing because its verb is absent from the
                    // table looked identical to one failing for any other reason.
                    () => recallOpts.ExpandFactsByPredicate
                        ? _longTerm.SearchFactsAsync(
                            queryEmbedding, factLimit, minScore, scope,
                            true, recallOpts.MaxExpandedFacts,
                            // J2.2. Empty unless explicitly enabled, and an unrecognised verb resolves
                            // to nothing, so both the option-off and the no-match paths reproduce the
                            // previous call exactly.
                            resolvedQueryRelations,
                            // Null keeps the pre-existing overload and the pre-existing behaviour;
                            // any value segregates derived facts so the accountant's output stops
                            // consuming the budget belonging to its own inputs.
                            recallOpts.MaxDerivedFacts,
                            cancellationToken)
                        // Custom providers can supply expanded rows through the existing contract.
                        // KeepCurrent checks those rows as well as additions from later stages.
                        // Same rule as the service below it: take the pre-existing overload unless the
                        // gate is on, so an ungated recall is byte-identical to what it always was.
                        : recallOpts.ValidTime == ValidTimeMode.Ignore
                            ? _longTerm.SearchFactsAsync(
                                queryEmbedding, factLimit, minScore, scope, cancellationToken)
                            : _longTerm.SearchFactsAsync(
                                queryEmbedding, recallOpts.ValidTime, factLimit, minScore,
                                scope, cancellationToken))
                : Empty<Fact>();

            // 30.7. Gated on BOTH the flag and ValidTimeMode.Current: firing reads a fact's valid-time
            // window, and a recall that is ignoring valid time has no window to read. Off ⇒ the task is
            // a completed empty result, so the section array below and every await on it are unchanged.
            //
            // `since` is the lookback, clamped by construction. There is no checkpoint store to consult
            // here -- the delta checkpoint is a caller-held token living in the MAF session state bag
            // (30.5), which the assembler cannot see -- so the stateless lookback is not a fallback, it
            // is the whole mechanism at this layer. That is a deliberate narrowing of the design, which
            // assumed a registered checkpoint store; a host that wants checkpoint-anchored firing has
            // the delta block for exactly that, and firing stays a pure function of the clock.
            fireProspective =
                period is null && recallOpts.ProspectiveFiring && recallOpts.ValidTime == ValidTimeMode.Current;
            var dueTask = fireProspective
                ? TimedAsync("memory.recall.due",
                    () => _longTerm.GetDueFactsAsync(
                        _clock.GetUtcNow() - recallOpts.DueLookback,
                        _clock.GetUtcNow(),
                        recallOpts.ExpiringWindow,
                        recallOpts.MaxDueItems,
                        scope,
                        cancellationToken))
                : Task.FromResult(ProspectiveDueResult.Empty);

            var tracesTask = searchTraces && scoredReasoning is null
                ? TimedAsync("memory.recall.traces",
                    () => _reasoning.SearchSimilarTracesAsync(
                        queryEmbedding,
                        // K5: was a hardcoded null, so the outcome filter the repository and its
                        // Cypher already supported could never be reached from automatic recall.
                        // A recalled trace is shown to the reader as precedent with nothing marking
                        // it as a failure, so imitating reasoning that did not work is worse than
                        // recalling nothing. Default stays null - today's behaviour - until measured.
                        recallOpts.SuccessfulTracesOnly,
                        recallOpts.MaxTraces, traceMinScore, scope, cancellationToken))
                : Empty<ReasoningTrace>();
            var tracesScoredTask = searchTraces && scoredReasoning is not null
                ? TimedAsync("memory.recall.traces",
                    () => scoredReasoning!.SearchSimilarTracesWithScoresAsync(
                        queryEmbedding, recallOpts.SuccessfulTracesOnly,
                        recallOpts.MaxTraces, traceMinScore, scope, cancellationToken))
                : null;

            if (overrideRanking) _rankingContext!.Current = null;

            // One handle per section, so a fault in any of them is still observed here rather than
            // surfacing later as an unobserved task exception.
            Task[] sections =
            [
                recentTask, relevantTask,
                entitiesScoredTask ?? (Task)entitiesTask,
                preferencesScoredTask ?? (Task)preferencesTask,
                factsScoredTask ?? (Task)factsTask,
                tracesScoredTask ?? (Task)tracesTask,
            ];

            // E-1. The identity hop is a SECOND round-trip that depends on the fact section, so it
            // cannot be one of the sections raced above -- it does not exist until they return. Left
            // unmeasured it would spend the caller's budget twice over, so the time already spent is
            // measured here and the hop gets only what is left.
            // Only an event anchor has spent part of the budget before this point.
            var searchBudget = budgetClock is null
                ? recallOpts.LatencyBudget
                : Remaining(recallOpts.LatencyBudget, budgetClock);
            if (searchBudget < TimeSpan.Zero) searchBudget = TimeSpan.Zero;
            budgetClock ??= recallOpts.LatencyBudget is null ? null : Stopwatch.StartNew();

            // Without a budget every section is read below, one after another. If an early one failed, the later ones
            // went on running after the recall had already thrown: unobserved database work, and failures nobody saw.
            // Let them all finish first, as the as-of path does; reading them in order reports the same result or the
            // same first failure as before. With a budget, WaitWithinBudgetAsync decides what is abandoned, as designed.
            if (recallOpts.LatencyBudget is null)
                await SettleAllAsync(sections).ConfigureAwait(false);

            // Rank 13. With no budget this is the original unconditional wait, byte for byte.
            if (searchBudget is { } latencyBudget
                && await WaitWithinBudgetAsync(sections, latencyBudget, cancellationToken).ConfigureAwait(false))
            {
                // Each unfinished section is replaced by an empty result AND recorded, because the two
                // have to be told apart downstream: "searched and found nothing" and "never came back"
                // produce an identical section, and only one of them means the answer is incomplete.
                budgetExceeded = true;
                if (DropIfUnfinished<IReadOnlyList<Message>>(ref recentTask, [])) droppedRecent = true;
                if (DropIfUnfinished(ref relevantTask, RelevantMessageSearchResult.Empty)) droppedRelevant = true;
                if (entitiesScoredTask is not null)
                    droppedEntities = DropIfUnfinished<IReadOnlyList<(Entity Entity, double Score)>>(ref entitiesScoredTask, []);
                else droppedEntities = DropIfUnfinished<IReadOnlyList<Entity>>(ref entitiesTask, []);
                if (preferencesScoredTask is not null)
                    droppedPreferences = DropIfUnfinished<IReadOnlyList<(Preference Preference, double Score)>>(ref preferencesScoredTask, []);
                else droppedPreferences = DropIfUnfinished<IReadOnlyList<Preference>>(ref preferencesTask, []);
                if (factsScoredTask is not null)
                    droppedFacts = DropIfUnfinished(ref factsScoredTask, new ScoredFactSearchResult([], []));
                else droppedFacts = DropIfUnfinished<IReadOnlyList<Fact>>(ref factsTask, []);
                if (tracesScoredTask is not null)
                    droppedTraces = DropIfUnfinished<IReadOnlyList<(ReasoningTrace Trace, double Score)>>(ref tracesScoredTask, []);
                else droppedTraces = DropIfUnfinished<IReadOnlyList<ReasoningTrace>>(ref tracesTask, []);

                _logger.LogWarning(
                    "Recall latency budget of {Budget}ms expired; returning partial context.",
                    latencyBudget.TotalMilliseconds);
            }

            recentMessages = await recentTask.ConfigureAwait(false);
            var relevantResult = await relevantTask.ConfigureAwait(false);
            relevantMessages = relevantResult.Messages;
            relevantMessageScores = relevantResult.ScoredMessages;

            if (entitiesScoredTask is null)
            {
                entities = await entitiesTask.ConfigureAwait(false);
            }
            else
            {
                entityScores = await entitiesScoredTask.ConfigureAwait(false);
                entities = entityScores.Select(static scored => scored.Entity).ToArray();
            }
            (entities, entityScores) = FillFoldedEntityPlaces(recallOpts, entities, entityScores);

            if (preferencesScoredTask is null)
            {
                preferences = await preferencesTask.ConfigureAwait(false);
            }
            else
            {
                preferenceScores = await preferencesScoredTask.ConfigureAwait(false);
                preferences = preferenceScores.Select(static scored => scored.Preference).ToArray();
            }

            if (factsScoredTask is null)
            {
                facts = await factsTask.ConfigureAwait(false);
            }
            else
            {
                // Facts are the one section where Items ⊋ the scored set: predicate expansion appends
                // facts retrieved by predicate rather than by similarity, so they arrive with no score
                // and are simply absent from factScores.
                var factResult = await factsScoredTask.ConfigureAwait(false);
                facts = factResult.Facts;
                factScores = factResult.Scored;
            }

            if (currentAt is { } poolTime)
                (facts, factScores) = KeepCurrent(facts, factScores, poolTime);

            // KEYED-RECALL (RecallRequest.AskedIdentity): facts the host's keys place on someone else leave before any reader.
            if (askedIdentity is not null)
                (facts, factScores) = await askedIdentity.ApplyAsync(facts, factScores, cancellationToken).ConfigureAwait(false);

            // READERS-TOGETHER (RecallOptions.ReadersTogether): the past-message reader is asked now, beside the fact reader's
            // calls; its picks join the messages where they do one at a time (below).
            if (recallOpts.ReadersTogether)
                pastRead = ReadPastMessagesAsync(pastTask, request.Question ?? request.Query, Remaining(recallOpts.LatencyBudget, budgetClock),
                    cancellationToken, recallOpts.PastMessagesKept,
                    recallOpts.PastConversationMessages > 0 ? trace : null, recallOpts.PastMessagesWithheldWhenPartlyCorrected);

            // AREAS-P3-RERANK: the passage scorer reads the pool with the question; recall keeps MaxFacts, best first.
            var splitOwner = LongTermMemoryService.SplitsShared(_options.SharedRecallBudget, scope) ? scope!.OwnerId : null;
            if (factLimit != recallOpts.MaxFacts)
                (facts, factScores) = await RerankFactPoolAsync(request.Question ?? request.Query, facts, factScores,
                    recallOpts.MaxFacts, splitOwner,
                    Remaining(recallOpts.LatencyBudget, budgetClock), cancellationToken, recallOpts.FactSelectionReader,
                    recallOpts.FactSelectionPicksOnly, factSelection, recallOpts.FactSelectionComplete, recallOpts.FactSelectionPickCap, trace,
                    recallOpts.FactSelectionHistoryNotes ? ResolveProjectionOptions(recallOpts.Projection) : null).ConfigureAwait(false);
            else if (trace is not null && recallOpts.FactSelectionReader && _lineJudge is null)
                TraceNoReader(trace, facts);

            if (period is null)
                facts = await ExpandByIdentityAsync(
                    facts, recallOpts, scope, cancellationToken,
                    remaining: Remaining(recallOpts.LatencyBudget, budgetClock))
                    .ConfigureAwait(false);

            if (tracesScoredTask is null)
            {
                traces = await tracesTask.ConfigureAwait(false);
            }
            else
            {
                traceScores = await tracesScoredTask.ConfigureAwait(false);
                traces = traceScores.Select(static scored => scored.Trace).ToArray();
            }

            // 30.7. Awaited outside the section array on purpose: firing has its own budget and must
            // not be dropped by the latency-budget sweep that replaces unfinished sections with
            // empties. A dropped reminder is silence, and silence here is indistinguishable from
            // "nothing was due" -- the one confusion this feature cannot afford.
            prospective = await dueTask.ConfigureAwait(false);
        }

        if (!prospective.IsEmpty)
        {
            // De-dup: a fact that is BOTH relevant and newly due renders only as due. Rendering it twice
            // would spend the budget twice on one fact and, worse, make the reminder look like a
            // coincidence of the query rather than something volunteered.
            var dueIds = prospective.Due.Select(f => f.FactId)
                .Concat(prospective.Expiring.Select(f => f.FactId))
                .ToHashSet(StringComparer.Ordinal);
            if (dueIds.Count > 0 && facts.Count > 0)
            {
                var kept = facts.Where(f => !dueIds.Contains(f.FactId)).ToArray();
                if (kept.Length != facts.Count)
                {
                    facts = kept;
                    // The scored set is filtered in lockstep: a score left behind for a fact no longer
                    // in Items is a ranked item pointing at nothing, which the projection layer reads.
                    factScores = factScores.Where(s => !dueIds.Contains(s.Fact.FactId)).ToArray();
                }
            }
        }

        if (currentAt is { } identityTime)
            (facts, factScores) = KeepCurrent(facts, factScores, identityTime);
        if (askedIdentity is not null)
            (facts, factScores) = await askedIdentity.ApplyAsync(facts, factScores, cancellationToken).ConfigureAwait(false);

        // J-6 (b). A plan that has begun takes over from the value it was planned to replace (now).
        // Two successive values can both be evidence about a year. A hand-over at today's
        // instant would incorrectly remove the earlier one.
        if (period is null)
            (facts, factScores) = HandOver(facts, factScores, _clock.GetUtcNow());

        // Look-ahead recall (RecallOptions.Upcoming, TimeWindows, OverlapExpansion): reads by date, after the scored
        // sections resolve, because overlap starts from what they found. With every flag off nothing below is issued.
        // A fact recalled by date renders in its own section only, never twice.
        var lookAhead = includeMemory && period is null
            ? await LookAheadAsync(request, recallOpts, facts, prospective, scope, cancellationToken).ConfigureAwait(false)
            : LookAheadResult.None;
        if (lookAhead.Ids.Count > 0 && facts.Count > 0)
        {
            var kept = facts.Where(f => !lookAhead.Ids.Contains(f.FactId)).ToArray();
            if (kept.Length != facts.Count)
            {
                facts = kept;
                factScores = factScores.Where(s => !lookAhead.Ids.Contains(s.Fact.FactId)).ToArray();
            }
        }

        if (period is null && includeMemory && EventDetailsOn(recallOpts))
            facts = await ExpandEventDetailsAsync(facts, lookAhead, prospective, recallOpts, scope,
                cancellationToken, Remaining(recallOpts.LatencyBudget, budgetClock)).ConfigureAwait(false);

        IReadOnlyDictionary<string, string> personSubjects = new Dictionary<string, string>(StringComparer.Ordinal);
        QuestionResolution? resolved = null;
        if (recallOpts.MaxRelatedPersonFacts is < 0 or > 8)
            throw new ArgumentOutOfRangeException(nameof(request), "Related person fact cap must be between 0 and 8.");
        RelatedRequest? route = null;
        if (period is null && includeMemory && PersonDetailsOn(recallOpts))
        {
            // These fallbacks also cover a name page that could not be completed
            // and a valid route whose direct fact did not survive selection.
            if (recallOpts.MaxRelatedPersonFacts > 0) RelatedOutcome("no_single_source");
            (facts, personSubjects, resolved, route) = await ExpandPersonDetailsAsync(facts, lookAhead, prospective, request.Question ?? request.Query,
                recallOpts, scope, cancellationToken, Remaining(recallOpts.LatencyBudget, budgetClock)).ConfigureAwait(false);
            if (route is not null)
                RelatedOutcome("route_filtered");
        }

        // SPEECH-RELATION-RECALL: one hop from a recalled connection to the owner, by a relation the question names, to
        // that one's live facts. Off (0) by default, and then nothing is read.
        if (period is null && includeMemory && recallOpts.MaxConnectionFacts != 0)
            facts = await ExpandConnectionsAsync(facts, lookAhead, prospective, request.Question ?? request.Query,
                recallOpts, scope, cancellationToken, Remaining(recallOpts.LatencyBudget, budgetClock)).ConfigureAwait(false);

        IReadOnlyList<RecalledRelationship> periodRelationships = [];
        if (period is not null && includeMemory && !droppedFacts)
        {
            var details = await AddPeriodDetailsAsync(request.Question ?? request.Query, recallOpts, facts,
                period, knownAt, scope, Remaining(recallOpts.LatencyBudget, budgetClock), cancellationToken)
                .ConfigureAwait(false);
            facts = details.Facts;
            periodRelationships = details.Links;
            budgetExceeded |= details.Expired;
        }

        if (currentAt is { } detailTime)
            (facts, factScores) = KeepCurrent(facts, factScores, detailTime);
        if (askedIdentity is not null)
        {
            (facts, factScores) = await askedIdentity.ApplyAsync(facts, factScores, cancellationToken).ConfigureAwait(false);
            if (askedIdentity.Removed > 0)
                _logger.LogDebug("Recall: {Removed} facts about someone the host's keys set apart were left out (KEYED-RECALL).", askedIdentity.Removed);
        }

        // PR260-N3, REV1-L10: the details above arrive after the hand-over to current values, so a value a begun plan
        // replaced could come back with them. Hand over again over everything recall now holds, the dated sections'
        // facts included as competitors (a plan found by date still replaces the old value), dropping only from the
        // relevant facts. Run every time, so what is dropped never depends on whether details happened to be added.
        if (period is null)
            (facts, factScores) = HandOverWithDated(facts, factScores, lookAhead, prospective, personSubjects, _clock.GetUtcNow());

        // 30.8. Runs AFTER the fact section resolves, because its trigger is what that section came
        // back with. One extra query, only on a thin recall, only with the flag on -- a well-answered
        // turn pays nothing at all.
        if (period is null)
            forgottenTopics = await ProbeForgottenAsync(
                recallOpts, effectiveQueryEmbedding, facts, scope, minScore, cancellationToken)
                .ConfigureAwait(false);

        if (graphRagTask != null)
            await graphRagTask.ConfigureAwait(false);

        string? graphRagContext = null;
        // K4: the items are retained, not only their joined text. They already carry SourceNodeIds,
        // Score and Metadata, and discarding them here is what left GraphRAG unattributable, and so
        // unmeasurable, in every quality run to date. The joined string is byte-identical to before.
        IReadOnlyList<GraphRagContextItem> graphRagItems = Array.Empty<GraphRagContextItem>();
        if (graphRagTask != null)
        {
            var graphRagResult = await graphRagTask.ConfigureAwait(false);
            if (graphRagResult?.Items is { Count: > 0 } items)
            {
                graphRagContext = string.Join("\n\n", items.Select(i => i.Text));
                graphRagItems = items;
            }
        }

        // 30.10. Fan-out runs AFTER the monolithic sections resolve and BEFORE the budget, which is
        // the only placement that satisfies both halves of the contract: the merge needs the
        // monolithic sets to compute unique contributions against, and the merged sections must go
        // through the existing truncation untouched so budgets are never multiplied.
        RecallFanOutReport? fanOutReport = null;
        IReadOnlyList<LegContribution> fanOutLegs = [];
        if (period is null && ShouldConsiderFanOut(request))
        {
            var fanOut = await RunFanOutAsync(
                request, recallOpts, scope, minScore,
                scoredLongTerm, scoredMessages, scoredReasoningHoisted,
                entities, entityScores, facts, factScores, preferences, preferenceScores,
                relevantMessages, relevantMessageScores, traces, traceScores,
                cancellationToken).ConfigureAwait(false);

            fanOutReport = fanOut.Report;
            entities = fanOut.Entities;
            // A sub-query can bring back a fact the look-ahead sections already hold: it stays in its date section only.
            facts = lookAhead.Ids.Count == 0 ? fanOut.Facts : fanOut.Facts.Where(f => !lookAhead.Ids.Contains(f.FactId)).ToArray();
            preferences = fanOut.Preferences;
            relevantMessages = fanOut.Messages;
            traces = fanOut.Traces;
            fanOutLegs = fanOut.Legs;
            if (currentAt is { } mergedTime)
                (facts, factScores) = KeepCurrent(facts, factScores, mergedTime);
        }

        // EPISODES-STATUS: the past messages are read now, after the fact selection reader, and the picks follow the
        // session's relevant messages (fan-out included), before the namesake filter, the budget and the line judge, which
        // see them as any recalled turn.
        (relevantMessages, relevantMessageScores) = WithPastMessages(relevantMessages, relevantMessageScores,
            await (pastRead ?? ReadPastMessagesAsync(pastTask, request.Question ?? request.Query, Remaining(recallOpts.LatencyBudget, budgetClock),
                cancellationToken, recallOpts.PastMessagesKept,
                    recallOpts.PastConversationMessages > 0 ? trace : null, recallOpts.PastMessagesWithheldWhenPartlyCorrected)).ConfigureAwait(false));

        // RECALL-NAMESAKE-LEAK: once the fact and message sections are final (fan-out included) and before the budget, the
        // items about a namesake of the one the question means leave. Off by default, and then nothing is read.
        if (period is null && includeMemory && recallOpts.NamesakeFilter)
            (facts, factScores, relevantMessages, relevantMessageScores) = await DropNamesakesAsync(request.Question ?? request.Query,
                facts, factScores, relevantMessages, relevantMessageScores, scope, cancellationToken,
                Remaining(recallOpts.LatencyBudget, budgetClock), trace).ConfigureAwait(false);

        if (period is not null)
        {
            facts = facts.Where(f => WithinPeriod(f, period, knownAt)).ToArray();
            var retained = facts.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
            factScores = factScores.Where(s => retained.Contains(s.Fact.FactId)).ToArray();
        }

        // Apply context budget if configured
        var budget = _options.ContextBudget;
        bool truncated = false;

        if (budget.MaxTokens.HasValue || budget.MaxCharacters.HasValue)
        {
            // The look-ahead sections keep their own item caps but count toward the total: they are charged first
            // (trimmed, overlap first, only when they alone exceed it) and the other sections share what is left.
            // With look-ahead off they are empty and nothing here changes.
            // Under TruncationStrategy.Fail nothing is trimmed: an over-budget context reaches the failure the host chose.
            var lookAheadTrimmed = false;
            var reserved = 0;
            if (lookAhead.Ids.Count > 0)
            {
                if (budget.TruncationStrategy != TruncationStrategy.Fail)
                    (lookAhead, lookAheadTrimmed) = FitLookAhead(lookAhead, ResolveMaxChars(budget));
                reserved = LookAheadChars(lookAhead);
            }

            (recentMessages, relevantMessages, entities, preferences, facts, traces, graphRagContext, truncated) =
                ApplyBudget(budget, recentMessages, relevantMessages, entities, preferences, facts, traces, graphRagContext, reserved);
            truncated |= lookAheadTrimmed;
        }

        // R4. SurvivedBudget is MEASURED here, after truncation, rather than predicted before it. The
        // two counts were previously the same variable computed pre-budget -- one number reported as
        // two distinct quantities, and the §6 ship/no-ship metric reads both, so it would have
        // over-counted successes by construction.
        if (fanOutReport is not null && fanOutLegs.Count > 0)
        {
            var survivingIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entity in entities) survivingIds.Add(entity.EntityId);
            foreach (var fact in facts) survivingIds.Add(fact.FactId);
            foreach (var preference in preferences) survivingIds.Add(preference.PreferenceId);
            foreach (var message in relevantMessages) survivingIds.Add(message.MessageId);
            foreach (var reasoningTrace in traces) survivingIds.Add(reasoningTrace.TraceId);

            fanOutReport = fanOutReport with
            {
                SubQueries = [.. fanOutLegs.Select(leg => new SubQueryYield
                {
                    Affinity = leg.Affinity,
                    QueryText = leg.QueryText,
                    ItemsRetrieved = leg.ItemsRetrieved,
                    UniqueContributions = leg.ContributedIds.Count,
                    SurvivedBudget = leg.ContributedIds.Count(survivingIds.Contains),
                })],
            };
        }

        int estimatedChars = ContextBudgetEstimator.EstimateChars(recentMessages)
            + ContextBudgetEstimator.EstimateChars(relevantMessages)
            + ContextBudgetEstimator.EstimateChars(entities)
            + ContextBudgetEstimator.EstimateChars(preferences)
            + ContextBudgetEstimator.EstimateChars(facts)
            + ContextBudgetEstimator.EstimateChars(traces)
            + (graphRagContext?.Length ?? 0);

        // Built after budgeting, because ContextRank means "position among the items that SURVIVED the
        // budget" while RetrievalRank keeps the provider's original ordering. Off by default: every
        // section then keeps its Array.Empty default and none of this runs.
        IReadOnlyList<MemoryContextRankedItem> relevantRanked = Array.Empty<MemoryContextRankedItem>();
        IReadOnlyList<MemoryContextRankedItem> entityRanked = Array.Empty<MemoryContextRankedItem>();
        IReadOnlyList<MemoryContextRankedItem> preferenceRanked = Array.Empty<MemoryContextRankedItem>();
        IReadOnlyList<MemoryContextRankedItem> factRanked = Array.Empty<MemoryContextRankedItem>();
        IReadOnlyList<MemoryContextRankedItem> traceRanked = Array.Empty<MemoryContextRankedItem>();

        if (recallOpts.IncludeDiagnostics)
        {
            // Any section whose scores stayed empty (provider without the scored contract, or a section
            // that was never searched) falls straight back out of BuildRankedItems as empty — an
            // unscoreable section reports nothing rather than a made-up score.
            relevantRanked = BuildRankedItems(relevantMessages, relevantMessageScores, static m => m.MessageId);
            entityRanked = BuildRankedItems(entities, entityScores, static e => e.EntityId);
            preferenceRanked = BuildRankedItems(preferences, preferenceScores, static p => p.PreferenceId);
            factRanked = BuildRankedItems(facts, factScores, static f => f.FactId);
            traceRanked = BuildRankedItems(traces, traceScores, static t => t.TraceId);
        }

        // 17.4b. Reranking (R6 node-distance, R7 mention-frequency). Applied to FACTS, the section both
        // shipped rerankers were written for. The candidate list is rebuilt here rather than reused
        // from the diagnostics block above, because diagnostics are opt-in: depending on them would
        // make reordering happen only for callers who had asked to be told about it.
        if (facts.Count > 1 && _rerankers.Any(reranker => reranker.IsEnabled))
        {
            var rerankCandidates = BuildRankedItems(facts, factScores, static f => f.FactId);
            if (rerankCandidates.Count == facts.Count)
            {
                facts = await RerankSectionAsync(
                    facts, rerankCandidates,
                    new MemoryRerankContext(request.Query, rerankEmbedding, scope, MemoryItemKind.Fact),
                    static f => f.FactId, cancellationToken).ConfigureAwait(false);
                if (recallOpts.IncludeDiagnostics)
                    factRanked = BuildRankedItems(facts, factScores, static f => f.FactId);
            }
        }

        // The direct evidence must survive reranking and the caller's budget. Only
        // spare room may be spent on a related person. Never bypass a namesake filter.
        if (route is not null && !recallOpts.NamesakeFilter && scope.HasOwnerFilter &&
            facts.Any(f => f.FactId == route.FactId))
        {
            var space = ResolveMaxChars(budget) - estimatedChars - LookAheadChars(lookAhead);
            var additions = await ReadRelatedAsync(route, facts, lookAhead, prospective, scope, request.Question ?? request.Query,
                recallOpts.MaxRelatedPersonFacts, space,
                Remaining(recallOpts.LatencyBudget, budgetClock),
                cancellationToken).ConfigureAwait(false);
            if (additions.Count > 0)
            {
                facts = [.. facts, .. additions];
                estimatedChars += ContextBudgetEstimator.EstimateChars(additions);
            }
        }

        // 30.4. The deterministic tier: a point-read by owner, not a vector competition, so it cannot
        // be starved the way the sections above measurably are (an owner's own facts inside the global
        // top-60 averaged 7, minimum 1; one real question retrieved ZERO from a graph holding 504 of
        // its own). Null unless the tier is enabled AND the recall resolved to a concrete owner.
        var workingMemory = workingMemoryRead is not null
            ? await workingMemoryRead.ConfigureAwait(false)
            : _workingMemory is not null && !string.IsNullOrWhiteSpace(scope?.OwnerId)
                ? await _workingMemory.GetAsync(scope!.OwnerId!, cancellationToken).ConfigureAwait(false)
                : null;

        // 30.2. After truncation AND after reranking, so projection describes exactly the items that
        // reach the prompt in the order they will be rendered. Null unless a feature is enabled.
        var projection = await ProjectAsync(
            projectionOpts, scope, entities, facts, preferences, traces,
            recentMessages, relevantMessages,
            entityScores, factScores, preferenceScores, traceScores,
            cancellationToken).ConfigureAwait(false);

        // 30.8 precedence. A tombstone and a no-direct-match line make overlapping claims about the
        // same empty section, and the tombstone is strictly the more informative: "nothing closely
        // matched" versus "I knew things about X and let them go". Rendering both says it twice and
        // then disagrees with itself about how much is known. Resolved HERE, once, rather than in each
        // surface that renders them.
        if (forgottenTopics.Count > 0)
            projection = SuppressNoDirectMatch(projection, Projection.ProjectionSectionKeys.Facts);

        // 36.7. How the recalled entities relate, from the entities that reach the prompt. Off unless asked for.
        // J-7: and the people and things the recalled facts name ("Daniel | works as | chef" brings "Priya Nair married
        // to Daniel" to "what does my manager's husband do?"), even when those entities were not recalled themselves.
        IReadOnlyList<string> factNames = period is null && recallOpts.MaxRelationships > 0 ? NamesIn(facts) : [];
        // R9-REL-BY-ID: a fact identity has placed brings its entity's connections by id instead of its names.
        IReadOnlyList<string> boundIds = [];
        if (period is null && recallOpts.MaxRelationships > 0 && recallOpts.RelationshipsByBoundIdentity && facts.Count > 0)
            (boundIds, factNames) = await BoundRelationshipEndsAsync(facts, scope, cancellationToken).ConfigureAwait(false);
        var relationships = period is null && recallOpts.MaxRelationships > 0 && (entities.Count > 0 || boundIds.Count > 0 || factNames.Count > 0)
            ? await RelationshipsAmongAsync(entities, boundIds, factNames, recallOpts.MaxRelationships, scope, cancellationToken).ConfigureAwait(false)
            : periodRelationships;

        var context = new MemoryContext
        {
            SessionId = request.SessionId,
            AssembledAtUtc = _clock.GetUtcNow(),
            QueryEmbeddingUnavailable = queryEmbeddingUnavailable,
            Projection = projection,
            SeparatesSharedKnowledge = SharedBudgetFor(scope, _options.SharedRecallBudget) is not null,
            RelevantRelationships = new MemoryContextSection<RecalledRelationship> { Items = relationships },
            // PROFILE-GATE (RecallOptions.FactSelectionProfileMinPicks): the profile yields once the reader kept enough picks.
            WorkingMemoryBlock = recallOpts.FactSelectionProfileMinPicks > 0 && factSelection?.PicksKept >= recallOpts.FactSelectionProfileMinPicks
                ? null : workingMemory?.Text,
            WorkingMemoryBuiltAtUtc = workingMemory?.BuiltAtUtc,
            // 30.10. Null unless the planner ran at all -- see RecallFanOutReport's remarks: null,
            // declined, and fired-but-useless are three states that must stay distinguishable.
            FanOutReport = fanOutReport,
            RecentMessages = new MemoryContextSection<Message>
            {
                Items = recentMessages,
                // No vector involved: session-scoped and time-ordered, so the limit alone decides.
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(recallOpts.MaxRecentMessages > 0, recallOpts.MaxRecentMessages,
                        recentMessages, Array.Empty<MemoryContextRankedItem>(), minScore, droppedRecent)
                    : null
            },
            RelevantMessages = new MemoryContextSection<Message>
            {
                Items = relevantMessages,
                RankedItems = relevantRanked,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(vectorSearchRan && recallOpts.MaxRelevantMessages > 0,
                        recallOpts.MaxRelevantMessages, relevantMessages, relevantRanked, minScore, droppedRelevant)
                    : null
            },
            RelevantEntities = new MemoryContextSection<Entity>
            {
                Items = entities,
                RankedItems = entityRanked,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(vectorSearchRan && recallOpts.MaxEntities > 0,
                        recallOpts.MaxEntities, entities, entityRanked, minScore, droppedEntities)
                    : null
            },
            RelevantPreferences = new MemoryContextSection<Preference>
            {
                Items = preferences,
                RankedItems = preferenceRanked,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(vectorSearchRan && recallOpts.MaxPreferences > 0,
                        recallOpts.MaxPreferences, preferences, preferenceRanked, minScore, droppedPreferences)
                    : null
            },
            RelevantFacts = new MemoryContextSection<Fact>
            {
                Items = facts,
                RankedItems = factRanked,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(vectorSearchRan && recallOpts.MaxFacts > 0,
                        recallOpts.MaxFacts, facts, factRanked, minScore, droppedFacts)
                    : null
            },
            SimilarTraces = new MemoryContextSection<ReasoningTrace>
            {
                Items = traces,
                RankedItems = traceRanked,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(vectorSearchRan && recallOpts.MaxTraces > 0,
                        recallOpts.MaxTraces, traces, traceRanked, minScore, droppedTraces)
                    : null
            },
            // 30.7. Diagnosed as SEARCHED only when firing actually ran, so a host whose custom
            // ILongTermMemoryService silently hits the DIM's empty default sees "never searched" rather
            // than "nothing was due". Those are opposite conclusions, and the shipped-but-unreachable
            // trap is precisely that they look identical from outside.
            DueFacts = new MemoryContextSection<Fact>
            {
                Items = prospective.Due,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(fireProspective, recallOpts.MaxDueItems, prospective.Due, [], minScore)
                    : null
            },
            ExpiringFacts = new MemoryContextSection<Fact>
            {
                Items = prospective.Expiring,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(fireProspective, recallOpts.MaxDueItems, prospective.Expiring, [], minScore)
                    : null
            },
            UpcomingFacts = new MemoryContextSection<Fact>
            {
                Items = lookAhead.Upcoming,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(lookAhead.FiredUpcoming, recallOpts.MaxUpcomingItems, lookAhead.Upcoming, [], minScore)
                    : null
            },
            WindowFacts = new MemoryContextSection<Fact>
            {
                Items = lookAhead.Window,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(lookAhead.FiredWindow, recallOpts.MaxWindowItems, lookAhead.Window, [], minScore)
                    : null
            },
            OverlappingFacts = new MemoryContextSection<Fact>
            {
                Items = lookAhead.Overlapping,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(lookAhead.FiredOverlap, recallOpts.MaxOverlapItems, lookAhead.Overlapping, [], minScore)
                    : null
            },
            ResolvedTimeWindow = period ?? lookAhead.ResolvedWindow,
            ForgottenTopics = forgottenTopics,
            GraphRagContext = graphRagContext,
            GraphRagItems = graphRagItems,
            ResolvedQueryRelations = resolvedQueryRelations,
            BlendMode = blendMode,
            Truncated = truncated,
            LatencyBudgetExceeded = budgetExceeded
        };

        _logger.LogDebug(
            "Assembled context for session {SessionId}: {Chars} chars (~{Tokens} tokens), truncated={Truncated}",
            request.SessionId, estimatedChars, estimatedChars / 4, truncated);

        // RECALL-LINE-JUDGE: last, on the context as it will reach the prompt (after the budget, the working memory and the
        // relationships), the lines about a namesake of the one the question asks about leave. Off by default: nothing read.
        // ONE-GATE-EVERY-LANE: the host key's veto reaches the lanes after the facts, before the judge reads them.
        if (includeMemory && recallOpts.Proof.OneGateEveryLane)
            context = ApplyKeyedVetoToLanes(askedIdentity, context, trace);
        if (includeMemory && recallOpts.NamesakeLineJudge)
            context = await JudgeNamesakeLinesAsync(request.Question ?? request.Query, context, recallOpts.NamesakeLineJudgeTurns,
                recallOpts.NamesakeLineJudgePreferences, resolved, scope, cancellationToken,
                Remaining(recallOpts.LatencyBudget, budgetClock), trace, recallOpts.Proof.OneGateEveryLane).ConfigureAwait(false);

        // EVIDENCE-EDITOR: after the line judge, on the context as it will reach the prompt; a question naming a contested
        // person gets its evidence written. Off by default: nothing read.
        if (includeMemory && recallOpts.ContestedEvidenceEditor)
            context = await EditContestedEvidenceAsync(request.Question ?? request.Query, context, scope, cancellationToken,
                Remaining(recallOpts.LatencyBudget, budgetClock), recallOpts.EvidenceEditorEveryQuestion,
                recallOpts.EvidenceEditorNameHop, recallOpts.EvidenceEditorHopByQuestion, trace).ConfigureAwait(false);

        // ENTITIES-AFTER-PICKS (RecallOptions.FactSelectionDropsEntities): last, once a readable reply placed the reader's picks,
        // the entities block leaves. The judge and the editor above read it as before, so no model request changes.
        if (recallOpts.FactSelectionDropsEntities && factSelection?.PicksKept is not null)
            context = WithoutEntities(context);

        return context;
    }

    /// <inheritdoc/>
    public Task<MemoryContext> AssembleContextAsOfAsync(
        RecallRequest request,
        DateTimeOffset asOf,
        DateTimeOffset? systemAsOf = null,
        CancellationToken cancellationToken = default)
        // Single-clock recall is the bitemporal recall with both clocks equal (D6): default systemAsOf to
        // asOf — validAsOf == systemAsOf binds every filter to the same instant.
    {
        // TRACE-2b: null with no sink registered; the recall then runs exactly as before.
        var trace = _trace is null ? null : RecallTrace.Begin(_trace, _clock, request.Question ?? request.Query);
        var run = AssembleContextAsOfCoreAsync(request, asOf, systemAsOf ?? asOf, trace, cancellationToken);
        return trace is null ? run : FinishTraceAsync(run, trace, asOf: true);
    }

    private async Task<MemoryContext> AssembleContextAsOfCoreAsync(
        RecallRequest request,
        DateTimeOffset validAsOf,
        DateTimeOffset systemAsOf,
        RecallTrace? trace,
        CancellationToken cancellationToken = default)
    {
        _logger.LogDebug(
            "Assembling bitemporal memory context for session {SessionId} validAsOf {ValidAsOf} systemAsOf {SystemAsOf}",
            request.SessionId, validAsOf, systemAsOf);

        // 25.2. `MemoryOptions.Recall` is the APPLICATION's default; `RecallOptions.Default` is the
        // library's. A caller who did not set RecallRequest.Options gets the former, not the latter.
        //
        // Without this the configured value was read by almost nobody: RecallRequest.Options defaults
        // to the static RecallOptions.Default singleton, so a host that tuned recall depth or
        // similarity through MemoryOptions saw no effect on any direct RecallAsync call -- the option
        // bound, validated, and changed nothing.
        //
        // Reference equality is exactly the right test: RecallOptions.Default is a singleton, so this
        // is true precisely when the caller left the property alone. And it is a no-op for anyone who
        // has not configured anything, because MemoryOptions.Recall itself defaults to that same
        // instance -- so the unconfigured path stays byte-identical.
        var recallOpts = EffectiveRecall(request.Options, _options.Recall);
        if (recallOpts.EventDetails == true)
            throw new NotSupportedException("EventDetails currently supports live recall only; historical identity expansion is not available.");
        if (recallOpts.PersonDetails == true)
            throw new NotSupportedException("PersonDetails currently supports live recall only; historical identity expansion is not available.");
        var projectionOpts = ResolveProjectionOptions(recallOpts.Projection);
        // 30.3. Traces get their own floor. At the shared 0.7 default procedure retrieval NEVER
        // abstains -- every threshold from 0.00 to 0.86 behaves identically, a measured dead zone --
        // and an agent handed a confident wrong procedure executes it where one handed nothing
        // investigates. Null (the default) resolves to MinSimilarityScore, so this is byte-identical.
        var traceMinScore = recallOpts.EffectiveTraceMinScore;
        var minScore = recallOpts.MinSimilarityScore;

        // R1 (IC5): scope temporal recall to the requesting owner, identically to the live path --
        // through the same central isolation policy (#100) as AssembleContextAsync.
        var scope = _isolationPolicy.ResolveReadScope(
            recallOpts.Scope, request.UserId, nameof(AssembleContextAsOfAsync), MemoryOperationAccess.Tenant);
        if (trace is not null) trace.OwnerId = scope.OwnerId;
        var owned = StrictChat(scope, systemAsOf);

        // Same elision as the live path, asserted separately rather than assumed: these two paths have
        // already diverged once on a single option (SuccessfulTracesOnly is passed live and hardcoded
        // null here), so "it mirrors the live path" is not a safe thing to take on trust.
        var queryEmbedding = request.QueryEmbedding
            ?? (NeedsQueryEmbedding(recallOpts)
                ? await _embeddingOrchestrator.EmbedQueryAsync(request.Query, cancellationToken).ConfigureAwait(false)
                : Array.Empty<float>());

        // Vector searches require a non-empty embedding. A blank query, or a transient embedding-generation
        // failure (degrades to an empty vector), would otherwise issue a zero-dimension vector query which
        // the index REJECTS — throwing instead of returning empty. Mirror the live AssembleContextAsync
        // guard so temporal recall degrades gracefully to recent messages + empty semantic sections.
        bool hasEmbedding = queryEmbedding is { Length: > 0 };
        bool queryEmbeddingUnavailable = request.QueryEmbedding is null && NeedsQueryEmbedding(recallOpts) && !hasEmbedding
                                         && !string.IsNullOrWhiteSpace(request.Query);
        static Task<IReadOnlyList<T>> Empty<T>() => Task.FromResult<IReadOnlyList<T>>(Array.Empty<T>());

        // D6 clock mapping: the transaction clock ($systemAsOf) bounds every record's existence, so
        // messages, entities, preferences, and traces — which have no valid-time window — observe only
        // systemAsOf. Facts additionally observe the valid-time clock ($validAsOf) for their validity
        // window. When the clocks are equal (single-clock recall) this is byte-for-byte the old behaviour.
        // Each is gated on its own MaxX > 0 (#88), same as the live AssembleContextAsync path: skip the
        // call entirely for a category a task-aware recall policy has excluded.
        var recentTask = recallOpts.MaxRecentMessages > 0
            ? owned is null
                ? _shortTerm.GetRecentMessagesAsOfAsync(request.SessionId, systemAsOf, recallOpts.MaxRecentMessages, cancellationToken)
                : owned.RecentAsync(request.SessionId, recallOpts.MaxRecentMessages, cancellationToken)
            : Empty<Message>();

        // Same diagnostics gate as the live path, because this assembles the same five sections from a
        // second code path — an instrument wired into only one of the two recall paths would report a
        // point-in-time recall as unscored when it merely went the other way. Null when diagnostics are
        // off (the default), and every call below is then the pre-existing one.
        // 30.2 widens it here too, for the same reason the elision above is asserted rather than
        // trusted: a projection wired into only one of the two recall paths would silently produce an
        // unprojected context for every as-of recall, and these paths have already diverged once.
        var needsScores = recallOpts.IncludeDiagnostics || projectionOpts.AnnotateMatchQuality;
        var scoredLongTerm = needsScores ? _longTerm as IScoredLongTermSearch : null;
        var scoredReasoning = needsScores ? _reasoning as IScoredTraceSearch : null;
        bool searchEntities = hasEmbedding && recallOpts.MaxEntities > 0;
        bool searchPreferences = hasEmbedding && recallOpts.MaxPreferences > 0;
        bool searchFacts = hasEmbedding && recallOpts.MaxFacts > 0;
        bool searchTraces = hasEmbedding && recallOpts.MaxTraces > 0;

        // 25.5. The same per-request ranking intent the live path applies (D3). Without it, an as-of
        // recall asking for `latest` or `analog` intent was silently ranked by the default policy --
        // the option was accepted, and the only difference between the two paths was that one obeyed
        // it. Identical mechanics to the live path: the repositories read the ambient context
        // synchronously while each task is CREATED, before its first await, so it is reset immediately
        // after creation and there is no await in the region for it to leak past.
        bool overrideRanking = _rankingContext is not null && recallOpts.Intent != RankingIntent.Default;
        if (overrideRanking) _rankingContext!.Current = _options.Ranking.ForIntent(recallOpts.Intent);

        var entitiesTask = searchEntities && scoredLongTerm is null
            ? _longTerm.SearchEntitiesAsOfAsync(queryEmbedding, systemAsOf, EntitySearchLimit(recallOpts), minScore, scope, cancellationToken)
            : Empty<Entity>();
        var entitiesScoredTask = searchEntities && scoredLongTerm is not null
            ? scoredLongTerm!.SearchEntitiesAsOfWithScoresAsync(queryEmbedding, systemAsOf, EntitySearchLimit(recallOpts), minScore, scope, cancellationToken)
            : null;

        var preferencesTask = searchPreferences && scoredLongTerm is null
            ? _longTerm.SearchPreferencesAsOfAsync(queryEmbedding, systemAsOf, recallOpts.MaxPreferences, minScore, scope, cancellationToken)
            : Empty<Preference>();
        var preferencesScoredTask = searchPreferences && scoredLongTerm is not null
            ? scoredLongTerm!.SearchPreferencesAsOfWithScoresAsync(queryEmbedding, systemAsOf, recallOpts.MaxPreferences, minScore, scope, cancellationToken)
            : null;

        // W1c. The same J2.2 resolution the live path performs, computed here rather than shared,
        // because the two paths already diverged once on a single option and "it mirrors the live
        // path" is not safe to take on trust.
        var resolvedQueryRelations = recallOpts.ExpandFactsByPredicate && recallOpts.ResolveQueryRelations
            ? MemoryRelationLexicon.Default.ResolveQuestion(request.Query)
            : Array.Empty<string>();

        // AREAS-P3-WHY: the same pool the live path asks for (when one is set and a scorer is registered), so a question with a date
        // in it, which routes here, is reranked as every other question is. No scorer, or 0: MaxFacts exactly as before.
        var factLimit = FactSearchLimit(recallOpts.MaxFacts, recallOpts.FactRerankPool, recallOpts.ExpandFactsByPredicate, recallOpts.FactSelectionReader);
        var factsTask = searchFacts && scoredLongTerm is null
            // Only the expansion path takes the wider overload. When expansion is off the call is
            // byte-for-byte the pre-W1c one, which is what keeps every sealed as-of measurement
            // comparable -- and an implementor who overrode only the narrow overload keeps being
            // consulted, rather than silently losing the call to a default interface method.
            ? (recallOpts.ExpandFactsByPredicate
                ? _longTerm.SearchFactsAsOfAsync(
                    queryEmbedding, validAsOf, factLimit, minScore, scope, systemAsOf,
                    // THE INVARIANT: both clocks travel with the expansion. An expanded hop that
                    // dropped them would return a relation "whole" as of NOW inside an answer that
                    // claims to be as of `validAsOf`.
                    true, recallOpts.MaxExpandedFacts, resolvedQueryRelations, cancellationToken)
                : _longTerm.SearchFactsAsOfAsync(
                    queryEmbedding, validAsOf, factLimit, minScore, scope, systemAsOf,
                    cancellationToken))
            : Empty<Fact>();
        var factsScoredTask = searchFacts && scoredLongTerm is not null
            ? scoredLongTerm!.SearchFactsAsOfWithScoresAsync(queryEmbedding, validAsOf, factLimit, minScore, scope, systemAsOf, cancellationToken)
            : null;

        var tracesTask = searchTraces && scoredReasoning is null
            // Same option, same meaning, both recall paths. This was a hardcoded null while the live
            // path (line ~267) forwarded the caller's choice, so asking for successful-only was honoured
            // by AssembleContextAsync and silently ignored here. Point-in-time semantics do not justify
            // dropping it: ReasoningQueries.SearchByTaskVectorAsOf applies the same
            // `node.success = $successFilter` predicate as the live query, adds only
            // `node.started_at <= datetime($asOf)`, and returns the trace's present-time success on the
            // row either way — so filtering on it reveals nothing the result did not already carry.
            // Default is null, so unset behaviour here is byte-for-byte what it was.
            ? _reasoning.SearchSimilarTracesAsOfAsync(queryEmbedding, systemAsOf, recallOpts.SuccessfulTracesOnly, recallOpts.MaxTraces, traceMinScore, scope, cancellationToken)
            : Empty<ReasoningTrace>();
        var tracesScoredTask = searchTraces && scoredReasoning is not null
            ? scoredReasoning!.SearchSimilarTracesAsOfWithScoresAsync(
                queryEmbedding, systemAsOf, recallOpts.SuccessfulTracesOnly, recallOpts.MaxTraces, traceMinScore, scope, cancellationToken)
            : null;

        // B-6 (the bitemporal recheck). A date in the question routes here, and this path ran no message search: "what
        // did we talk about last weekend?" lost its messages. The session's relevant messages, found as the live path finds
        // them, kept to those said by the transaction instant and not withdrawn by then: GetRecentMessagesAsOf's rule. A
        // session-only search misses messages withdrawn later. Strict chat checks the transaction instant
        // before limiting either page, so both pages observe the same visibility rule.
        var relevantTask = hasEmbedding && recallOpts.MaxRelevantMessages > 0
            ? SearchRelevantMessagesAsync(
                owned, request.SessionId, queryEmbedding, recallOpts.MaxRelevantMessages, minScore,
                includeDiagnostics: false, cancellationToken)
            : Task.FromResult(RelevantMessageSearchResult.Empty);
        // EPISODES-STATUS: the owner's past messages said by the transaction instant, with their facts' status then.
        var pastTask = hasEmbedding
            ? SearchPastMessagesAsync(recallOpts, scope, request.SessionId, request.Question ?? request.Query,
                queryEmbedding!, minScore, systemAsOf, remaining: null, cancellationToken)
            : NoPastMessages;

        // Reset before the first await, exactly as the live path does.
        if (overrideRanking) _rankingContext!.Current = null;

        await Task.WhenAll(
            recentTask,
            relevantTask,
            entitiesScoredTask ?? (Task)entitiesTask,
            preferencesScoredTask ?? (Task)preferencesTask,
            factsScoredTask ?? (Task)factsTask,
            tracesScoredTask ?? (Task)tracesTask).ConfigureAwait(false);

        var recentMessages = await recentTask.ConfigureAwait(false);
        IReadOnlyList<Message> relevantMessages = [.. (await relevantTask.ConfigureAwait(false)).Messages
            .Where(m => m.TimestampUtc <= systemAsOf && (m.InvalidatedAtUtc is null || m.InvalidatedAtUtc > systemAsOf))];
        relevantMessages = WithPastMessages(relevantMessages, [],
            await ReadPastMessagesAsync(pastTask, request.Question ?? request.Query, remaining: null, cancellationToken,
                recallOpts.PastMessagesKept, recallOpts.PastConversationMessages > 0 ? trace : null,
                recallOpts.PastMessagesWithheldWhenPartlyCorrected).ConfigureAwait(false)).Messages;

        // Scores for the sections that were searched with the scored contract; empty — never fabricated —
        // for any section that was not.
        IReadOnlyList<(Entity Entity, double Score)> entityScores = Array.Empty<(Entity, double)>();
        IReadOnlyList<(Preference Preference, double Score)> preferenceScores = Array.Empty<(Preference, double)>();
        IReadOnlyList<(Fact Fact, double Score)> factScores = Array.Empty<(Fact, double)>();
        IReadOnlyList<(ReasoningTrace Trace, double Score)> traceScores = Array.Empty<(ReasoningTrace, double)>();

        IReadOnlyList<Entity> entities;
        if (entitiesScoredTask is null)
        {
            entities = await entitiesTask.ConfigureAwait(false);
        }
        else
        {
            entityScores = await entitiesScoredTask.ConfigureAwait(false);
            entities = entityScores.Select(static scored => scored.Entity).ToArray();
        }
        (entities, entityScores) = FillFoldedEntityPlaces(recallOpts, entities, entityScores);

        IReadOnlyList<Preference> preferences;
        if (preferencesScoredTask is null)
        {
            preferences = await preferencesTask.ConfigureAwait(false);
        }
        else
        {
            preferenceScores = await preferencesScoredTask.ConfigureAwait(false);
            preferences = preferenceScores.Select(static scored => scored.Preference).ToArray();
        }

        IReadOnlyList<Fact> facts;
        if (factsScoredTask is null)
        {
            facts = await factsTask.ConfigureAwait(false);
        }
        else
        {
            // Predicate expansion does not run on the point-in-time path, so similarity accounts for
            // every fact retrieved here. Identity expansion below can still append unscored ones, so
            // Items and Scored are no longer guaranteed equal -- they were, before E-1.
            factScores = await factsScoredTask.ConfigureAwait(false);
            facts = factScores.Select(static scored => scored.Fact).ToArray();
        }

        // AREAS-P3-WHY: the passage scorer reads the as-of pool with the question; recall keeps MaxFacts, best first. It only
        // orders facts already read as of the instant, so nothing of the present enters the reconstruction.
        // ENTITIES-AFTER-PICKS (RecallOptions.FactSelectionDropsEntities): the outcome only records whether a reply was read; the
        // as-of path has no lane or anchor, so nothing else of it is used.
        var asOfSelection = recallOpts.FactSelectionDropsEntities && recallOpts.FactSelectionReader && _lineJudge is not null
            ? new FactSelectionOutcome() : null;
        // KEYED-RECALL, as in live recall.
        var asOfAsked = AskedIdentityFor(request, scope, trace);
        if (asOfAsked is not null)
            (facts, factScores) = await asOfAsked.ApplyAsync(facts, factScores, cancellationToken).ConfigureAwait(false);
        if (factLimit != recallOpts.MaxFacts)
            (facts, factScores) = await RerankFactPoolAsync(request.Question ?? request.Query, facts, factScores,
                recallOpts.MaxFacts, LongTermMemoryService.SplitsShared(_options.SharedRecallBudget, scope) ? scope!.OwnerId : null,
                remaining: null, cancellationToken, recallOpts.FactSelectionReader,
                    recallOpts.FactSelectionPicksOnly, asOfSelection, recallOpts.FactSelectionComplete, recallOpts.FactSelectionPickCap, trace,
                    recallOpts.FactSelectionHistoryNotes ? ResolveProjectionOptions(recallOpts.Projection) : null).ConfigureAwait(false);
        else if (trace is not null && recallOpts.FactSelectionReader && _lineJudge is null)
            TraceNoReader(trace, facts);

        facts = await ExpandByIdentityAsync(
            facts, recallOpts, scope, cancellationToken, (validAsOf, systemAsOf))
            .ConfigureAwait(false);
        if (asOfAsked is not null)
            (facts, factScores) = await asOfAsked.ApplyAsync(facts, factScores, cancellationToken).ConfigureAwait(false);

        IReadOnlyList<ReasoningTrace> traces;
        if (tracesScoredTask is null)
        {
            traces = await tracesTask.ConfigureAwait(false);
        }
        else
        {
            traceScores = await tracesScoredTask.ConfigureAwait(false);
            traces = traceScores.Select(static scored => scored.Trace).ToArray();
        }

        // Enforce the same context budget as the live recall path so temporal recall cannot blow
        // past the configured token/char limit.
        var budget = _options.ContextBudget;
        bool truncated = false;
        if (budget.MaxTokens.HasValue || budget.MaxCharacters.HasValue)
        {
            var fitted = ApplyBudget(
                budget, recentMessages, relevantMessages, entities, preferences, facts,
                traces, graphRagContext: null);
            recentMessages = fitted.Recent;
            relevantMessages = fitted.Relevant;
            entities = fitted.Entities;
            preferences = fitted.Preferences;
            facts = fitted.Facts;
            traces = fitted.Traces;
            truncated = fitted.Truncated;
        }

        // D2. FIRING ON THE POINT-IN-TIME PATH.
        //
        // This block did not exist, and its absence made the feature unreachable on the one vertical
        // it serves: prospective questions all arrive timestamped, so they all route here, where
        // nothing fired however the caller configured it. Two independent reasons the ablation would
        // have read "indistinguishable" -- no harness set the flag, and this path ignored it.
        //
        // THE CLOCKS ARE THE WHOLE POINT. Firing asks "what came due", and on an as-of read that is
        // due AS OF `validAsOf`, not as of the machine. `_clock.GetUtcNow()` appears nowhere below: using
        // it would answer today's question against a past instant's evidence and look entirely
        // correct doing so. `systemAsOf` bounds what was BELIEVED, so a reminder recorded after the
        // transaction instant cannot fire from a read of before it.
        //
        // The ValidTimeMode gate the live path carries is NOT repeated: it exists there because live
        // recall may ignore valid time and firing has no window to read when it does. A point-in-time
        // recall is bound to a valid-time instant by construction -- the gate's condition is
        // unconditionally true here, and re-testing it would refuse the feature for a reason that
        // cannot arise.
        var prospectiveAsOf = ProspectiveDueResult.Empty;
        if (recallOpts.ProspectiveFiring)
        {
            prospectiveAsOf = await _longTerm.GetDueFactsAsOfAsync(
                validAsOf - recallOpts.DueLookback,
                validAsOf,
                systemAsOf,
                recallOpts.ExpiringWindow,
                recallOpts.MaxDueItems,
                scope,
                cancellationToken).ConfigureAwait(false);
        }

        // DE-DUP, exactly as the live path does it (see the `prospective.IsEmpty` block there).
        // A fact that is BOTH relevant and newly due renders only as due: rendering it twice spends
        // the budget twice on one fact and makes the reminder look like a coincidence of the query
        // rather than something volunteered. MemoryContext's contract says it appears once.
        //
        // THIS RUNS BEFORE THE RANKED ITEMS ARE BUILT, which is why the whole firing block sits
        // here rather than beside the projection call. ContextRank is the post-budget position, and
        // a rank computed over facts that de-dup then removes points at nothing.
        if (!prospectiveAsOf.IsEmpty)
        {
            var dueIds = prospectiveAsOf.Due.Select(f => f.FactId)
                .Concat(prospectiveAsOf.Expiring.Select(f => f.FactId))
                .ToHashSet(StringComparer.Ordinal);
            if (dueIds.Count > 0 && facts.Count > 0)
            {
                var kept = facts.Where(f => !dueIds.Contains(f.FactId)).ToArray();
                if (kept.Length != facts.Count)
                {
                    facts = kept;
                    // Filtered in lockstep: a score left behind for a fact no longer in Items is a
                    // ranked item pointing at nothing, which the projection layer reads.
                    factScores = factScores.Where(s => !dueIds.Contains(s.Fact.FactId)).ToArray();
                }
            }
        }

        // J-6 (b). As in live recall, at the valid-time instant asked about: which plans had begun by then.
        (facts, factScores) = HandOver(facts, factScores, validAsOf);

        // Built after budgeting for the same reason as the live path: ContextRank is the post-budget
        // position. Off by default — every section then keeps its Array.Empty default.
        IReadOnlyList<MemoryContextRankedItem> entityRanked = Array.Empty<MemoryContextRankedItem>();
        IReadOnlyList<MemoryContextRankedItem> preferenceRanked = Array.Empty<MemoryContextRankedItem>();
        IReadOnlyList<MemoryContextRankedItem> factRanked = Array.Empty<MemoryContextRankedItem>();
        IReadOnlyList<MemoryContextRankedItem> traceRanked = Array.Empty<MemoryContextRankedItem>();

        if (recallOpts.IncludeDiagnostics)
        {
            entityRanked = BuildRankedItems(entities, entityScores, static e => e.EntityId);
            preferenceRanked = BuildRankedItems(preferences, preferenceScores, static p => p.PreferenceId);
            factRanked = BuildRankedItems(facts, factScores, static f => f.FactId);
            traceRanked = BuildRankedItems(traces, traceScores, static t => t.TraceId);
        }

        // 30.2, post-budget, mirroring the live path. This path assembles no relevant-messages section
        // at all (it passes Array.Empty to the budget above), so projection is told that honestly rather
        // than being handed the recent list twice.
        var projection = await ProjectAsync(
            projectionOpts, scope, entities, facts, preferences, traces,
            recentMessages, Array.Empty<Message>(),
            entityScores, factScores, preferenceScores, traceScores,
            cancellationToken).ConfigureAwait(false);

        var context = new MemoryContext
        {
            SessionId = request.SessionId,
            AssembledAtUtc = _clock.GetUtcNow(),
            QueryEmbeddingUnavailable = queryEmbeddingUnavailable,
            Projection = projection,
            SeparatesSharedKnowledge = SharedBudgetFor(scope, _options.SharedRecallBudget) is not null,
            // Design §5.5: the as-of path does not fan out. A caller who asked for it anyway is told
            // so -- a null here would read as "the planner never ran", which is true and unhelpful
            // when the caller explicitly requested something and got nothing.
            FanOutReport = VoidFanOutForAsOf(request),
            RecentMessages = new MemoryContextSection<Message>
            {
                Items = recentMessages,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(recallOpts.MaxRecentMessages > 0, recallOpts.MaxRecentMessages,
                        recentMessages, Array.Empty<MemoryContextRankedItem>(), minScore)
                    : null
            },
            // B-6: searched, as of the transaction instant; unranked (the search's order is kept).
            RelevantMessages = new MemoryContextSection<Message>
            {
                Items = relevantMessages,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(hasEmbedding && recallOpts.MaxRelevantMessages > 0, recallOpts.MaxRelevantMessages,
                        relevantMessages, Array.Empty<MemoryContextRankedItem>(), minScore)
                    : null
            },
            RelevantEntities = new MemoryContextSection<Entity>
            {
                Items = entities,
                RankedItems = entityRanked,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(hasEmbedding && recallOpts.MaxEntities > 0,
                        recallOpts.MaxEntities, entities, entityRanked, minScore)
                    : null
            },
            RelevantPreferences = new MemoryContextSection<Preference>
            {
                Items = preferences,
                RankedItems = preferenceRanked,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(hasEmbedding && recallOpts.MaxPreferences > 0,
                        recallOpts.MaxPreferences, preferences, preferenceRanked, minScore)
                    : null
            },
            RelevantFacts = new MemoryContextSection<Fact>
            {
                Items = facts,
                RankedItems = factRanked,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(hasEmbedding && recallOpts.MaxFacts > 0,
                        recallOpts.MaxFacts, facts, factRanked, minScore)
                    : null
            },
            SimilarTraces = new MemoryContextSection<ReasoningTrace>
            {
                Items = traces,
                RankedItems = traceRanked,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(hasEmbedding && recallOpts.MaxTraces > 0,
                        recallOpts.MaxTraces, traces, traceRanked, minScore)
                    : null
            },
            DueFacts = new MemoryContextSection<Fact>
            {
                Items = prospectiveAsOf.Due,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(recallOpts.ProspectiveFiring, recallOpts.MaxDueItems,
                        prospectiveAsOf.Due, [], minScore)
                    : null
            },
            ExpiringFacts = new MemoryContextSection<Fact>
            {
                Items = prospectiveAsOf.Expiring,
                Diagnostics = recallOpts.IncludeDiagnostics
                    ? Diagnose(recallOpts.ProspectiveFiring, recallOpts.MaxDueItems,
                        prospectiveAsOf.Expiring, [], minScore)
                    : null
            },
            Truncated = truncated,
            // "asOf" retained as the valid-time alias for backward compatibility; both clocks recorded.
            Metadata = new Dictionary<string, object>
            {
                ["asOf"] = validAsOf,
                ["validAsOf"] = validAsOf,
                ["systemAsOf"] = systemAsOf
            }
        };

        _logger.LogDebug(
            "Assembled bitemporal context for session {SessionId} validAsOf {ValidAsOf} systemAsOf {SystemAsOf}: {Entities} entities, {Facts} facts, {Prefs} preferences, {Traces} traces",
            request.SessionId, validAsOf, systemAsOf, entities.Count, facts.Count, preferences.Count, traces.Count);

        // AREAS-P3-WHY: a question with a date in it routes here, and its namesake lines were never judged. The judge only
        // leaves lines out, so the reconstruction gains nothing of the present; with the option off nothing is read.
        if (recallOpts.Proof.OneGateEveryLane)
            context = ApplyKeyedVetoToLanes(asOfAsked, context, trace);
        if (recallOpts.NamesakeLineJudge)
            context = await JudgeNamesakeLinesAsync(request.Question ?? request.Query, context, recallOpts.NamesakeLineJudgeTurns,
                recallOpts.NamesakeLineJudgePreferences, resolved: null, scope, cancellationToken,
                remaining: null, trace, recallOpts.Proof.OneGateEveryLane).ConfigureAwait(false);

        // ENTITIES-AFTER-PICKS: last, as on the current path.
        if (asOfSelection?.PicksKept is not null)
            context = WithoutEntities(context);

        return context;
    }

    /// <summary>
    /// <see cref="RecallOptions.FactSelectionDropsEntities"/>: the context without its entities block (own
    /// and shared entities share the section); its diagnostics stay, so a host still sees what the entity search found.
    /// </summary>
    private static MemoryContext WithoutEntities(MemoryContext context) =>
        context.RelevantEntities.Items.Count == 0 && context.RelevantEntities.RankedItems.Count == 0
            ? context
            : context with { RelevantEntities = context.RelevantEntities with { Items = [], RankedItems = [] } };

    /// <summary>
    /// Runs <paramref name="factory"/> inside a named span so per-category recall cost is attributable.
    /// </summary>
    /// <remarks>
    /// The factory is invoked <em>synchronously</em> by the first <c>await</c> of this method, so wrapping
    /// a call here does not move it out of the caller's synchronous task-creation region. That matters at
    /// the call sites in <see cref="AssembleContextAsync"/>, where the long-term repositories read the
    /// ambient <see cref="IWritableMemoryRankingContext"/> override at task-creation time.
    /// When no listener is attached the span is null and this adds one null check plus one await.
    /// </remarks>
    private static async Task<T> TimedAsync<T>(string spanName, Func<Task<T>> factory)
    {
        // Which memory type this leg reads, and how much it found: what the per-type views are built on.
        // Only memory legs are counted (the query-embedding span returns a vector, not results).
        using var activity = MemoryTelemetry.StartRecallSpan(spanName);
        var result = await factory().ConfigureAwait(false);
        if (activity?.GetTagItem(MemoryTelemetry.MemoryType) is not null && ResultCount(result) is { } count)
            activity.SetTag(MemoryTelemetry.ResultsCount, count);
        return result;
    }

    /// <summary>What the look-ahead reads found; <see cref="None"/> when every flag is off.</summary>
    internal sealed record LookAheadResult(
        IReadOnlyList<Fact> Upcoming,
        IReadOnlyList<Fact> Window,
        IReadOnlyList<Fact> Overlapping,
        TimeWindow? ResolvedWindow,
        bool FiredUpcoming,
        bool FiredWindow,
        bool FiredOverlap,
        IReadOnlySet<string> Ids)
    {
        public static LookAheadResult None { get; } = new(
            Array.Empty<Fact>(), Array.Empty<Fact>(), Array.Empty<Fact>(), null, false, false, false,
            new HashSet<string>(StringComparer.Ordinal));
    }

    /// <summary>
    /// The three look-ahead reads, by date and never by similarity: the window the question names (or anchors on an
    /// event), what starts soon for a question that looks ahead, and what overlaps in time with the dated facts found.
    /// </summary>
    private async Task<LookAheadResult> LookAheadAsync(
        RecallRequest request,
        RecallOptions recallOpts,
        IReadOnlyList<Fact> relevant,
        ProspectiveDueResult due,
        MemoryScope scope,
        CancellationToken cancellationToken)
    {
        if (!recallOpts.Upcoming && !recallOpts.TimeWindows && !recallOpts.OverlapExpansion) return LookAheadResult.None;

        var now = _clock.GetUtcNow();
        // The question's own "now" for reading it: a replayed "what do I have next week?" means the week after it was
        // asked, as MemoryService.RecallAsync reads it when it chooses this path. Upcoming stays on the live clock, like
        // prospective firing: it volunteers what starts after now.
        var asOfQuestion = request.TemporalReferenceTime ?? now;
        var question = request.Question ?? request.Query;

        IReadOnlyList<Fact> window = Array.Empty<Fact>();
        TimeWindow? resolved = null;
        Fact? anchorInWindow = null;
        var firedWindow = false;
        if (recallOpts.TimeWindows && TemporalWindowParser.Resolve(question, asOfQuestion) is { } asked)
        {
            var start = asked.Start;
            var end = asked.End;
            string? anchorFactId = null;
            if (asked.Anchor is { } anchor)
            {
                var anchorFact = await TimedAsync("memory.recall.window.anchor",
                        () => _longTerm.FindAnchorFactAsync(anchor, asOfQuestion, scope, cancellationToken))
                    .ConfigureAwait(false);
                if (anchorFact is not null && (anchorFact.OccurredOn ?? anchorFact.ValidFrom) is { } date)
                {
                    (start, end) = asked.Around(date);
                    anchorFactId = anchorFact.FactId;
                    anchorInWindow = anchorFact;
                }
            }

            if (start is { } from && end is { } until)
            {
                firedWindow = true;
                resolved = new TimeWindow { StartUtc = from, EndUtc = until, Anchor = asked.Anchor, AnchorFactId = anchorFactId };
                window = await TimedAsync("memory.recall.window",
                        () => _longTerm.GetFactsInWindowAsync(from, until, recallOpts.MaxWindowItems, scope, cancellationToken))
                    .ConfigureAwait(false);
                window = WithAnchor(window, anchorInWindow, recallOpts.MaxWindowItems);
            }
        }

        IReadOnlyList<Fact> upcoming = Array.Empty<Fact>();
        var firedUpcoming = false;
        if (recallOpts.Upcoming && (recallOpts.UpcomingOnEveryRecall || TemporalWindowParser.LooksAhead(question)))
        {
            firedUpcoming = true;
            var inWindow = window.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
            var found = await TimedAsync("memory.recall.upcoming",
                    () => _longTerm.GetUpcomingFactsAsync(now, now + recallOpts.UpcomingWindow, recallOpts.MaxUpcomingItems, scope, cancellationToken))
                .ConfigureAwait(false);
            upcoming = found.Where(f => !inWindow.Contains(f.FactId)).ToArray();
        }

        // A fact that is due or expiring now renders in that section, which comes first; never in a date section too.
        if (due.Due.Count > 0 || due.Expiring.Count > 0)
        {
            var dueIds = due.Due.Concat(due.Expiring).Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
            window = window.Where(f => !dueIds.Contains(f.FactId)).ToArray();
            upcoming = upcoming.Where(f => !dueIds.Contains(f.FactId)).ToArray();
        }

        IReadOnlyList<Fact> overlapping = Array.Empty<Fact>();
        var firedOverlap = false;
        if (recallOpts.OverlapExpansion)
        {
            var windows = relevant.Concat(due.Due).Concat(window).Concat(upcoming)
                .Select(f => WindowOf(f, now))
                .OfType<TimeWindow>()
                .DistinctBy(w => (w.StartUtc, w.EndUtc))
                .Take(MaxOverlapWindows)
                .ToArray();
            if (windows.Length > 0)
            {
                firedOverlap = true;
                var present = relevant.Concat(due.Due).Concat(due.Expiring).Concat(window).Concat(upcoming)
                    .Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
                overlapping = await TimedAsync("memory.recall.overlap",
                        () => _longTerm.GetOverlappingFactsAsync(windows, present, recallOpts.MaxOverlapItems, scope, cancellationToken))
                    .ConfigureAwait(false);
            }
        }

        var ids = window.Concat(upcoming).Concat(overlapping).Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
        return new LookAheadResult(upcoming, window, overlapping, resolved, firedUpcoming, firedWindow, firedOverlap, ids);
    }

    /// <summary>The characters the look-ahead sections spend, counted as the budget counts every fact section.</summary>
    internal static int LookAheadChars(LookAheadResult lookAhead) =>
        ContextBudgetEstimator.EstimateChars(lookAhead.Window)
        + ContextBudgetEstimator.EstimateChars(lookAhead.Upcoming)
        + ContextBudgetEstimator.EstimateChars(lookAhead.Overlapping);

    /// <summary>
    /// The look-ahead sections cut to <paramref name="maxChars"/> when they alone exceed it: the overlapping facts go
    /// first, then the upcoming ones, then the window's, each from its last item. Whether anything was cut.
    /// </summary>
    internal static (LookAheadResult Fitted, bool Trimmed) FitLookAhead(LookAheadResult lookAhead, int maxChars)
    {
        if (LookAheadChars(lookAhead) <= maxChars) return (lookAhead, false);
        var window = lookAhead.Window.ToList();
        var upcoming = lookAhead.Upcoming.ToList();
        var overlapping = lookAhead.Overlapping.ToList();
        int Chars() => ContextBudgetEstimator.EstimateChars(window) + ContextBudgetEstimator.EstimateChars(upcoming)
            + ContextBudgetEstimator.EstimateChars(overlapping);
        foreach (var section in new[] { overlapping, upcoming, window })
        {
            while (section.Count > 0 && Chars() > maxChars) section.RemoveAt(section.Count - 1);
        }

        return (lookAhead with { Window = window, Upcoming = upcoming, Overlapping = overlapping }, true);
    }

    /// <summary>At most this many dated facts seed the overlap read, so one recall stays one bounded query.</summary>
    private const int MaxOverlapWindows = 10;

    /// <summary>
    /// The span of time a fact occupies, when it has one worth overlapping: an event's day, a bounded stay, or the
    /// day a fact still ahead starts. A fact merely valid since some past moment occupies no window: everything
    /// still true would overlap it.
    /// </summary>
    internal static TimeWindow? WindowOf(Fact fact, DateTimeOffset now)
    {
        if (fact.OccurredOn is { } on)
        {
            var (start, end) = Span(on, fact.OccurredOnPrecision);
            return new TimeWindow { StartUtc = start, EndUtc = end };
        }

        if (fact.ValidFrom is { } from && fact.ValidUntil is { } until && until > from)
            return new TimeWindow { StartUtc = from, EndUtc = until };

        if (fact.ValidFrom is { } begins && begins > now)
        {
            var (start, end) = Span(begins, fact.ValidFromPrecision);
            return new TimeWindow { StartUtc = start, EndUtc = end };
        }

        return null;
    }

    /// <summary>
    /// The span a stored date stands for: "in December" is stored at December 1 with month precision and occupies the
    /// month, "in 2027" the year; a day, an instant or an unspecified precision occupies its day.
    /// </summary>
    internal static (DateTimeOffset Start, DateTimeOffset End) Span(DateTimeOffset at, DatePrecision precision) => precision switch
    {
        DatePrecision.Month => (new DateTimeOffset(at.Year, at.Month, 1, 0, 0, 0, at.Offset),
            new DateTimeOffset(at.Year, at.Month, 1, 0, 0, 0, at.Offset).AddMonths(1).AddTicks(-1)),
        DatePrecision.Year => (new DateTimeOffset(at.Year, 1, 1, 0, 0, 0, at.Offset),
            new DateTimeOffset(at.Year, 1, 1, 0, 0, 0, at.Offset).AddYears(1).AddTicks(-1)),
        _ => TemporalWindowParser.Day(at),
    };

    /// <summary>
    /// The window's facts with the anchor that placed the window among them: an anchor dated only by its words has no
    /// date field the window read can find, so without this "go-live week" would resolve and the go-live itself would
    /// be missing. In date order, within <paramref name="max"/>; the anchor stays when the window is full.
    /// </summary>
    internal static IReadOnlyList<Fact> WithAnchor(IReadOnlyList<Fact> window, Fact? anchor, int max)
    {
        if (anchor is null || max <= 0 || window.Any(f => f.FactId == anchor.FactId)) return window;
        var kept = window.ToList();
        if (kept.Count >= max) kept.RemoveAt(kept.Count - 1);
        kept.Add(anchor);
        return kept.OrderBy(f => f.OccurredOn ?? f.ValidFrom ?? DateTimeOffset.MaxValue).ToArray();
    }

    /// <summary>How many items a recall leg returned, for every result shape the legs use.</summary>
    internal static int? ResultCount(object? result) => result switch
    {
        null => null,
        System.Collections.ICollection collection => collection.Count,   // lists and arrays
        RelevantMessageSearchResult relevant => relevant.Messages.Count,
        ScoredFactSearchResult scored => scored.Facts.Count,
        ProspectiveDueResult prospective => prospective.Due.Count + prospective.Expiring.Count,
        // A new leg shape is added here; TraceModelContractTests pins every shape the legs return today.
        _ => null,
    };

    private async Task<GraphRagContextResult?> FetchGraphRagAsync(
        RecallRequest request,
        RecallOptions recallOpts,
        MemoryScope scope,
        CancellationToken cancellationToken)
    {
        using var activity = MemoryTelemetry.StartRecallSpan("memory.recall.graphrag");
        try
        {
            // #100 Stage 2: use the SAME already-resolved scope as every other recall source (line ~117),
            // not the raw request.UserId -- otherwise a caller scoping purely via RecallOptions.Scope (a
            // first-class, documented pattern; explicit scope wins over UserId) would have memory correctly
            // scoped to that owner while GraphRAG silently ran unscoped (a cross-owner leak outside strict
            // mode) or threw inconsistently (inside strict mode, since the pipeline already accepted this
            // recall as properly scoped).
            var graphRagRequest = new GraphRagContextRequest
            {
                SessionId = request.SessionId,
                UserId = scope.OwnerId,
                Query = request.Query,
                TopK = recallOpts.MaxGraphRagItems
            };
            return await _graphRag!.GetContextAsync(graphRagRequest, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (MemoryOwnerScopeRequiredException)
        {
            // #100 Stage 2: GraphRAG is deliberately best-effort/resilient for genuine retrieval failures,
            // but a StrictMultiTenant isolation violation is not one of those -- it must propagate to the
            // caller, not be silently downgraded to "no GraphRAG context found" like a real outage would be.
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GraphRAG retrieval failed for session {SessionId}", request.SessionId);
            return null;
        }
    }

    // The adapter exists even if the configured provider lacks owner-aware reads.
    // A strict request must never fall back to a session-only read, including fan-out.
    private OwnedChat? StrictChat(MemoryScope scope, DateTimeOffset? asOfUtc) =>
        _strictMessages ? new OwnedChat(_shortTerm as IOwnedMessageReader, scope.OwnerId, asOfUtc) : null;

    private sealed class OwnedChat(IOwnedMessageReader? reader, string? ownerId, DateTimeOffset? asOfUtc)
        : IScoredMessageSearch
    {
        internal Task<IReadOnlyList<Message>> RecentAsync(string sessionId, int limit,
            CancellationToken cancellationToken = default) =>
            reader is not null && !string.IsNullOrWhiteSpace(ownerId) && !string.IsNullOrWhiteSpace(sessionId)
                ? reader.GetOwnedRecentAsync(ownerId, sessionId, limit, asOfUtc, cancellationToken)
                : Task.FromResult<IReadOnlyList<Message>>([]);

        public Task<IReadOnlyList<(Message Message, double Score)>> SearchMessagesWithScoresAsync(
            string? sessionId, float[] queryEmbedding, int limit, double minScore,
            CancellationToken cancellationToken = default) =>
            reader is not null && !string.IsNullOrWhiteSpace(ownerId) && !string.IsNullOrWhiteSpace(sessionId)
                ? reader.SearchOwnedMessagesAsync(ownerId, sessionId, queryEmbedding, limit, minScore,
                    asOfUtc, cancellationToken)
                : Task.FromResult<IReadOnlyList<(Message, double)>>([]);
    }

    private async Task<RelevantMessageSearchResult> SearchRelevantMessagesAsync(
        OwnedChat? owned,
        string sessionId,
        float[] queryEmbedding,
        int limit,
        double minScore,
        bool includeDiagnostics,
        CancellationToken cancellationToken)
    {
        if ((owned ?? (includeDiagnostics ? _shortTerm as IScoredMessageSearch : null)) is { } scoredSearch)
        {
            var scoredMessages = await scoredSearch.SearchMessagesWithScoresAsync(
                sessionId, queryEmbedding, limit, minScore, cancellationToken).ConfigureAwait(false);
            return new RelevantMessageSearchResult(
                scoredMessages.Select(result => result.Message).ToArray(),
                includeDiagnostics ? scoredMessages : []);
        }

        var messages = await _shortTerm.SearchMessagesAsync(
            sessionId, queryEmbedding, limit, minScore, cancellationToken).ConfigureAwait(false);
        return new RelevantMessageSearchResult(messages, Array.Empty<(Message, double)>());
    }

    /// <summary>
    /// Runs every enabled reranker over a section and reorders its items to match (17.4b).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A reranker that throws must not fail the recall.</b> A degraded order is recoverable; a lost
    /// recall is not. Each is isolated so one bad implementation cannot cost a host its memory, and
    /// the failure is logged rather than swallowed.
    /// </para>
    /// <para>
    /// <b>Reorder-only is enforced, not trusted.</b> The interface says a reranker returns the same set
    /// permuted, and notes that adding or dropping candidates "is not supported and not checked for
    /// cheaply, so it would corrupt the section's diagnostics silently". It is checked here: a result
    /// whose ids are not exactly the input's is discarded and the provider order kept.
    /// </para>
    /// </remarks>
    private async Task<IReadOnlyList<T>> RerankSectionAsync<T>(
        IReadOnlyList<T> items,
        IReadOnlyList<MemoryContextRankedItem> candidates,
        MemoryRerankContext context,
        Func<T, string> idOf,
        CancellationToken cancellationToken)
    {
        var order = candidates;
        foreach (var reranker in _rerankers)
        {
            if (!reranker.IsEnabled) continue;
            try
            {
                var reordered = await reranker.RerankAsync(order, context, cancellationToken)
                    .ConfigureAwait(false);
                if (reordered.Count == order.Count &&
                    reordered.Select(item => item.ItemId).ToHashSet(StringComparer.Ordinal)
                        .SetEquals(order.Select(item => item.ItemId)))
                {
                    order = reordered;
                }
                else
                {
                    _logger.LogWarning(
                        "Reranker {Reranker} returned a different candidate set; keeping provider order.",
                        reranker.GetType().Name);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    exception, "Reranker {Reranker} failed; keeping provider order.",
                    reranker.GetType().Name);
            }
        }

        if (ReferenceEquals(order, candidates)) return items;

        var byId = items.ToDictionary(idOf, StringComparer.Ordinal);
        var result = new List<T>(items.Count);
        foreach (var ranked in order)
        {
            if (byId.TryGetValue(ranked.ItemId, out var item)) result.Add(item);
        }

        return result.Count == items.Count ? result : items;
    }

    /// <summary>
    /// Joins the items that made it into a context section against the scored results the provider
    /// returned, producing one <see cref="MemoryContextRankedItem"/> per item that has a score.
    /// </summary>
    /// <remarks>
    /// Generic over the item type so all five sections share ONE ranking path — the per-type difference is
    /// only which property is the stable id, supplied by <paramref name="idOf"/>. An item present in
    /// <paramref name="contextItems"/> but absent from <paramref name="retrievedItems"/> is SKIPPED rather
    /// than emitted with a stand-in score: fact predicate-expansion legitimately produces such items, and
    /// a fabricated score there would be indistinguishable from a real one.
    /// </remarks>
    internal static IReadOnlyList<MemoryContextRankedItem> BuildRankedItems<T>(
        IReadOnlyList<T> contextItems,
        IReadOnlyList<(T Item, double Score)> retrievedItems,
        Func<T, string> idOf)
    {
        if (contextItems.Count == 0 || retrievedItems.Count == 0)
            return Array.Empty<MemoryContextRankedItem>();

        var retrievedById = retrievedItems
            .Select((result, index) => new
            {
                ItemId = idOf(result.Item),
                result.Score,
                RetrievalRank = index + 1
            })
            .ToDictionary(result => result.ItemId, StringComparer.Ordinal);

        var ranked = new List<MemoryContextRankedItem>(contextItems.Count);
        for (var index = 0; index < contextItems.Count; index++)
        {
            var itemId = idOf(contextItems[index]);
            if (!retrievedById.TryGetValue(itemId, out var retrieved))
                continue;
            ranked.Add(new MemoryContextRankedItem(
                itemId,
                retrieved.Score,
                retrieved.RetrievalRank,
                ContextRank: index + 1));
        }

        return ranked.AsReadOnly();
    }

    internal sealed record RelevantMessageSearchResult(
        IReadOnlyList<Message> Messages,
        IReadOnlyList<(Message Message, double Score)> ScoredMessages)
    {
        public static RelevantMessageSearchResult Empty { get; } = new(
            Array.Empty<Message>(),
            Array.Empty<(Message, double)>());
    }

    private sealed record AssembledSections(
        IReadOnlyList<Message> Recent,
        IReadOnlyList<Message> Relevant,
        IReadOnlyList<Entity> Entities,
        IReadOnlyList<Preference> Preferences,
        IReadOnlyList<Fact> Facts,
        IReadOnlyList<ReasoningTrace> Traces,
        string? GraphRag,
        bool Truncated);

    /// <summary>
    /// Resolves the character budget. ~4 chars/token, computed in <c>long</c> and clamped to
    /// <see cref="int.MaxValue"/> so a very large <c>MaxTokens</c> (an "effectively unlimited" value
    /// &gt; ~536M) cannot overflow int and wrap NEGATIVE — which would make <c>totalChars &lt;= maxChars</c>
    /// always false and silently truncate the whole context to empty.
    /// </summary>
    /// <summary>
    /// The recall options a request actually runs with: the host's configured <see cref="MemoryOptions.Recall"/> when the
    /// caller left <see cref="RecallRequest.Options"/> at the <see cref="RecallOptions.Default"/> singleton (25.2), else the
    /// caller's. One place, so the assembler and the route plan (40.20) cannot report different caps.
    /// </summary>
    internal static RecallOptions EffectiveRecall(RecallOptions requested, RecallOptions configured) =>
        ReferenceEquals(requested, RecallOptions.Default) ? configured : requested;

    internal static int ResolveMaxChars(ContextBudget budget)
    {
        if (budget.MaxCharacters.HasValue) return budget.MaxCharacters.Value;
        if (budget.MaxTokens.HasValue) return (int)Math.Min((long)budget.MaxTokens.Value * 4, int.MaxValue);
        return int.MaxValue;
    }

    private AssembledSections ApplyBudget(
        ContextBudget budget,
        IReadOnlyList<Message> recent,
        IReadOnlyList<Message> relevant,
        IReadOnlyList<Entity> entities,
        IReadOnlyList<Preference> preferences,
        IReadOnlyList<Fact> facts,
        IReadOnlyList<ReasoningTrace> traces,
        string? graphRagContext,
        int reservedChars = 0)
    {
        // reservedChars: what sections outside the truncation strategy (look-ahead) already spend of the budget. Zero
        // leaves this method exactly as it was.
        int maxChars = ResolveMaxChars(budget);

        int sectionChars = ContextBudgetEstimator.EstimateChars(recent) + ContextBudgetEstimator.EstimateChars(relevant)
            + ContextBudgetEstimator.EstimateChars(entities) + ContextBudgetEstimator.EstimateChars(preferences)
            + ContextBudgetEstimator.EstimateChars(facts) + ContextBudgetEstimator.EstimateChars(traces)
            + (graphRagContext?.Length ?? 0);

        if (sectionChars + reservedChars <= maxChars)
            return new AssembledSections(recent, relevant, entities, preferences, facts, traces, graphRagContext, false);

        var strategy = ResolveStrategy(budget.TruncationStrategy);
        // The failure strategy reports the whole context against the whole limit, the reserved sections included.
        var result = strategy.Truncate(budget.TruncationStrategy == TruncationStrategy.Fail
            ? new TruncationInput(maxChars, sectionChars + reservedChars, recent, relevant, entities, preferences, facts, traces, graphRagContext)
            : new TruncationInput(
                Math.Max(0, maxChars - reservedChars), sectionChars, recent, relevant, entities, preferences, facts, traces, graphRagContext));

        return new AssembledSections(
            result.Recent, result.Relevant, result.Entities, result.Preferences,
            result.Facts, result.Traces, result.GraphRag, Truncated: true);
    }

    // Dispatch to the requested strategy, falling back to OldestFirst for any value without a registered
    // strategy — preserving the original switch's default arm. OldestFirst is always present (BuildStrategyMap).
    private ITruncationStrategy ResolveStrategy(TruncationStrategy strategy) =>
        _truncationStrategies.TryGetValue(strategy, out var resolved)
            ? resolved
            : _truncationStrategies[TruncationStrategy.OldestFirst];

    /// <summary>
    /// Waits until every section has finished, successfully or not. It never throws: each section's own await
    /// afterwards reports its result or its failure, in the established order.
    /// </summary>
    private static async Task SettleAllAsync(Task[] sections)
    {
        try
        {
            await Task.WhenAll(sections).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The caller reads each section afterwards and reports its failure there, exactly as before.
        }
    }

    /// <summary>
    /// Waits for the section tasks, giving up after <paramref name="budget"/> (rank 13).
    /// </summary>
    /// <returns><see langword="true"/> when the budget expired with work still running.</returns>
    /// <remarks>
    /// <para>
    /// The still-running queries are <b>not</b> cancelled. They are already in the driver, and tearing
    /// them down buys nothing the caller is waiting for — it only turns a wasted result into a wasted
    /// result plus a cancellation storm. Their faults are observed so a slow section that also fails
    /// does not surface later as an unobserved task exception.
    /// </para>
    /// </remarks>
    private static async Task<bool> WaitWithinBudgetAsync(
        Task[] sections, TimeSpan budget, CancellationToken cancellationToken)
    {
        var all = Task.WhenAll(sections);
        using var expiry = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var timer = Task.Delay(budget, expiry.Token);

        var finished = await Task.WhenAny(all, timer).ConfigureAwait(false);
        if (finished == all)
        {
            await expiry.CancelAsync().ConfigureAwait(false);
            await all.ConfigureAwait(false); // rethrow section faults exactly as before
            return false;
        }

        foreach (var section in sections)
        {
            _ = section.ContinueWith(
                faulted => _ = faulted.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);
        }

        return true;
    }

    /// <summary>
    /// Replaces a section that did not finish in time with an empty result (rank 13).
    /// </summary>
    /// <returns><see langword="true"/> when a substitution happened, i.e. this section was dropped.</returns>
    private static bool DropIfUnfinished<T>(ref Task<T> section, T empty)
    {
        if (section.IsCompletedSuccessfully) return false;
        section = Task.FromResult(empty);
        return true;
    }

    /// <summary>
    /// Widens the fact set with facts filed under another name for the same thing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Appended, never re-ranked. These facts arrive by traversing an asserted identity rather than by
    /// similarity, so they carry no comparable score — exactly as predicate expansion's do — and
    /// giving them a stand-in one would put a fabricated number into the ranking the diagnostics
    /// report.
    /// </para>
    /// <para>
    /// Shared by both recall paths on purpose. A retrieval semantic carried by the live path and not
    /// its point-in-time twin is the defect shape this codebase has now paid for five times, most
    /// recently when firing de-duplicated on one path and not the other.
    /// </para>
    /// </remarks>
    /// <summary>What is left of a latency budget after the sections that raced against it.</summary>
    /// <remarks>Null budget means unbudgeted, which stays unbudgeted — the pre-E-1 behaviour exactly.</remarks>
    /// <summary>The AppContext switch that reads the profile block after the searches, as before.</summary>
    private static bool ProfileBlockAfterSearches =>
        AppContext.TryGetSwitch("AgentMemory.Recall.ProfileBlockAfterSearches", out var after) && after;

    /// <summary>A started read whose failure is observed even if nothing awaits it (a recall that failed before it did).</summary>
    private static Task<T> Observed<T>(Task<T> task)
    {
        _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    /// <summary>
    /// <see cref="RecallOptions.FillFoldedEntityPlaces"/>: with the switch on, the entity search asks for more than the
    /// limit (twice it, at most 16 more) so that the entities folded into one line still leave the limit's worth of lines.
    /// </summary>
    internal static int EntitySearchLimit(RecallOptions options) =>
        options.FillFoldedEntityPlaces && options.MaxEntities > 0
            ? Math.Min(options.MaxEntities * 2, options.MaxEntities + 16)
            : options.MaxEntities;

    /// <summary>
    /// The entities that would render as the same line folded into the first, most relevant one, then the limit's
    /// worth kept, so a freed place goes to the next entity. Off: the search result as it is (the formatter still folds).
    /// </summary>
    internal static (IReadOnlyList<Entity> Entities, IReadOnlyList<(Entity Entity, double Score)> Scores) FillFoldedEntityPlaces(
        RecallOptions options, IReadOnlyList<Entity> entities, IReadOnlyList<(Entity Entity, double Score)> scores)
    {
        if (!options.FillFoldedEntityPlaces || entities.Count == 0) return (entities, scores);
        var kept = entities.DistinctBy(MemoryContextFormatter.EntityLine, StringComparer.OrdinalIgnoreCase)
            .Take(options.MaxEntities).ToArray();
        var ids = kept.Select(static entity => entity.EntityId).ToHashSet(StringComparer.Ordinal);
        return (kept, scores.Where(scored => ids.Contains(scored.Entity.EntityId)).ToArray());
    }

    private static TimeSpan? Remaining(TimeSpan? budget, Stopwatch? clock) =>
        budget is { } total && clock is not null ? total - clock.Elapsed : null;

    private async Task<IReadOnlyList<Fact>> ExpandByIdentityAsync(
        IReadOnlyList<Fact> facts,
        RecallOptions recallOpts,
        MemoryScope? scope,
        CancellationToken cancellationToken,
        (DateTimeOffset Valid, DateTimeOffset System)? asOf = null,
        TimeSpan? remaining = null)
    {
        if (!recallOpts.ExpandFactsByIdentity || facts.Count == 0 || recallOpts.MaxIdentityExpandedFacts <= 0)
            return facts;

        // Budget already gone: do not start another query. A dropped expansion costs candidates,
        // which is exactly what a latency budget is for -- unlike a dropped reminder, which is
        // silence, and is why firing is deliberately NOT budgeted.
        if (remaining is { } left && left <= TimeSpan.Zero) return facts;

        var seedIds = facts.Select(static f => f.FactId).ToArray();

        // AN ALIAS DOES NOT EXEMPT A FACT FROM TIME. The live overload judges belief by
        // `invalidated_at IS NULL` -- "believed NOW" -- so reaching it from a point-in-time recall
        // returns facts the system did not yet know, and the extra rows look exactly like ones the
        // alias legitimately reached. The first cut of this feature did precisely that, which is the
        // same defect D2 exists to prevent, reproduced on a new path a fortnight later.
        using var expiry = remaining is { } budget
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        expiry?.CancelAfter(remaining!.Value);
        var token = expiry?.Token ?? cancellationToken;

        IReadOnlyList<Fact> expanded;
        try
        {
            expanded = await FetchAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (expiry is { IsCancellationRequested: true }
                                                 && !cancellationToken.IsCancellationRequested)
        {
            // OUR timer, not the caller's cancellation: the two are told apart deliberately, because
            // returning the un-expanded facts is correct for one and swallowing a real cancellation
            // would be wrong for the other.
            _logger.LogDebug("Identity expansion exceeded the remaining latency budget; skipped.");
            return facts;
        }

        async Task<IReadOnlyList<Fact>> FetchAsync(CancellationToken ct) => asOf is { } clocks
            ? await _longTerm.GetFactsSharingAliasedEntitiesAsOfAsync(
                seedIds, clocks.Valid, clocks.System, recallOpts.MaxIdentityExpandedFacts, scope, ct)
                .ConfigureAwait(false)
            : await _longTerm.GetFactsSharingAliasedEntitiesAsync(
                seedIds, recallOpts.MaxIdentityExpandedFacts, scope, ct)
                .ConfigureAwait(false);

        if (expanded.Count == 0) return facts;

        // The query already excludes the seeds, but a repository is free to implement this any way it
        // likes and a duplicated fact would be counted twice by exactly the aggregation questions this
        // feature exists to answer.
        var seen = new HashSet<string>(seedIds, StringComparer.Ordinal);
        var widened = new List<Fact>(facts);
        foreach (var fact in expanded)
        {
            if (seen.Add(fact.FactId)) widened.Add(fact);
        }

        return widened;
    }
}
