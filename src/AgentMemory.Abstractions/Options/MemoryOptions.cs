namespace AgentMemory.Abstractions.Options;

/// <summary>
/// Root configuration for the memory system.
/// </summary>
/// <remarks>
/// <para>
/// <b>Scalar options are settable; nested option objects are <c>init</c>-only. That split is
/// deliberate (25.1).</b>
/// </para>
/// <para>
/// Every scalar here used to be <c>init</c>-only, which made the idiomatic
/// <c>Action&lt;MemoryOptions&gt;</c> registration overload unable to configure a single flag — a
/// consumer following the standard .NET options pattern could reach exactly one of twenty option
/// groups (<see cref="Extraction"/>, the only mutable one). Widening <c>init</c> to <c>set</c> is both
/// source- and binary-compatible, so object initialisers keep working and the configure lambda starts
/// working.
/// </para>
/// <para>
/// <b>The nested objects deliberately did not get the same treatment.</b> Several of them default to a
/// shared static singleton — <c>RecallOptions.Default</c>, <c>ContextBudget.Default</c>,
/// <c>MemoryDecayOptions.Default</c>, <c>MemoryRankingOptions.Default</c> are one instance each for the
/// whole process. If their properties were settable, <c>options.Recall.MaxFacts = 5</c> inside a
/// configure lambda would silently mutate the default for every other consumer in the application,
/// including ones registered later. Assign a fresh instance instead:
/// <c>options.Recall = RecallOptions.Default with { MaxFacts = 5 }</c> via an object initialiser, or
/// use the <c>MemoryOptions</c>-instance registration overload.
/// </para>
/// </remarks>
public sealed record MemoryOptions
{
    /// <summary>Short-term memory configuration.</summary>
    public ShortTermMemoryOptions ShortTerm { get; init; } = new();

    /// <summary>Long-term memory configuration.</summary>
    public LongTermMemoryOptions LongTerm { get; init; } = new();

    /// <summary>Reasoning memory configuration.</summary>
    public ReasoningMemoryOptions Reasoning { get; init; } = new();

    /// <summary>Recall configuration.</summary>
    public RecallOptions Recall { get; init; } = RecallOptions.Default;

    /// <summary>
    /// Application-level projection configuration, inherited by any recall that did not ask for its own.
    /// </summary>
    /// <remarks>
    /// Mirrors how <see cref="Recall"/> works: a request whose <c>RecallOptions.Projection</c> is still
    /// the <see cref="MemoryProjectionOptions.Default"/> singleton inherits this value. Both default to
    /// that same singleton, so an unconfigured application is byte-identical.
    /// </remarks>
    public MemoryProjectionOptions Projection { get; init; } = MemoryProjectionOptions.Default;

    /// <summary>Working-memory tier (the compiled per-owner profile block). Off by default.</summary>
    public WorkingMemoryOptions WorkingMemory { get; init; } = new();

    /// <summary>
    /// Per-memory-type recall fan-out (Proposal M, 30.10). Off by default.
    /// </summary>
    /// <remarks>
    /// <c>get; set;</c> rather than <c>init</c>, unlike most siblings here: the #100 lesson is that a
    /// sub-option a host cannot assign from <c>configureMemory</c> is a sub-option that silently
    /// cannot be configured, and several on this type still carry that defect.
    /// </remarks>
    public RecallFanOutOptions FanOut { get; set; } = new();

    /// <summary>
    /// The core memory router (PLAN 40.56): which memory kinds a recall reads, per question. Off by default; restrict-only
    /// when on. See <see cref="MemoryRoutingOptions"/>.
    /// </summary>
    public MemoryRoutingOptions Routing { get; set; } = new();

