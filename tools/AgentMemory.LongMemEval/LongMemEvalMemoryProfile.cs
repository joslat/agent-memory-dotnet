using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Extraction.Llm;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Testcontainers.Neo4j;

namespace AgentMemory.LongMemEval;

/// <summary>A disposable, pinned Neo4j profile for public LongMemEval characterization runs.</summary>
internal sealed class LongMemEvalMemoryProfile : IAsyncDisposable
{
    private const string Image = "neo4j:5.26";
    private const string User = "neo4j";
    private const string Password = "longmemeval-password";

    private Neo4jContainer? _container;
    private ServiceProvider? _provider;
    private AsyncServiceScope _scope;
    private bool _scopeCreated;

    public IServiceProvider Services => _scope.ServiceProvider;

    public static async Task<LongMemEvalMemoryProfile> StartAsync(
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        IChatClient? extractionChatClient,
        LongMemEvalMemoryMode memoryMode,
        string? extractionModelId,
        int embeddingDimensions,
        TextWriter log,
        CancellationToken cancellationToken,
        string? volumeName = null,
        bool enableBatchedPreparation = false,
        bool multiSessionBatch = true,
        int maxConcurrentBatchesPerExtraction = 1,
        int maxConcurrentExtractionBatches = 0,
        bool usePredicateVocabulary = false,
        AssistantContentMode assistantContent = AssistantContentMode.Ignore,
        bool resolveTemporalQueries = false,
        bool rescueShortOwnerResults = false,
        bool supersedeReplacedFacts = false,
        bool linkFactsToEntities = false,
        bool nodeDistanceReranking = false,
        bool temporalValidity = false,
        bool captureIdentityAliases = false,
        bool resolveSupersessions = false,
        // C-D finding (2026-09-05): RecallFanOutOptions.Enabled defaults false and NOTHING under
        // tools/ set it, so the feature built for multi-hop recall had never been switched on in a
        // measurement. Same reachable-but-not-fed shape as RescueShortOwnerResults and
        // SupersedeReplacedFacts above -- the third time in this one file.
        bool recallFanOut = false,
        string? graphRagIndexName = null,
        int? extractionSeed = null,
        // 30.9c gap: every Phase-30 Wave-C capability ships dark AND had no way in from the harness,
        // so the features built to move these very numbers were the one thing no run could exercise.
        // Same defect the RescueShortOwnerResults comment below records, one wave later.
        PhaseThirtyFeatures? phase30 = null,
        // Recall-side only: tells the reader how well each item matched. Off unless asked for.
        bool annotateMatchQuality = false,
        LongMemEvalPreset preset = LongMemEvalPreset.Sealed,
        // 40.65/40.66. The bitemporal option under test, and a replayed clock: with one, every time the store
        // stamps (when a fact was learned, closed, recorded) is the replayed session's date, not the run's.
        bool bitemporalChanges = false,
        TimeProvider? clock = null,
        // EvidenceSelection only: a dedicated client for the identity adjudicator the selection reader asks, so reader
        // calls are metered apart from extraction (which prepared evaluation requires to stay at zero). Null = no change.
        IChatClient? identityReaderClient = null)
    {
        ArgumentNullException.ThrowIfNull(embeddingGenerator);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(embeddingDimensions);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            maxConcurrentBatchesPerExtraction);
        ArgumentOutOfRangeException.ThrowIfNegative(maxConcurrentExtractionBatches);