    /// <summary>
    /// How many distinct texts the embedding orchestrator remembers the vector of (least recently used
    /// evicted). <c>0</c> disables the cache. Left unset, it is <see cref="DefaultEmbeddingCacheCapacity"/>, or <c>0</c> when
    /// <see cref="Isolation"/> is <see cref="MemoryIsolationMode.StrictMultiTenant"/> (see "Multi-tenant hosts" below). A value
    /// the host sets, as the Conversational preset sets 512, is used as given.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Measured on a live turn: the user's message was embedded twice (once as the recall query, once
    /// when stored as a message), and entity names mentioned again were re-embedded every turn, each a
    /// ~1 s remote round trip for an identical vector. An embedding model is a pure function of its
    /// input, so a hit changes nothing but the round trip.
    /// </para>
    /// <para>
    /// The cache belongs to one container and so to one embedding generator; a host that swaps models
    /// swaps containers. Vectors stay in process memory only. A few hundred entries is plenty for a
    /// chat host (each 1,024-wide vector is 4 KB).
    /// </para>
    /// <para>
    /// <b>Multi-tenant hosts:</b> the cache is keyed by text alone and shared by every owner in the
    /// container. No vector or content crosses owners (a vector is a function of its text), but a hit is
    /// measurably faster than a miss, so one owner could in principle infer that some owner recently
    /// embedded an exact text. Leave it off where that timing difference matters. Since 2.4 (owner decision, 22 Nov 2026)
    /// the cache is on by default, except under strict multi-tenant isolation, where it stays off unless set.
    /// </para>
    /// </remarks>
    public int EmbeddingCacheCapacity
    {
        get => _embeddingCacheCapacity
            ?? (Isolation.Mode == MemoryIsolationMode.StrictMultiTenant ? 0 : DefaultEmbeddingCacheCapacity);
        set => _embeddingCacheCapacity = value;
    }

    private int? _embeddingCacheCapacity;

    /// <summary>The embedding cache's size when <see cref="EmbeddingCacheCapacity"/> is left unset (2.4): 512 texts, about 2 MB of 1,024-wide vectors.</summary>
    public const int DefaultEmbeddingCacheCapacity = 512;

    /// <summary>Context budget configuration.</summary>
    public ContextBudget ContextBudget { get; init; } = ContextBudget.Default;

    /// <summary>Whether to enable GraphRAG integration.</summary>
    public bool EnableGraphRag { get; set; }

    /// <summary>
    /// Falls back to an owner-bounded similarity scan when an owner-scoped vector search returns
    /// fewer rows than were asked for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Neo4j's vector index is global, so an owner filter is a POST-filter on a top-K drawn from every
    /// tenant. Measured on a 50-owner corpus, a mean of <b>7 of 60</b> candidates reached the querying
    /// owner. Today only a <i>totally empty</i> result triggers a rescue; a search returning 2 rows of
    /// a requested 10 is accepted as the answer.
    /// </para>
    /// <para>
    /// That is sometimes right and sometimes badly wrong: question <c>5d3d2817</c> returned 2 facts
    /// from a 710-fact graph with the answer present, and was answered incorrectly in both arms.
    /// </para>
    /// <para>
    /// Off by default. It costs one extra query per short result — bounded by the owner's own rows,
    /// not the corpus — and every recorded measurement was taken without it, so turning it on is a
    /// stated decision rather than an inherited one.
    /// </para>
    /// </remarks>
    public bool RescueShortOwnerResults { get; set; }

    /// <summary>
    /// G-14, owner-first vector recall: an owner holding at most this many facts (with shared ones, when the
    /// scope includes them) is searched by scoring its own facts directly instead of asking the global vector
    /// index and filtering afterwards. The index is shared by every owner, so other owners' near-identical
    /// facts can crowd a small owner out entirely (measured: a 24-fact owner got 2 of its facts in the global
    /// top 60, and a stored answer was reported as “nothing stored”); the exact scan cannot be crowded and costs
    /// about the same (1–2 ms at 24 facts, ≈15 ms at 306, ≈0.05 ms a fact). Larger owners keep the index.
    /// Default 500 (≈25 ms at worst); 0 turns it off.
    /// </summary>
    public int OwnerFirstVectorThreshold { get; set; } = 500;

    /// <summary>
    /// G-14 for entities and preferences. In a store shared by several owners, entity and preference vector search ask
    /// the shared index for a global top K and only then keep the owner's rows, so a neighbour owner that grows (many
    /// similar rows) crowds a small owner's own rows out of that top K: one owner's data volume changes another owner's
    /// “most relevant” entities (measured: an untouched owner's writer requests changed when its neighbour grew 4x).
    /// Facts avoid this with <see cref="OwnerFirstVectorThreshold"/>. When true, owner-scoped entity and preference vector
    /// searches follow the same owner-first plan and the same threshold: an owner holding at most that many rows (with
    /// the shared ones, when the scope includes them) is scored exactly, a larger one keeps the index (its own rows
    /// scanned and merged with the index's shared ones). Needs <see cref="OwnerFirstVectorThreshold"/> above 0. Default
    /// false: every query and code path is what it was.
    /// </summary>
    public bool OwnerFirstEntityAndPreferenceSearch { get; set; }

    /// <summary>
    /// G-14 for identity candidates (OWNERFIRST-ID). An owner-only identity candidate lookup reads a pool from the store's
    /// shared name and vector indexes and keeps the owner's hits afterwards; it scores the owner's own entities only when
    /// that pool comes back full and short, and the full-text scores depend on the whole index's term counts. So one
    /// owner's growth changes which candidates another owner's mention gets, and their order (measured: an untouched
    /// owner's identity reads changed when its neighbour grew 4x, with no other owner's entity shown). When true, an
    /// owner's lookup whose scope (the owner's entities, with the shared ones when the lookup includes them, as it does by
    /// default) holds at most <see cref="OwnerFirstVectorThreshold"/> entities scores that scope's entities directly, on
    /// both routes, by the scan's own scores; a larger scope, and a lookup with no owner, keeps the index. Needs
    /// <see cref="OwnerFirstVectorThreshold"/> above 0. Default false: every query and code path is what it was.
    /// </summary>
    public bool OwnerFirstIdentityCandidates { get; set; }

    /// <summary>
    /// How many <b>shared</b> (owner-less) entities, facts and preferences an owner's recall may take, as a
    /// budget of their own. Default 3 (37.1: in simulated conversations the separate budget kept every answer, on every
    /// model tested); null keeps one budget for both, as before. A store without shared memory of a kind is not
    /// searched for it (37.1b), so the budget costs nothing where nothing is shared.
    /// </summary>
    /// <remarks>
    /// <para>
    /// With one budget, a large shared corpus (a book, a product catalogue, a policy manual) competes with
    /// the person's own memories for the same top k, and wins by numbers: measured on four embedding models,
    /// shared items took 7 to 8 of 10 fact slots on questions about the person and pushed out answers the
    /// person had given ("What do I do for a living?"). A similarity floor cannot fix that: the shared items
    /// are not irrelevant by score, only not about the person. Separate budgets can: the owner's own top k
    /// plus the shared top n cut shared items per question from 7.6 to 3.0, every answer kept or better, on
    /// every model tested.
    /// </para>
    /// <para>
    /// When set, an owner's recall that includes shared memory searches twice, once over the owner's own
    /// rows (the usual limit) and once over the shared rows (this limit), and the recalled context says so,
    /// so that renderers label shared items as shared rather than as the person's own. 0 recalls no shared
    /// items. It applies to owner-scoped reads only: an unscoped or single-tenant recall has nothing to
    /// separate. A long-term search called directly (<c>ILongTermMemoryService.SearchFactsAsync</c> and its siblings)
    /// then returns up to its limit of the owner's rows plus up to this many shared ones, own first; shared rows are
    /// the ones with no owner. Predicate expansion and derived facts read the owner's own rows only.
    /// </para>
    /// </remarks>
    public int? SharedRecallBudget { get; set; } = 3;

    /// <summary>
    /// Boosts recalled facts that sit close, in the graph, to the entity the query is about (R6).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Vector similarity asks whether a row <b>looks like</b> the query; this asks whether it is
    /// <b>about</b> what the query is about. A plainly-worded fact hanging directly off the named
    /// entity is often the answer, while a fact that paraphrases the query beautifully may concern
    /// someone else entirely.
    /// </para>
    /// <para>
    /// Reuses <c>MemoryRankingOptions.StructuralDecayGamma</c> as its decay constant rather than
    /// introducing a second one, and does nothing unless that decay is also enabled -- at gamma = 1
    /// every boost is 1.0, so the two extra queries could not change an ordering.
    /// </para>
    /// <para>
    /// Off by default: it changes recall ordering, costs two bounded queries per fact section, and
    /// every recorded measurement was taken without it.
    /// </para>
    /// <para>
    /// <b>Its traversal names <c>:ABOUT</c>, and whether the store contains any now DEPENDS ON
    /// <see cref="ExtractionOptions.LinkFactsToEntities"/>.</b> The path walks
    /// <c>[:RELATED_TO|ABOUT*..4]</c>. This note previously read "pipeline-built stores contain none",
    /// which was true for as long as no ingestion path called
    /// <c>CreateAboutRelationshipAsync</c> — verified at 26,887 of 26,887 facts unlinked. That
    /// changed on 2026-09-15: with <c>LinkFactsToEntities</c> on, extraction writes the edge (measured
    /// 739 edges over 874 facts, 79% linked). With it off, the store still contains none and this
    /// re-ranker traverses <c>RELATED_TO</c> alone, weaker than its own query describes.
    /// </para>
    /// <para>
    /// So the two options are only informative <b>together</b>: the edge without this gate has no
    /// reader, and this gate without the edge has nothing to follow.
    /// </para>
    /// </remarks>
    public bool NodeDistanceReranking { get; set; }