        if (memoryMode.UsesExtraction() && extractionChatClient is null)
        {
            throw new ArgumentNullException(
                nameof(extractionChatClient), "Structured and hybrid modes require a real extraction chat client.");
        }
        var profile = new LongMemEvalMemoryProfile();
        try
        {
            await profile.InitializeAsync(
                    embeddingGenerator,
                    extractionChatClient,
                    memoryMode,
                    extractionModelId,
                    embeddingDimensions,
                    log,
                    volumeName,
                    enableBatchedPreparation,
                    multiSessionBatch,
                    maxConcurrentBatchesPerExtraction,
                    maxConcurrentExtractionBatches,
                    usePredicateVocabulary,
                    assistantContent,
                    resolveTemporalQueries,
                    rescueShortOwnerResults,
                    supersedeReplacedFacts,
                    linkFactsToEntities,
                    nodeDistanceReranking,
                    temporalValidity,
                    captureIdentityAliases,
                    resolveSupersessions,
                    recallFanOut,
                    phase30 ?? PhaseThirtyFeatures.AllOff,
                    graphRagIndexName,
                    extractionSeed,
                    annotateMatchQuality,
                    preset,
                    bitemporalChanges,
                    clock,
                    identityReaderClient,
                    cancellationToken)
                .ConfigureAwait(false);
            return profile;
        }
        catch
        {
            await profile.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task InitializeAsync(
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        IChatClient? extractionChatClient,
        LongMemEvalMemoryMode memoryMode,
        string? extractionModelId,
        int embeddingDimensions,
        TextWriter log,
        string? volumeName,
        bool enableBatchedPreparation,
        bool multiSessionBatch,
        int maxConcurrentBatchesPerExtraction,
        int maxConcurrentExtractionBatches,
        bool usePredicateVocabulary,
        AssistantContentMode assistantContent,
        bool resolveTemporalQueries,
        bool rescueShortOwnerResults,
        bool supersedeReplacedFacts,
        bool linkFactsToEntities,
        bool nodeDistanceReranking,
        bool temporalValidity,
        bool captureIdentityAliases,
        bool resolveSupersessions,
        bool recallFanOut,
        PhaseThirtyFeatures phase30,
        string? graphRagIndexName,
        int? extractionSeed,
        bool annotateMatchQuality,
        LongMemEvalPreset preset,
        bool bitemporalChanges,
        TimeProvider? clock,
        IChatClient? identityReaderClient,
        CancellationToken cancellationToken)
    {
        log.WriteLine($"longmemeval: starting {Image}...");
        var builder = new Neo4jBuilder(Image)
            .WithEnvironment("NEO4J_AUTH", $"{User}/{Password}");
        if (!string.IsNullOrWhiteSpace(volumeName))
            builder = builder.WithVolumeMount(volumeName, "/data");

        _container = builder.Build();
        await _container.StartAsync(cancellationToken).ConfigureAwait(false);

        var services = ConfigureServices(
            _container.GetConnectionString(),
            embeddingGenerator,
            extractionChatClient,
            memoryMode,
            extractionModelId,
            embeddingDimensions,
            enableBatchedPreparation,
            maxConcurrentBatchesPerExtraction,
            maxConcurrentExtractionBatches,
            usePredicateVocabulary,
            assistantContent,
            resolveTemporalQueries,
            rescueShortOwnerResults,
            supersedeReplacedFacts,
            linkFactsToEntities,
            nodeDistanceReranking,
            temporalValidity,
            captureIdentityAliases,
            resolveSupersessions,
            recallFanOut,
            phase30,
            graphRagIndexName,
            multiSessionBatch,
            extractionSeed,
            annotateMatchQuality,
            preset,
            bitemporalChanges,
            clock,
            identityReaderClient);

        _provider = services.BuildServiceProvider();
        _scope = _provider.CreateAsyncScope();
        _scopeCreated = true;

        await Services.GetRequiredService<ISchemaBootstrapper>()
            .BootstrapAsync(cancellationToken)
            .ConfigureAwait(false);
        log.WriteLine("longmemeval: schema ready.");
    }

    /// <summary>
    /// The profile's DI wiring, separated from container startup so it can be asserted on without a
    /// live Neo4j.
    /// </summary>
    /// <remarks>
    /// K6 measured GraphRAG returning zero items and very nearly reported that as a property of the
    /// surface. It was a wiring fault, and it cost a full evaluation run to find. Registration that
    /// can only be exercised by paying for a run is registration that gets verified by spending
    /// money, so this is reachable from a test instead.
    /// </remarks>
    internal static ServiceCollection ConfigureServices(
        string neo4jUri,
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        IChatClient? extractionChatClient,
        LongMemEvalMemoryMode memoryMode,
        string? extractionModelId,
        int embeddingDimensions,
        bool enableBatchedPreparation,
        int maxConcurrentBatchesPerExtraction,
        int maxConcurrentExtractionBatches,
        bool usePredicateVocabulary,
        AssistantContentMode assistantContent,
        bool resolveTemporalQueries,
        bool rescueShortOwnerResults,
        bool supersedeReplacedFacts,
        bool linkFactsToEntities,
        bool nodeDistanceReranking,
        bool temporalValidity,
        bool captureIdentityAliases,
        bool resolveSupersessions,
        bool recallFanOut,
        PhaseThirtyFeatures phase30,
        string? graphRagIndexName,
        bool multiSessionBatch = true,
        int? extractionSeed = null,
        bool annotateMatchQuality = false,
        LongMemEvalPreset preset = LongMemEvalPreset.Sealed,
        bool bitemporalChanges = false,
        TimeProvider? clock = null,
        IChatClient? identityReaderClient = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));
        // Registered before the library's TryAdd, so the replayed clock is the one every service reads (G1).
        if (clock is not null) services.AddSingleton(clock);
        Action<LlmExtractionOptions>? configureLlm = memoryMode.UsesExtraction()
            ? options =>
            {
                options.ModelId = extractionModelId;
                options.Temperature = 0;
                options.MaxRetries = 2;
                options.UseJsonResponseFormat = true;
                // These select DIFFERENT extractors and were previously driven by one boolean, so the
                // single-session unified path could not be measured at all: every one of the 55 recorded
                // runs was unified+multi-session, i.e. LlmMultiSessionUnifiedMemoryExtractor via
                // ExtractBatchAsync. An ordinary consumer who enables UseUnifiedExtraction gets
                // LlmUnifiedMemoryExtractor instead, which no measurement had ever exercised.
                // multiSessionBatch defaults to true, so every existing base and manifest is unaffected.
                options.UseUnifiedExtraction = enableBatchedPreparation;
                options.UseMultiSessionBatchExtraction = enableBatchedPreparation && multiSessionBatch;
                options.MaxConcurrentBatchesPerExtraction = maxConcurrentBatchesPerExtraction;
                options.MaxConcurrentExtractionBatches = maxConcurrentExtractionBatches;
                options.UsePredicateVocabulary = usePredicateVocabulary;
                options.AssistantContent = assistantContent;
                // 30.1. The one lever the provider offers against extraction nondeterminism, and it
                // had no writer here: Temperature is already 0 and this deployment REJECTS an explicit
                // zero, so the request runs at the provider default of 1.0. Three cold builds of one
                // configuration agreed on 7.5% of their canonical triples and scored 25 accuracy points
                // apart. Null (the default) sends nothing and reproduces every sealed measurement; a
                // value is best-effort, which is why whether it helps is measured rather than assumed.
                options.Seed = extractionSeed;
                // THE NINTH LEVER, and the precondition for the other two. Defaults to Ignore, and
                // this harness never set it -- so NO fact in any run this project has made carries
                // valid_from or valid_until. Firing requires `valid_from IS NOT NULL` and
                // ValidTime=Current filters on `(valid_from IS NULL OR ...)`, which NULL satisfies,
                // so BOTH were no-ops by construction. Off unless asked for.
                options.TemporalValidity = temporalValidity
                    ? TemporalValidityMode.Extract
                    : TemporalValidityMode.Ignore;
                // E-1, and the ELEVENTH reachable-but-never-fed lever. `ExtractedEntity.Aliases`
                // flows into `Entity.Aliases`, resolution merges them and `GetByNameAsync` matches
                // them -- the field is plumbed end to end. What was missing is anything telling the
                // model to fill it: the multi-session prompt's only example is `"aliases":[]`, right
                // under "use empty arrays when a category has no supported memory". So every store
                // this project has built records the corpus's stated identities -- "the new flat is
                // the place on Ferrow Row" -- as ordinary prose and never as an alias.
                options.CaptureIdentityAliases = captureIdentityAliases;
                if (preset == LongMemEvalPreset.Sealed)
                {
                    // 2026-09-27 defaults (name capture, questions ignored) pinned off: the measured path.
                    options.CaptureUserName = false;
                    options.IgnoreQuestions = false;
                    return;
                }

                // 40.10. A product configuration: the shipped extraction defaults (plus the preset object itself),
                // and only the harness's mechanics kept: model, retries, JSON, the extractor it selects, concurrency.
                options.TemporalValidity = TemporalValidityMode.Ignore;
                options.CaptureIdentityAliases = false;
                if (preset == LongMemEvalPreset.Conversational)
                    options.ApplyConversational();
                // EvidenceSelection reads Recommended's store, so it extracts as Recommended does; the writer-side
                // ApplyEvidenceSelection settings and ExtractionContextTurns=4 would not match that graph.
                if (preset is LongMemEvalPreset.Recommended or LongMemEvalPreset.EvidenceSelection)
                    options.ApplyRecommended();
                options.UseUnifiedExtraction = enableBatchedPreparation;
                options.UseMultiSessionBatchExtraction = enableBatchedPreparation && multiSessionBatch;
            }
            : null;
        var memoryOptions = preset == LongMemEvalPreset.Sealed
            ? null
            : ProductOptions(preset, graphRagIndexName is not null, annotateMatchQuality, bitemporalChanges);
        services.AddNeo4jAgentMemory(
            // K9.1: the instance overload. The Action<MemoryOptions> one cannot set anything -
            // MemoryOptions is an init-only record, so a configure lambda can neither assign its
            // properties nor keep a `with` expression's result.
            memoryOptions ?? new MemoryOptions
            {
                EnableGraphRag = graphRagIndexName is not null,
                // 13.3. Off by default so every sealed measurement keeps taking the path it was taken
                // under; the ablation turns it on explicitly and re-runs the SAME frozen corpus.
                ResolveTemporalQueries = resolveTemporalQueries,
                // 22.4. A coverage lever with ZERO harness references until now: the one option aimed
                // squarely at "a short scoped result falls back to a bounded scan" could not be set
                // from the benchmark, so the mechanism most directly matching the measured failure
                // mode was the one thing no run could exercise.
                RescueShortOwnerResults = rescueShortOwnerResults,
                // 2026-09-27 default (G-14: small owners scored exactly, not via the global index) pinned off:
                // every sealed measurement was taken on the index path.
                OwnerFirstVectorThreshold = 0,
                // Off unless asked for, so every sealed measurement keeps its path. FanOut is a
                // mutable class precisely so this assignment is possible (#100 lesson).
                FanOut = { Enabled = recallFanOut },
                // 30.4 / 30.6. Off unless the run asks for them, so every sealed measurement keeps
                // taking the path it was taken under; an ablation turns one on and re-runs the SAME
                // frozen corpus and seed.
                // MinFactMentionCount pinned to the 2 the measured wm arm ran with (the library default became 1).
                // RecentStableFactSlots pinned to 0: the measured arm chose slots by mentions only.
                WorkingMemory = { Enabled = phase30.WorkingMemory, MinFactMentionCount = 2, RecentStableFactSlots = 0 },
                // WAVE E-1 FOLLOW-UP. The READ side of the identity edge. Its traversal walks
                // [:RELATED_TO|ABOUT*..4], and until E-1 no store this library built contained a
                // single ABOUT edge -- so the re-ranker has always been weaker than its own query
                // describes. This verb could not set it at all, so no benchmark run has ever had it
                // on. Off unless asked for, and only informative alongside LinkFactsToEntities.
                NodeDistanceReranking = nodeDistanceReranking,
                Extraction =
                {
                    DerivedMemory = { Enabled = phase30.ArithmeticMemory },
                    // 2026-09-27 default (facts stored under the user's name) pinned off: the measured path.
                    ResolveUserToName = false,
                    // The lever the four-vertical run proved was missing. `SupersedeReplacedFacts`
                    // defaults FALSE and no harness reference existed, so the Bitemporal vertical --
                    // whose whole subject is supersession -- was measured against an append-only
                    // store: no fact ever carried `invalidated_at`, no `:SUPERSEDED_BY` edge was
                    // ever written, and 0.783 was the feature's off-state, not its performance.
                    //
                    // Same shape as RescueShortOwnerResults above, one wave later: the option aimed
                    // squarely at the measured failure mode was the one thing no run could set. Off
                    // unless asked for, so every sealed measurement keeps its path.
                    SupersedeReplacedFacts = supersedeReplacedFacts,
                    // 40.65. Off unless asked for, so every sealed measurement keeps its path.
                    BitemporalChanges = bitemporalChanges,
                    // W-E1, and the SEVENTH reachable-but-never-fed lever this project has found.
                    // `CreateAboutRelationshipAsync` is public, unit-tested and proven against live
                    // Neo4j; no ingestion path ever called it, so every store probe reports
                    // `0 entity(ies)` on every line. The measured consequence is a gradient across
                    // three verticals whose shapes all need one operation -- resolve a referent to an
                    // entity: semantic co-reference 11/15, episodic participant-attribution 1/15,
                    // conjunction alias-then-count 1/15 with FOURTEEN undercounts and ZERO
                    // overcounts, which is the signature of a missing join rather than a bad ranking.
                    //
                    // Matching is by NAME and does NOT resolve aliases. Off unless asked for, so
                    // every sealed measurement keeps its path.
                    LinkFactsToEntities = linkFactsToEntities,
                },
                // 30.9d. The SECOND reachable-but-never-fed lever inside one intervention, and the
                // one the ON ablation's own result points at. `SupersessionProjectionFeature` is
                // fully built and renders "(since D; previously Y)" -- its docstring names the loss
                // verbatim ("a superseded fact is not 'shown as old' -- it is absent") -- but it is
                // gated on ResolveSupersessions, which defaults false, and NO harness ever set it.
                //
                // That explains the 0.767 null exactly: with writes on and rendering off, the
                // superseded value is filtered out of recall and the surviving value arrives with no
                // cue it ever replaced anything, so misses moved from "value absent" to "had it and
                // chose the wrong side". This is the lever that makes currency legible.
                //
                // Assigned CONDITIONALLY, and that is not stylistic. MemoryProjectionOptions.Default
                // is reference-compared to distinguish "unset" from "set to the defaults"
                // (MemoryContextAssembler.cs:119), so handing back a `with`-copy even in the off case
                // would change identity for every sealed measurement. Off must stay byte-identical.
                //
                // `Default with` also preserves MaxSupersessionChain = 3, which this arm deliberately
                // does NOT tune: chain depth is its own ablation with its own pre-registration.
                //
                // AnnotateMatchQuality joins it under the same rule. It renders each recalled item's
                // match score and says when nothing matched well: the memory-layer half of an
                // abstention. It is recall-only, so a prepared store is re-read with it on, never rebuilt.
                Projection = resolveSupersessions || annotateMatchQuality
                    ? MemoryProjectionOptions.Default with
                    {
                        ResolveSupersessions = resolveSupersessions,
                        AnnotateMatchQuality = annotateMatchQuality,
                    }
                    : MemoryProjectionOptions.Default,
            },
            neo4j =>
            {
                // The Wave-C features persist through SchemaExtensions; without the matching
                // extension installed their DDL is absent and the writes fail at the store rather
                // than doing nothing, which would read as a broken feature instead of a dark one.
                foreach (var extension in phase30.Extensions)
                    neo4j.Extensions.Add(extension);
                neo4j.Uri = neo4jUri;
                neo4j.Username = User;
                neo4j.Password = Password;
                neo4j.Database = "neo4j";
                neo4j.EmbeddingDimensions = embeddingDimensions;
            }, configureLlm);