    /// <summary>
    /// Boosts recalled facts the conversation keeps returning to (R7).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A fact the world asserted five times is usually more central than one mentioned once, and
    /// similarity cannot see that: two facts phrased alike score alike however often either was said.
    /// </para>
    /// <para>
    /// <b>Ingestion-side.</b> It counts how often the WORLD re-asserted a fact, not how often we
    /// retrieved it. Ranking on our own retrievals -- the <c>:MemoryReadAudit</c> trail -- would be a
    /// rich-get-richer loop: whatever ranks highly gets retrieved, which raises its count, which
    /// raises its rank. That looks like learning and is self-reinforcement.
    /// </para>
    /// <para>
    /// Logarithmic, so the gap between one mention and three counts while the gap between thirty and
    /// thirty-two does not. Off by default; every recorded measurement was taken without it.
    /// </para>
    /// </remarks>
    public bool MentionFrequencyReranking { get; set; }

    /// <summary>
    /// Starts the post-recall access-tracking write without waiting for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Access tracking is bookkeeping — it feeds decay and retention, and nothing in the recall the
    /// caller is waiting for depends on it. Awaiting it puts a write burst on the pre-model read path:
    /// at shipped defaults, up to 25 nodes updated before the model is invoked.
    /// </para>
    /// <para>
    /// <b>Off by default, and the reason is a hazard rather than caution.</b> The write runs on scoped
    /// services — a driver session, a repository — and a host that disposes its DI scope when the
    /// response is returned will dispose them out from under a deferred write. That surfaces as an
    /// <c>ObjectDisposedException</c> in a log nobody reads, and access tracking silently stops. Hosts
    /// whose scope outlives the response (a long-lived agent, a hosted service) can turn it on; a
    /// short-lived request scope should not.
    /// </para>
    /// <para>
    /// Deferred work is detached from the request's cancellation token deliberately: that token is
    /// cancelled as soon as the response completes, so passing it through would cancel the very write
    /// that was deferred — a feature that looks enabled and does nothing.
    /// </para>
    /// </remarks>
    public bool DeferAccessTracking { get; set; }

    /// <summary>
    /// Routes access tracking through a root-owned background queue instead of the recall path (30.12).
    /// On by default from 2.4 (DRT-5b, the owner's decision D-10); <c>false</c> gives the waited-for write, unchanged.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the <b>safe</b> version of <see cref="DeferAccessTracking"/>, and it supersedes it where
    /// both are set. Deferral starts the write inside the request scope, so a host that disposes that
    /// scope on response completion can dispose the repository under an in-flight write — the failure
    /// that option's own documentation admits to. The queue is owned by the <i>root</i> container and
    /// resolves its own scope per batch, so the write outlives the request by construction.
    /// </para>
    /// <para>
    /// Bounded and drop-on-full: a lost access stamp ages one memory's retention score marginally
    /// against a 30-day half-life, while an unbounded queue turns a slow database into unbounded memory
    /// and a blocking one puts the latency straight back. Drops are counted and logged.
    /// </para>
    /// <para>
    /// DRT-5: each note carries the time of its read, and the queue writes everything waiting (up to 64 recalls) in one
    /// transaction per store, so it keeps up with a busy service. The notes land a few milliseconds after recall returns;
    /// the history service and the decay job wait for them first. A host that ends or freezes between requests (a
    /// serverless function, a command-line tool) calls <see cref="Services.IMemoryAccessTracker.FlushAsync"/> before it
    /// returns, or leaves this option off. A process that is killed loses what was still queued.
    /// </para>
    /// </remarks>
    public bool UseAccessTrackingQueue { get; set; } = true;

    /// <summary>
    /// How many recall batches the access-tracking queue holds before dropping. Default 1024.
    /// </summary>
    public int AccessTrackingQueueCapacity { get; set; } = 1024;

    /// <summary>
    /// How much a fact's confidence moves when the world corroborates or contradicts it (S2).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Today confidence is set once by extraction and never earns or loses anything: a fact stated
    /// five times and one stated in passing carry whatever number the extractor happened to report.
    /// With α &gt; 0 a re-asserted triple gains α, and a fact superseded by a contradiction loses 2α.
    /// </para>
    /// <para>
    /// <b>Asymmetric on purpose.</b> Being contradicted is stronger evidence against a fact than one
    /// more restatement is for it — a claim that is simply repeated may just be a habit of phrasing,
    /// while a claim the world has replaced is one the world stopped believing.
    /// </para>
    /// <para>
    /// Clamped to [0,1] at both ends. Confidence is read by ranking, dedup and decay, and a value
    /// outside that range would propagate into computations where it means nothing.
    /// </para>
    /// <para>
    /// <b>0 (off) by default, and it is the off switch in Cypher too</b>: at α = 0 the upsert's
    /// confidence assignment is byte-for-byte what it was, so no sealed measurement moves. A sensible
    /// starting value is 0.02–0.05 — large enough to separate a well-attested fact over a
    /// conversation, small enough that a single restatement does not overwhelm what extraction judged.
    /// </para>
    /// </remarks>
    public double ConfidenceReinforcementAlpha { get; set; }

    /// <summary>
    /// Routes a turn that names a past time to bitemporal recall at that time (R4).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>RecallAsOfAsync</c> has existed since the bitemporal work, and until now nothing in an
    /// ordinary conversation could reach it: "what did I think back in March?" recalled against now,
    /// exactly like every other question. Without this, the bitemporal read path is a capability
    /// nothing can ask for.
    /// </para>
    /// <para>
    /// Detection is deterministic, needs no model call, and errs heavily toward <b>not</b> matching:
    /// a missed expression costs nothing (the turn recalls against now, today's behaviour), while a
    /// false positive silently narrows recall to a window the user never asked about and returns an
    /// answer that looks entirely ordinary. So "in March" resolves and a bare "March" does not;
    /// "last week" resolves and "the last item" does not.
    /// </para>
    /// <para>
    /// Off by default: it changes which memories a temporal question sees.
    /// </para>
    /// <para>
    /// <b>Scope.</b> Honoured by <c>IMemoryService.RecallAsync</c>, and therefore by everything that
    /// recalls through it — the MCP memory tools, the Agent Framework and Semantic Kernel adapters.
    /// The <c>memory://context/{session_id}</c> MCP <i>resource</i> is the one read surface that does
    /// not: it composes <c>IMemoryContextAssembler</c> directly, and the MCP server references only
    /// AgentMemory.Abstractions by design. Reaching the resolver from there would mean a project
    /// reference to AgentMemory.Core purely for a secondary surface, so the divergence is recorded
    /// here rather than papered over — a temporal question asked through that resource recalls against
    /// now.
    /// </para>
    /// </remarks>
    public bool ResolveTemporalQueries { get; set; }

    /// <summary>
    /// Use a completed calendar period for ordinary fact recall, with the evidence known now.
    /// Explicit belief reads and queries binding both clocks keep their original semantics.
    /// Off by default. When off, no additional parser, search or expansion runs.
    /// </summary>
    public bool ResolveHistoricalPeriods { get; set; }

    /// <summary>
    /// Which clocks a resolved temporal query binds. Defaults to
    /// <see cref="TemporalQueryClocks.ValidTimeOnly"/>. Applies to
    /// <see cref="ResolveTemporalQueries"/> and <see cref="ResolveHistoricalPeriods"/>.
    /// </summary>
    /// <remarks>
    /// <b>Binding the transaction clock by default was a silent-empty-recall bug on a whole class of
    /// host.</b> <c>created_at</c> is ingestion time wherever history was imported, migrated or
    /// backfilled, so an as-of recall at any past instant excludes the entire store and returns an
    /// empty context with no error. See <see cref="TemporalQueryClocks"/> for why the two failure modes
    /// are not symmetric.
    /// </remarks>
    public TemporalQueryClocks TemporalQueryClocks { get; set; } = TemporalQueryClocks.ValidTimeOnly;

    /// <summary>
    /// Stops vector recall shipping the stored embedding back with every hit (rank 13 / payload).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every entity, fact and preference vector search returns the whole node — including its
    /// embedding, which at 384 dimensions is roughly <b>3 KB per item and ~130 KB per turn</b> moved
    /// across the wire, deserialized, and thrown away. Nothing on the recall path reads it: the
    /// similarity was computed inside the index.
    /// </para>
    /// <para>
    /// A measured prototype showed <b>−91% on the entity transaction and −21% on the whole turn</b>
    /// with every quality guard flat.
    /// </para>
    /// <para>
    /// <b>Opt-in, and that is a correctness decision rather than caution.</b> Recalled memories come
    /// back with <c>Embedding = null</c> when this is on. Anything that re-uses a recalled vector —
    /// notably the TCK conformance bridge, which serialises embeddings on three search endpoints —
    /// must leave it off. Making it a setting the caller enables means such a consumer is unaffected
    /// <i>by construction</i>, rather than by remembering to check.
    /// </para>
    /// <para>
    /// Honoured by the entity, fact and preference vector searches, which share one query finisher.
    /// Message and trace searches keep returning whole nodes.
    /// </para>
    /// </remarks>
    public bool OmitEmbeddingsFromRecall { get; set; }