        if (graphRagIndexName is not null)
        {
            // Deliberately pointed at one of the memory layer's own vector indexes, because this
            // corpus contains no separate knowledge graph - which is the setting upstream actually
            // targets. That limits what the result can mean, and the limit is recorded rather than
            // discovered afterwards.
            //
            // The retrieval query is not optional decoration. K10: with the default projection, a
            // Fact node has no `text` or `content` property, so every item's prompt text becomes the
            // driver's dump of the whole node - embedding vector included. Projecting the triple
            // explicitly also carries fact_id through into metadata, which is what makes the
            // duplication measurement possible at all.
            services.AddGraphRagAdapter(graphRag =>
            {
                graphRag.IndexName = graphRagIndexName;
                graphRag.SearchMode = GraphRagSearchMode.Vector;
                graphRag.RetrievalQuery =
                    "RETURN node.subject + ' ' + node.predicate + ' ' + node.object AS text, " +
                    "node.id AS fact_id, score";
            });
        }

        services.RemoveAll<IEmbeddingGenerator<string, Embedding<float>>>();
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(
            embeddingGenerator);

        if (extractionChatClient is not null)
            services.AddSingleton(extractionChatClient);

        ConfigureIdentityReader(services, preset, identityReaderClient);
        return services;
    }

    /// <summary>
    /// The selection reader asks the identity adjudicator, which by default runs on the extraction client. Prepared
    /// evaluation forbids extraction calls, so the EvidenceSelection arm gives it its own (metered) client. Every other
    /// preset, and a missing client, leave the registrations untouched.
    /// </summary>
    internal static void ConfigureIdentityReader(IServiceCollection services, LongMemEvalPreset preset, IChatClient? readerClient)
    {
        if (preset == LongMemEvalPreset.EvidenceSelection && readerClient is not null)
            services.AddIdentityAdjudication(_ => readerClient);
    }

    /// <summary>
    /// 40.10. What a user gets: the library's own defaults, or those plus the Conversational preset object. Only the
    /// harness's recall-side mechanics are added (a GraphRAG index when asked, match quality when asked).
    /// </summary>
    internal static MemoryOptions ProductOptions(
        LongMemEvalPreset preset, bool graphRag, bool annotateMatchQuality, bool bitemporalChanges = false)
    {
        var options = preset switch
        {
            LongMemEvalPreset.Conversational => MemoryOptions.CreateConversational(),
            LongMemEvalPreset.Recommended => MemoryOptions.CreateRecommended(),
            // Recall only: Recommended's options plus the measured selection stack. CreateEvidenceSelection() is not
            // used because it also sets ExtractionContextTurns=4, which would not match the store Recommended wrote.
            LongMemEvalPreset.EvidenceSelection => WithMeasuredSelection(MemoryOptions.CreateRecommended()),
            _ => new MemoryOptions(),
        };
        options.EnableGraphRag = graphRag;
        // 40.65: the one product option an arm may add on top of the preset; off keeps the preset as shipped (the
        // Recommended preset ships with it on).
        if (bitemporalChanges)
            options.Extraction.BitemporalChanges = true;
        return annotateMatchQuality
            ? options with { Projection = MemoryProjectionOptions.Default with { AnnotateMatchQuality = true } }
            : options;
    }

    private static MemoryOptions WithMeasuredSelection(MemoryOptions options) =>
        options with { Recall = options.Recall.WithMeasuredSelection() };

    public async ValueTask DisposeAsync()
    {
        if (_scopeCreated)
            await _scope.DisposeAsync().ConfigureAwait(false);
        if (_provider is not null)
            await _provider.DisposeAsync().ConfigureAwait(false);
        if (_container is not null)
            await _container.DisposeAsync().ConfigureAwait(false);
    }
}