    /// <summary>
    /// Skips the escalation ladder for an owner that holds no rows of the searched label (2.13).
    /// </summary>
    /// <remarks>
    /// <para>
    /// An empty owner-scoped vector search escalates: a widened probe over the <b>global</b> index,
    /// then an owner-scoped scan. For an owner holding nothing of that label both are futile by
    /// construction, and the widened probe is the costly one — it asks the index for up to 2,000
    /// candidates across the whole corpus to find rows that do not exist.
    /// </para>
    /// <para>
    /// <b>Measured before enabling, because shortening the ladder is a trade rather than a free win.</b>
    /// A <i>starved</i> owner — many rows, crowded out of the global top-K by noisier neighbours — is
    /// genuinely recovered by escalation, so a blanket removal loses real answers. The large-owner arm
    /// showed the two populations are cleanly separable: the empty owner returns nothing at every
    /// rung, while the starved owner's rows are found. This option skips the ladder only for the first.
    /// </para>
    /// <para>
    /// <b>Off by default, and MEASURED to be the right default (2026-08-14).</b> Flipping it on and
    /// re-running the hermetic profile moved <c>PERF-R-01</c> from <b>13 queries to 16</b> — worse,
    /// not better. The probe is an <i>additional</i> query per category, and it only pays for itself
    /// when the owner turns out to be empty. On a turn where the owner does hold rows, all it buys is
    /// three probes that answer "yes, look anyway".
    /// </para>
    /// <para>
    /// So this is a bet on the shape of the workload, not a free saving: enable it for a deployment
    /// dominated by owners with little or no stored memory (a large multi-tenant estate with a long
    /// tail of near-empty tenants), and leave it off otherwise. The results are identical either way —
    /// an owner with nothing to find finds nothing, asserted live — so the trade is purely cost, in
    /// both directions.
    /// </para>
    /// <para>
    /// It is also gated because an existence probe that disagreed with the search's own scoping would
    /// skip a rescue that would have worked, and a silent recall loss is not worth one avoided query.
    /// </para>
    /// </remarks>
    public bool SkipEscalationWhenOwnerHasNoRows { get; set; }

    // NOTE: extraction at the Core layer is explicit (call ExtractAndPersistAsync /
    // ExtractFromSessionAsync). Automatic extraction on message persist is an adapter concern, configured
    // by AgentFrameworkOptions.AutoExtractOnPersist. The former EnableAutoExtraction flag here was read
    // nowhere (Core AddMessageAsync never auto-extracted), so it was removed.

    /// <summary>Extraction pipeline configuration.</summary>
    public ExtractionOptions Extraction { get; init; } = new();

    /// <summary>Memory decay and forgetting configuration.</summary>
    public MemoryDecayOptions MemoryDecay { get; init; } = MemoryDecayOptions.Default;

    /// <summary>
    /// Retrieval-ranking configuration (recency / structural re-ranking). Opt-in and schema-neutral;
    /// defaults to <see cref="MemoryProfile.Parity"/> (semantic-only ranking — today's behaviour).
    /// </summary>
    public MemoryRankingOptions Ranking { get; init; } = MemoryRankingOptions.Default;

    /// <summary>
    /// Multi-tenant isolation policy configuration. Defaults to
    /// <see cref="MemoryIsolationMode.SingleTenant"/> (today's backward-compatible behavior); see
    /// <c>docs/getting-started.md</c> "Owner isolation" before enabling a stricter mode.
    /// </summary>
    public MemoryIsolationOptions Isolation { get; init; } = new();

    /// <summary>
    /// The Conversational preset: what an assistant that talks with one person over many sessions needs, switched on
    /// together. Register it with <c>services.AddAgentMemoryCore(MemoryOptions.CreateConversational())</c>, and pair it
    /// with <c>LlmExtractionOptions.ApplyConversational()</c> and <c>AgentFrameworkOptions.ApplyConversational()</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What it switches on.</b>
    /// <list type="bullet">
    /// <item>Changes of mind close what they replace: <see cref="ExtractionOptions.SupersedeReplacedFacts"/> and <see cref="ExtractionOptions.RenameOnCorrectedName"/>.</item>
    /// <item>One person stays one person: <see cref="ExtractionOptions.CanonicalFactSubjects"/>, <see cref="ExtractionOptions.LinkFactsToEntities"/>, partial-name matching, and type-tolerant resolution.</item>
    /// <item>One statement stays one fact: <see cref="ExtractionOptions.DeduplicateWithinExtraction"/>.</item>
    /// <item>Nothing is learned from questions and greetings: <see cref="ExtractionOptions.SkipPlainQuestions"/> and <see cref="ExtractionOptions.SkipUninformativeTurns"/>.</item>
    /// <item>Recall: the relationships of what is recalled (<see cref="RecallOptions.MaxRelationships"/> = 5), questions that name a time (<see cref="ResolveTemporalQueries"/>), compound questions split (<see cref="FanOut"/>), and "Lately" in the profile block.</item>
    /// <item><b>Strict owner isolation</b> (<see cref="MemoryIsolationMode.StrictMultiTenant"/>): every call needs an owner, and a host that sets none is refused rather than mixing people's memories.</item>
    /// <item>Speed: an embedding cache, access stamps off the answer path, and no escalation for kinds an owner has none of.</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>Checked, not asserted.</b> The preset as a whole was run against the library defaults on scripted conversations
    /// with answer and graph checks, held-out ones included: 100 of 101 checks against 86 (PLAN 40.9).
    /// The contents are frozen for a major version: a later minor release does not change what this preset means.
    /// </para>
    /// <para>
    /// Everything here stays individually settable afterwards: this returns an ordinary <see cref="MemoryOptions"/>.
    /// </para>
    /// </remarks>
    public static MemoryOptions CreateConversational()
    {
        var options = new MemoryOptions
        {
            Recall = RecallOptions.Default with { MaxRelationships = 5 },
            ResolveTemporalQueries = true,
            EmbeddingCacheCapacity = 512,
            UseAccessTrackingQueue = true,
            SkipEscalationWhenOwnerHasNoRows = true,
        };
        options.FanOut.Enabled = true;
        options.Isolation.Mode = MemoryIsolationMode.StrictMultiTenant;
        options.WorkingMemory.RecentTopicsDays = 7;
        var extraction = options.Extraction;
        extraction.SupersedeReplacedFacts = true;
        extraction.RenameOnCorrectedName = true;
        extraction.CanonicalFactSubjects = true;
        extraction.DeduplicateWithinExtraction = true;
        extraction.LinkFactsToEntities = true;
        extraction.SkipPlainQuestions = true;
        extraction.SkipUninformativeTurns = true;
        extraction.EntityResolution.EnablePartialNameMatch = true;
        extraction.EntityResolution.TypeStrictFiltering = false;
        return options;
    }

    /// <summary>
    /// The Recommended preset: the Conversational preset with what the storage and retrieval research measured
    /// as better, switched on together. Register it with <c>services.AddAgentMemoryCore(MemoryOptions.CreateRecommended())</c>,
    /// and pair it with <c>LlmExtractionOptions.ApplyRecommended()</c> (the store-aware writer) and, with a judge endpoint
    /// configured, <c>MemoryGateOptions.ApplyRecommended()</c> (the update judge and the retrieval memory router).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What it changes.</b> The <see cref="CreateConversational"/> configuration with automatic query fan-out
    /// disabled (explicit request subqueries still work), plus
    /// <see cref="ExtractionOptions.BitemporalChanges"/>: a change ends the old value's valid time and keeps it believed,
    /// so a question about the past keeps the value that was true then; and <see cref="MemoryProjectionOptions.ResolveSupersessions"/>:
    /// a recalled fact shows what it replaced, "(since D; previously X)", so a question about an earlier value finds it
    /// (LongMemEval knowledge-update one turn at a time: 63 of 78 without, 72 and 71 with; on HaluMem a note that only
    /// restated the value cost 3 points on updates until such notes were left out). The store-aware writer was measured
    /// with exactly this memory configuration.
    /// </para>
    /// <para>
    /// <b>The halves in other packages.</b> <c>LlmExtractionOptions.ApplyRecommended()</c> writes each turn with the
    /// store-aware writer: on two fresh twelve-session worlds, 90.8% and 87.8% of what it stored was right
    /// against the extractors' 42.3% and 39.1%. Its closings apply only when the update judge confirms them, which
    /// <c>MemoryGateOptions.ApplyRecommended()</c> turns on together with the retrieval memory router ( every
    /// needed memory reached the prompt on 96.1% and 96.5% of turns, against 67.6% and 76.8% for the similarity floor).
    /// Retrieval judging needs a configured endpoint; without one, recall uses the similarity floor.
    /// The Recommended extraction preset enables the host chat model to judge writer-named closings when no
    /// external judge answers. A negative external verdict is not retried through that fallback.
    /// </para>
    /// <para>
    /// <b>Not with held question turns.</b> The writer takes a window with exactly one user message, the turn it was
    /// measured on, and answers a question turn by writing nothing. <c>AgentFrameworkOptions.DeferQuestionTurns</c> (in the
    /// Conversational preset's Agent Framework half) releases a held question together with the next turn, a window the
    /// extractors then write instead. Use <c>AgentFrameworkOptions.ApplyRecommended()</c> to disable that deferral,
    /// including when migrating an existing Conversational configuration.
    /// </para>
    /// <para>
    /// <b>Host composition.</b> This is a supported 2.0 configuration. Existing low-level and Conversational
    /// defaults remain compatible; hosts choose Recommended explicitly. Every option remains individually
    /// settable afterwards: this returns an ordinary <see cref="MemoryOptions"/>.
    /// </para>
    /// </remarks>
    public static MemoryOptions CreateRecommended()
    {
        var options = CreateConversational();
        options.Extraction.BitemporalChanges = true;
        options.FanOut.Enabled = false;
        return options with
        {
            Projection = options.Projection with { ResolveSupersessions = true },
            // Look-ahead recall: what is coming up for a question that looks ahead, the facts inside a period the
            // question names or anchors on an event ("go-live week"), and what overlaps in time with the dated facts
            // recalled. All three read by date, so a trip that clashes with a go-live is seen although nothing about
            // it resembles the question (the Bruna scenario, tools/AgentMemory.Scenarios).
            Recall = options.Recall with { Upcoming = true, TimeWindows = true, OverlapExpansion = true },
        };
    }

    /// <summary>
    /// The evidence-selection preset: the memory and recall half of the configuration the sealed who's-who reads measured
    /// (v18s and v19s; the scenario tool's identity-writer arm asking <c>S60PEWKLAE</c>). It is
    /// <see cref="CreateRecommended"/> with four read-only context turns for the extractors
    /// (<see cref="ExtractionOptions.ExtractionContextTurns"/>) and the measured selection
    /// (<see cref="RecallOptions.WithMeasuredSelection"/>: the fact-selection reader, the namesake line judge, past
    /// messages and the relation anchor, with no person or event details added after the reader has chosen and no entities
    /// block once its reply was read; the reads before 24 Dec 2026 had both details on, those before 27 Dec 2026 the
    /// referent lane, and those before 28 Dec 2026 the entities block).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Opt-in: <see cref="CreateRecommended"/> and the defaults do not change. Pair it with
    /// <c>LlmExtractionOptions.ApplyEvidenceSelection()</c> (the writer half) and
    /// <c>IdentityResolutionOptions.ApplyEvidenceSelection()</c> (the identity half); the measured reads used all three,
    /// with identity adjudication registered. It needs no passage reranker: with the selection reader on, the reader
    /// chooses from the search's own pool in place of a scorer, and a registered reranker is not consulted (dry replays of
    /// three sealed stores with none registered gave the same prompts, 576 of 576).
    /// </para>
    /// <para>
    /// Cost: recall makes model calls (the selection reader, the past-message reader, the relation anchor and the line
    /// judge), and the median prompt measured about 750 tokens. Every option stays individually settable afterwards.
    /// </para>
    /// <para>
    /// Limits, measured in English conversations only (strategy review 11, section 2.4). The relation anchor, the referent
    /// lane and the namesake line judge find a name by its capital letter. In a script without letter case (Chinese,
    /// Japanese, Korean, Thai, Arabic, Hebrew, Devanagari) they find none: the anchor and the line judge ask nothing, and
    /// the lane is asked but adds nothing. In German every noun is capitalised, so common nouns are taken for names and
    /// a German question word that opens a question counts as a name word. Cyrillic and Greek names are found. The
    /// referent lane is shown at most <see cref="RecallOptions.MaxReferentLaneOwnerLines"/> of the owner's lines, the
    /// oldest first: an owner with more never shows the lane their newest lines (on the measured stores of the newer
    /// sets the main owner had 320 to 350 such lines). <c>NameHelperLanguageLimitsTests</c> states each limit.
    /// </para>
    /// <para>
    /// Its readers start together (<see cref="RecallOptions.ReadersTogether"/>), so the identity adjudicator must take three
    /// calls at once: <c>AddIdentityAdjudication</c> allows eight by default; registered with fewer, a refused reader's part
    /// is left out of the context, as when its call fails.
    /// </para>
    /// </remarks>
    public static MemoryOptions CreateEvidenceSelection()
    {
        var options = CreateRecommended();
        options.Extraction.ExtractionContextTurns = 4;
        return options with { Recall = options.Recall.WithMeasuredSelection() };
    }
}
