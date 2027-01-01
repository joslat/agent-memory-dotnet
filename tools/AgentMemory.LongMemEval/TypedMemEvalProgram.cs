using System.Globalization;
using System.Reflection;
using System.Text.Json;
using AgentEval.Memory.External.Models;
using AgentEval.Memory.External.TypedMemEval;
using AgentMemory.Abstractions.Services;
using Azure;
using Azure.AI.OpenAI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace AgentMemory.LongMemEval;

/// <summary>
/// The <c>--typedmemeval</c> verb: runs one TypedMemEval vertical (or all five) against the
/// structured AgentMemory stack, the oracle ceiling, or the Prospective control arm.
/// </summary>
/// <remarks>
/// <para>
/// <b>Citation rule (ADR-026):</b> results are cited as "TypedMemEval-&lt;Vertical&gt; (AgentEval)"
/// and are never summed or averaged with LongMemEval numbers. Nothing here hard-codes a corpus
/// hash or question count — identity comes from the result's own provenance, so the 0.23 corpus
/// revision changes file names and hashes without changing this code.
/// </para>
/// <para>
/// <c>--runs N</c> repeats the identical configuration sequentially and, past one run, prints the
/// <see cref="TypedMemEvalRunSet.Summarize"/> band — including <c>QuestionsWithFlips</c>, the
/// number that says whether a narrow band is evidence or coincidence. Banding requires a
/// <c>--random-seed</c>, because unseeded runs draw different questions and
/// <see cref="TypedMemEvalRunSet"/> rightly refuses to band different experiments.
/// </para>
/// <para>
/// The memory arm always runs the <b>structured</b> mode: it is the stack under measurement, and
/// the timestamped channel's point-in-time recall performs no semantic message search, so a raw or
/// hybrid arm under it could never fill a message budget honestly.
/// </para>
/// </remarks>
internal static class TypedMemEvalProgram
{
    /// <summary>Answer-context item budget, matching the main verb's default.</summary>
    private const int DefaultMaxRelevant = 30;

    /// <summary>
    /// Every option this verb accepts. An option listed here is a promise that the verb honours
    /// it — the guard tests hold each name against a property on the options record.
    /// </summary>
    internal static readonly string[] KnownOptions =
    [
        "--typedmemeval", "--max-questions", "--random-seed", "--answer-seed",
        "--runs", "--oracle", "--control",
        // 30.9c: the Wave-C ablation switches. Absent, every run takes the shipped-default path,
        // which is what every sealed measurement so far was taken under.
        "--working-memory", "--arithmetic-memory", "--rescue-short-owner-results",
        "--fact-weighted-budget",
        // Escalation instrument. The verb hard-coded Identifiers, so AnswerContext[].Content came
        // back null on every item and "was the needed VALUE rendered" could not be asked of any
        // artifact -- only "was its SESSION covered", which is a different and weaker question. The
        // Bitemporal misses turned on exactly that distinction.
        "--evidence-detail",
        // 30.9c ON arm for Bitemporal — see PREREG-BITEMPORAL-ON-2026-08-23.md.
        "--supersede-replaced-facts",
        // 30.9d. Renders the chains --supersede-replaced-facts writes. Only informative together.
        "--resolve-supersessions",
        // C-D finding (2026-09-05). The retrieval levers built for aggregation and multi-hop
        // recall. `ExpandFactsByPredicate`/`ResolveQueryRelations` were set ONLY by the LongMemEval
        // verb and `RecallFanOutOptions.Enabled` by nothing at all, so every TypedMemEval number in
        // this project was taken with the composition machinery hard off and no way to turn it on.
        "--expand-facts", "--resolve-query-relations", "--recall-fan-out",
        // W2. The read side of derived memory. `--arithmetic-memory` writes counts and sums and
        // NOTHING at recall read them, so they diluted the pool: 30% -> 14%. This budgets them.
        "--max-derived-facts",
        // FIRING (2026-09-15). `RecallOptions.ProspectiveFiring` is public, consumed by the
        // assembler and covered by three unit-test classes -- and the harness's single RecallOptions
        // construction never set it, nor ValidTime (default Ignore). The assembler gates firing on
        // BOTH, so every prospective number here was taken with the feature dark twice over. Two
        // flags, because an ablation that moved both could attribute a difference to neither.
        "--current-valid-time", "--prospective-firing",
        // W-E1 (2026-09-15). SEVENTH reachable-but-never-fed lever: ExtractionOptions
        // .LinkFactsToEntities is public and unit-tested, and no harness could set it -- so every
        // store probe this project ran reports `0 entity(ies)` on every line, across every vertical.
        "--link-fact-entities",
        // WAVE E-1 FOLLOW-UP (2026-09-16). The READ side of the identity edge. `NodeDistanceReranker`
        // traverses [:RELATED_TO|ABOUT*..4] and MemoryOptions.NodeDistanceReranking gates it -- set by
        // the MCP host's env var and by nothing under this verb, so no benchmark run in this
        // project's history has had structural re-ranking on. E-1 wrote the first 739 ABOUT edges;
        // the consumer that traverses them has still never been switched on.
        "--node-distance-rerank",
        // E-1 (2026-09-19), and the ELEVENTH reachable-but-never-fed lever. The `aliases` field is
        // REQUIRED by the extraction schema and plumbed end to end -- ExtractedEntity.Aliases ->
        // Entity.Aliases -> GetByNameAsync(includeAliases) -- but the multi-session prompt's only
        // example of it is `"aliases":[]`, so nothing ever told the model to fill it.
        "--capture-identity-aliases",
        // The READ side of the alias, and the hop the corpus actually needs: similarity cannot cross
        // "the new flat" -> "the place on Ferrow Row" at all, because there is no similarity to find.
        "--expand-by-identity",
        // THE THIRTEENTH reachable-but-never-fed lever, and the one that explains bitemporal's
        // permanent off-state. `usePredicateVocabulary` exists on the profile, defaults FALSE, and
        // this verb could not set it -- so every TypedMemEval run ever made extracted free-form
        // predicates. Write-time supersession refuses any predicate outside the six the vocabulary
        // declares single-valued, so `:SUPERSEDED_BY` could never be written, and the vertical whose
        // whole subject is supersession has been measuring its own off-state by construction.
        "--predicate-vocabulary",
        // THE NINTH (2026-09-16), and the PRECONDITION for the other two. `LlmExtractionOptions
        // .TemporalValidity` defaults to Ignore and this verb never set it, so NO fact in any run
        // this project has made carries valid_from -- probed live: 22 facts, 0 with valid_from.
        // Firing requires `valid_from IS NOT NULL`, and ValidTime=Current filters on
        // `(valid_from IS NULL OR ...)` which NULL satisfies. So both were no-ops by construction.
        "--temporal-validity",
        // 40.65/40.66. The bitemporal option under test, and the clocks that let a run see it: each session stamped at
        // its own date by a replayed clock, and each question recalled at the time it names (valid) and, for a belief
        // question, at the corpus's as-of instant (transaction). A preset applies a product configuration, as the
        // LongMemEval verb's --preset does.
        "--bitemporal-changes", "--bitemporal-clocks", "--preset",
        // The judge's output ceiling. AgentEval's default (1500) is the value its calibration was measured at; a
        // reasoning judge (GLM-5.3 on the Bitdeer lineage, which records 4096) can run out at 1500 and return no
        // verdict, which is spend with no measurement. Stamped per run by AgentEval's provenance.
        "--judge-max-output-tokens",
        // Stage 1 of the three-stage run protocol. Spends nothing.
        "--dry-run",
    ];

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            var options = Parse(args);

            // STAGE 1 runs BEFORE any client, container or credential read. It sat after the profile
            // started in its first version, which booted Neo4j for a check that is supposed to cost
            // nothing -- a dry run that spends anything is not the thing the protocol asked for.
            if (options.DryRun) return DryRun(options);

            var model = HarnessClients.Create();
            // THE RUN IDENTITY, not a deployment name. PR #224 stamped the model and the
            // backend build but not the HOST; the same model id on two providers is not the
            // same measurement, and without this the two artifacts are indistinguishable.
            var deployment = model.AnswerIdentity;
            using var answerChatClient = new LongMemEvalChatCallMeter(
                model.CreateAnswerClient());
            using var judgeChatClient = new LongMemEvalChatCallMeter(
                model.CreateJudgeClient());

            // The oracle arm reads projected gold directly: no memory store, no embeddings, no
            // container. Everything below the profile exists only for the memory arm.
            LongMemEvalMemoryProfile? profile = null;
            LongMemEvalChatCallMeter? extractionChatClient = null;
            string? extractionDeployment = null;

            // Listens for the repositories' own vector-yield telemetry so the run can say, from its own
            // artifact, whether owner starvation happened during it. Null on the oracle arm because
            // that arm issues no vector search at all -- and null there means NOT MEASURED, which is a
            // different statement from a zeroed block claiming no starvation was seen.
            using LongMemEvalVectorYieldListener? vectorYield =
                options.Oracle ? null : new LongMemEvalVectorYieldListener();
            try
            {
                if (!options.Oracle)
                {
                    extractionDeployment =
                        model.Settings.EffectiveExtractionModel;
                    extractionChatClient = new LongMemEvalChatCallMeter(
                        new ProviderCompatibleExtractionChatClient(
                            model.CreateExtractionClient()));
                    var embeddingGenerator = model.CreateEmbeddings();
                    var embeddingDimensions = await LongMemEvalRuntime
                        .ProbeEmbeddingDimensionsAsync(embeddingGenerator, model.Settings.EmbeddingDimensions)
                        .ConfigureAwait(false);
                    profile = await LongMemEvalMemoryProfile
                        .StartAsync(
                            embeddingGenerator,
                            extractionChatClient,
                            LongMemEvalMemoryMode.Structured,
                            extractionDeployment,
                            embeddingDimensions,
                            Console.Out,
                            CancellationToken.None,
                            phase30: options.Phase30,
                            rescueShortOwnerResults: options.RescueShortOwnerResults,
                            supersedeReplacedFacts: options.SupersedeReplacedFacts,
                            linkFactsToEntities: options.LinkFactsToEntities,
                            nodeDistanceReranking: options.NodeDistanceReranking,
                            temporalValidity: options.TemporalValidity,
                            captureIdentityAliases: options.CaptureIdentityAliases,
                            usePredicateVocabulary: options.UsePredicateVocabulary,
                            resolveSupersessions: options.ResolveSupersessions,
                            recallFanOut: options.RecallFanOut,
                            preset: options.Preset,
                            bitemporalChanges: options.BitemporalChanges,
                            clock: options.BitemporalClocks ? new ReplayClock() : null)
                        .ConfigureAwait(false);
                }

                var assembledResults = new List<ExternalBenchmarkResult>();
                foreach (var vertical in options.Verticals)
                {
                    assembledResults.AddRange(await RunVerticalAsync(
                            vertical, options, answerChatClient, judgeChatClient, deployment, profile,
                            vectorYield,
                            TypedMemEvalProviderBuilds.StartVertical(
                                answerChatClient, judgeChatClient, extractionChatClient))
                        .ConfigureAwait(false));
                }

                // The double-count guard runs over everything this invocation assembled: the
                // twelve tg probe questions carried into Prospective make any cross-corpus total
                // a double count, and the detector is upstream's, not a local id comparison.
                WarnOnSeedOverlap(assembledResults, Console.Out);
            }
            finally
            {
                if (profile is not null)
                    await profile.DisposeAsync().ConfigureAwait(false);
                extractionChatClient?.Dispose();
            }

            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"typedmemeval: {exception.Message}");
            return 1;
        }
    }

    private static async Task<IReadOnlyList<ExternalBenchmarkResult>> RunVerticalAsync(
        TypedMemEvalVertical vertical,
        TypedMemEvalRunOptions options,
        IChatClient answerChatClient,
        IChatClient judgeChatClient,
        string deployment,
        LongMemEvalMemoryProfile? profile,
        LongMemEvalVectorYieldListener? vectorYield,
        // Scoped to THIS vertical: the meters are created once and reused across an `all`
        // invocation, so reading their totals here would report builds earlier verticals saw.
        TypedMemEvalProviderBuilds providerBuilds)
    {
        var descriptor = TypedMemEvalVerticals.For(vertical);

        // STAGE 1 of the three-stage run protocol: prove the corpus loads, the selection is what the
        // seed says it is, and the arm is what was asked for -- before a single paid call. Built into
        // the verb rather than kept as a side-script, because a side-script proves things about the
        // side-script and not about the path the real run takes.
        var results = new List<ExternalBenchmarkResult>(options.Runs);
        for (var runIndex = 1; runIndex <= options.Runs; runIndex++)
        {
            var facade = BuildFacade(options);
            var runner = new TypedMemEvalRunner(judgeChatClient);
            var startedUtc = DateTimeOffset.UtcNow;
            Console.WriteLine(
                $"typedmemeval: {descriptor.DisplayName} run {runIndex}/{options.Runs} — " +
                $"{(options.Oracle ? "oracle (GoldOnly)" : "structured memory arm")}" +
                $"{(options.Control ? ", control arm (TimestampsAndText)" : string.Empty)}, " +
                $"seed {options.RandomSeed?.ToString(CultureInfo.InvariantCulture) ?? "unseeded"}, " +
                $"max questions {options.MaxQuestions?.ToString(CultureInfo.InvariantCulture) ?? "all"}.");

            // Per-run, unlike the vector-yield listener above: this summary is written into ONE
            // artifact's sidecar and must describe that run alone. Null on the oracle arm, which
            // assembles no memory context to project -- "not measured", not "measured zero".
            LongMemEvalSupersessionRenderProbe? renderProbe = null;
            if (!options.Oracle) renderProbe = new LongMemEvalSupersessionRenderProbe();

            // Value-grained retrieval reading, recorded beside the run it describes. Separates
            // "retrieval never had the value" from "retrieval had it and the answer still missed" --
            // the distinction the session-grained metric registered in row 56 could not resolve.
            var goldValueProbe = new LongMemEvalGoldValueCoverageProbe();

            ExternalBenchmarkResult result;
            if (options.Oracle)
            {
                result = await runner
                    .RunOracleAsync(
                        answerChatClient, vertical, facade, LongMemEvalOracleOptions.GoldOnly)
                    .ConfigureAwait(false);
            }
            else
            {
                // Fresh adapter and fresh evidence index per run: Resolve consumes its entries, and
                // a distinct runId keeps every run's owners and sessions isolated in the shared
                // store. The container itself is reused — isolation is by scope, not by teardown.
                var runId =
                    $"typedmemeval-{descriptor.Slug}{(options.Control ? "-control" : string.Empty)}" +
                    $"-run{runIndex}-{startedUtc:yyyyMMddTHHmmssZ}";
                var adapter = new AgentMemoryLongMemEvalAdapter(
                    profile!.Services.GetRequiredService<IMemoryService>(),
                    answerChatClient,
                    runId,
                    new LongMemEvalAdapterOptions
                    {
                        MaxRelevantMessages = DefaultMaxRelevant,
                        FactWeightedBudget = options.FactWeightedBudget,
                        // The levers this verb never fed. Defaults stay false, so an unflagged run
                        // is byte-identical to every sealed measurement before it.
                        ExpandFactsByPredicate = options.ExpandFactsByPredicate,
                        ExpandFactsByIdentity = options.ExpandFactsByIdentity,
                        ResolveQueryRelations = options.ResolveQueryRelations,
                        MaxDerivedFacts = options.MaxDerivedFacts,
                        CurrentValidTimeOnly = options.CurrentValidTimeOnly,
                        ProspectiveFiring = options.ProspectiveFiring,
                        MemoryMode = LongMemEvalMemoryMode.Structured,
                        MinSimilarityScore = 0,
                        ModelId = deployment,
                        EvidenceIndex = LongMemEvalEvidenceIndex.CreateTypedMemEval(vertical, facade),
                        EvidenceDetail = options.EvidenceDetail,
                        SupersessionRenderProbe = renderProbe,
                        GoldValueProbe = goldValueProbe,
                        RequireGraphReadBack = true,
                        GraphProbe = new Neo4jLongMemEvalGraphProbe(
                            profile.Services.GetRequiredService<global::Neo4j.Driver.IDriver>()),
                        ExtractionProgress = (completed, total) => Console.WriteLine(
                            $"typedmemeval: extraction units {completed}/{total}."),
                        // 40.66. Null unless --bitemporal-clocks: the profile then registered a ReplayClock.
                        ReplayClock = profile.Services.GetService<TimeProvider>() as ReplayClock,
                        AskedClocks = options.BitemporalClocks ? TypedMemEvalClocks.Read(vertical) : null,
                    });
                result = await runner.RunAsync(adapter, vertical, facade).ConfigureAwait(false);
            }

            // Read BEFORE Persist and before teardown: the container is reaped when the run ends, so
            // a store fact not captured here can never be recovered. This is the store-state gate as
            // a COUNT rather than the facts-per-question inference it replaces -- that inference
            // certified an off-state arm as verified-ON, which is the failure the gate existed to
            // prevent occurring inside the gate itself.
            LongMemEvalSupersessionStore? supersessionStore = null;
            LongMemEvalFactObjectShape? objectShape = null;
            LongMemEvalSubjectAmbiguity? subjectAmbiguity = null;
            LongMemEvalPredicateDensity? predicateDensity = null;
            LongMemEvalIdentityStore? identityStore = null;
            if (profile is not null && !options.Oracle)
            {
                try
                {
                    var storeProbe = new Neo4jLongMemEvalGraphProbe(
                        profile.Services.GetRequiredService<global::Neo4j.Driver.IDriver>());
                    supersessionStore = await storeProbe
                        .ReadSupersessionStoreAsync(CancellationToken.None).ConfigureAwait(false);
                    objectShape = await storeProbe
                        .ReadFactObjectShapeAsync(CancellationToken.None).ConfigureAwait(false);
                    subjectAmbiguity = await storeProbe
                        .ReadSubjectAmbiguityAsync(CancellationToken.None).ConfigureAwait(false);
                    predicateDensity = await storeProbe
                        .ReadPredicateDensityAsync(CancellationToken.None).ConfigureAwait(false);
                    identityStore = await storeProbe
                        .ReadIdentityStoreAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Diagnostic only: it must never cost a completed run. Null reads as NOT
                    // MEASURED, which is the honest value and is distinct from a measured zero.
                    Console.WriteLine($"typedmemeval: supersession store probe failed — {ex.Message}");
                }
            }

            var renderSummary = renderProbe is null
                ? null
                : LongMemEvalSupersessionRenderSummary.From(renderProbe.Samples);
            var destination = Persist(
                result, descriptor, options, runIndex, startedUtc,
                vectorYield is null ? null : LongMemEvalVectorYieldSummary.From(vectorYield.Samples),
                renderSummary, supersessionStore, identityStore,
                providerBuilds.Snapshot());
            PrintReachableCeiling(descriptor, result);
            TypedMemEvalRetrieverSensitivity.Print(descriptor);
            TypedMemEvalFloorReport.Print(result, options.Arm.FileToken());
            PrintPredicateDensity(predicateDensity);
            PrintExpansionYield(options, result);
            PrintGoldValueCoverage(goldValueProbe, probeRan: !options.Oracle);
            PrintIdentityStore(options, identityStore);
            PrintSupersessionStore(supersessionStore);
            PrintObjectShape(objectShape);
            PrintSubjectAmbiguity(subjectAmbiguity);
            PrintRenderState(options, renderSummary);
            PrintRun(result, destination);
            results.Add(result);
        }

        if (results.Count > 1)
            PrintBand(TypedMemEvalRunSet.Summarize(results));

        return results;
    }

    /// <summary>Internal so the caller-feeds guard can assert the real assignment, not a proxy.</summary>
    internal static TypedMemEvalOptions BuildFacade(TypedMemEvalRunOptions options) => new()
    {
        MaxQuestions = options.MaxQuestions,
        RandomSeed = options.RandomSeed,
        AnswerSeed = options.AnswerSeed,
        // Null takes the vertical's own required grounding — the probe arm. The control arm is the
        // family's published pairing: same corpus, same hash, dates re-added to the text, and the
        // run labelled so it can never be banded with the probe by accident.
        TemporalGrounding = options.Control ? TemporalGroundingMode.TimestampsAndText : null,
        ControlArm = options.Control,
        // These two were NEVER SET, and `--evidence-detail` therefore only did half its job on this
        // verb: it reached the adapter (which builds our own evidence view) and left the RUNNER's
        // capture mode on its default, even though TypedMemEvalOptionMapping reads it and passes it
        // straight through. A flag that configures one of two consumers is the same reachable-but-not-
        // fed shape this project has now found on four codepaths.
        EvidenceCaptureMode = LongMemEvalBenchmarkProtocol.CaptureModeFor(options.EvidenceDetail),
        EvidenceTopK = DefaultMaxRelevant,
        JudgeMaxOutputTokens = options.JudgeMaxOutputTokens ?? new TypedMemEvalOptions().JudgeMaxOutputTokens,
    };

    /// <summary>
    /// Writes the runner's own result JSON under <c>artifacts/evaluation/</c>, named by vertical,
    /// arm, seed, run index, and UTC stamp — everything needed to pair files into a band later.
    /// </summary>
    private static string Persist(
        ExternalBenchmarkResult result,
        TypedMemEvalVerticalDescriptor descriptor,
        TypedMemEvalRunOptions options,
        int runIndex,
        DateTimeOffset startedUtc,
        LongMemEvalVectorYieldSummary? vectorYield,
        LongMemEvalSupersessionRenderSummary? renderSummary,
        LongMemEvalSupersessionStore? supersessionStore,
        LongMemEvalIdentityStore? identityStore,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? providerBuilds)
    {
        // The arm is stamped into the FILENAME, not into the report body. The serialized type is
        // AgentEval's ExternalBenchmarkResult and its Options is their fixed record with no extension
        // point, so adding a field is not available; rewrapping the JSON would break every existing
        // reader of these artifacts. The filename and a sidecar are the two places that can carry it
        // without touching a byte of the shape anyone already parses.
        var arm = options.Arm;
        var name =
            $"typedmemeval-{descriptor.Slug}" +
            (options.Control ? "-control" : string.Empty) +
            (options.Oracle ? "-oracle" : string.Empty) +
            $"-seed{options.RandomSeed?.ToString(CultureInfo.InvariantCulture) ?? "unseeded"}" +
            $"-arm{arm.FileToken()}" +
            $"-run{runIndex}" +
            $"-{startedUtc:yyyyMMddTHHmmssZ}.json";
        var destination = Path.GetFullPath(Path.Combine("artifacts", "evaluation", name));
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.WriteAllText(
            destination,
            JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }) +
            Environment.NewLine);

        WriteProvenance(
            destination, arm, descriptor, options, runIndex, startedUtc, vectorYield, renderSummary,
            supersessionStore, identityStore, providerBuilds);
        return destination;
    }

    /// <summary>
    /// Writes the arm's provenance beside the report, as <c>&lt;report&gt;.provenance.json</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The filename names the arm; this says what the arm MEANT, plus the commit it ran on. A token
    /// like <c>armfactwt</c> is only useful while someone remembers what that lever did, and the
    /// commit is what makes a six-month-old number re-derivable at all.
    /// </para>
    /// <para>
    /// <b>No environment is captured, deliberately.</b> This harness reads an endpoint, an API key and
    /// deployment names out of the environment, and a provenance file that swept those up would put
    /// credentials in a directory whose whole purpose is being shared and committed. Only the parsed
    /// options are recorded, which cannot contain a secret because no secret is ever a CLI argument.
    /// </para>
    /// </remarks>
    private static void WriteProvenance(
        string reportPath,
        TypedMemEvalArm arm,
        TypedMemEvalVerticalDescriptor descriptor,
        TypedMemEvalRunOptions options,
        int runIndex,
        DateTimeOffset startedUtc,
        LongMemEvalVectorYieldSummary? vectorYield,
        LongMemEvalSupersessionRenderSummary? renderSummary,
        LongMemEvalSupersessionStore? supersessionStore,
        LongMemEvalIdentityStore? identityStore,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? providerBuilds)
    {
        // Built before the object rather than inline: an anonymous type inside a conditional has no
        // natural type to infer, so `condition ? null : new { ... }` does not compile. Hoisting it
        // also keeps the null case explicit, which is the meaning that matters here.
        object? yieldBlock = null;
        if (vectorYield is not null)
        {
            yieldBlock = new
            {
                searches = vectorYield.Searches,
                ownerScopedSearches = vectorYield.OwnerScopedSearches,
                starvedSearches = vectorYield.StarvedSearches,
                escalatedSearches = vectorYield.EscalatedSearches,
                meanReturned = vectorYield.MeanReturned,
                meanFillRatio = vectorYield.MeanFillRatio,
                meanYieldRatio = vectorYield.MeanYieldRatio,
                totalReturned = vectorYield.TotalReturned,
            };
        }

        object? renderBlock = null;
        if (renderSummary is not null)
        {
            renderBlock = new
            {
                promptsInspected = renderSummary.PromptsInspected,
                promptsWithAnnotation = renderSummary.PromptsWithAnnotation,
                promptsWithNoteInPrompt = renderSummary.PromptsWithNoteInPrompt,
                notesAnnotated = renderSummary.NotesAnnotated,
                notesInPrompt = renderSummary.NotesInPrompt,
                sample = renderSummary.Sample,
                renderConfirmed = renderSummary.RenderConfirmed,
            };
        }

        // THE BACKEND BUILD THE ANSWERS CAME FROM. `ProviderBuildId`'s own remarks call this "the only
        // thing that can tell a reader two runs were never comparable" -- and until now this verb
        // wrote it nowhere, so every number it produced was silent about which model made it. That
        // was harmless while the deployment never changed. It is not a name and not a secret: it is
        // the provider's `system_fingerprint`, which identifies a backend build rather than an
        // endpoint or an account.
        var providerBuildBlock = providerBuilds;

        object? storeBlock = null;
        if (supersessionStore is not null)
        {
            storeBlock = new
            {
                supersededByEdges = supersessionStore.SupersededByEdges,
                aliasedEntities = identityStore?.AliasedEntities,
                aboutEdges = identityStore?.AboutEdges,
                facts = supersessionStore.Facts,
                invalidatedFacts = supersessionStore.InvalidatedFacts,
                topPredicates = supersessionStore.TopPredicates
                    .Select(p => new { predicate = p.Predicate, count = p.Count }).ToArray(),
            };
        }

        var provenance = new
        {
            schema = "typedmemeval-provenance/1",
            report = Path.GetFileName(reportPath),
            vertical = descriptor.Slug,
            startedUtc = startedUtc.ToString("O", CultureInfo.InvariantCulture),
            run = runIndex,
            providerBuilds = providerBuildBlock,
            arm = new
            {
                token = arm.FileToken(),
                describe = arm.Describe(),
                isDefault = arm.IsDefault,
                workingMemory = arm.Phase30.WorkingMemory,
                arithmeticMemory = arm.Phase30.ArithmeticMemory,
                rescueShortOwnerResults = arm.RescueShortOwnerResults,
                supersedeReplacedFacts = arm.SupersedeReplacedFacts,
                linkFactsToEntities = arm.LinkFactsToEntities,
                nodeDistanceReranking = arm.NodeDistanceReranking,
                temporalValidity = arm.TemporalValidity,
                captureIdentityAliases = arm.CaptureIdentityAliases,
                usePredicateVocabulary = arm.UsePredicateVocabulary,
                expandFactsByIdentity = arm.ExpandFactsByIdentity,
                resolveSupersessions = arm.ResolveSupersessions,
                factWeightedBudget = arm.FactWeightedBudget,
                schemaExtensions = arm.Phase30.Extensions,
            },
            sampling = new
            {
                maxQuestions = options.MaxQuestions,
                randomSeed = options.RandomSeed,
                answerSeed = options.AnswerSeed,
                runs = options.Runs,
                oracle = options.Oracle,
                control = options.Control,
            },
            // The BINARY's commit -- what produced the numbers. Null when unstamped, never guessed.
            commit = BuildCommitSha,
            // The working tree at process start. Present so a reader can SEE when the two differ,
            // which means the run used a binary that does not match the checkout. On the 2026-09-15
            // band they differed between members of one band sharing one binary.
            workingTreeHeadAtStart = StartupGitSha,
            // Recorded gap, closed here rather than in the report: a run could not confirm from its
            // own artifact whether owner starvation occurred during it, which is what forced the
            // LongMemEval runs to stand in as evidence for a TypedMemEval claim. It lives in the
            // sidecar for the same reason the arm token does -- AgentEval's result type is fixed and
            // rewrapping the JSON would break every existing reader.
            //
            // NULL means NOT MEASURED, and that distinction is the point: a zeroed block would read
            // as "no starvation observed", which is a claim this listener never made.
            vectorYield = yieldBlock,
            // 30.9d render-state gate. `renderConfirmed` is the ONLY affirmative form, and it needs a
            // retained sample rather than a nonzero counter so the claim can be eyeballed. A null
            // block means the probe never ran, which the prereg reads as a FAILURE, not a pass:
            // scores from an unconfirmed arm may not be read, because a dark renderer is exactly the
            // defect this arm exists to rule out.
            supersessionRender = renderBlock,
            // The store-state gate, as a count. `supersededByEdges: 0` means write-time supersession
            // never ran and the arm measured an off-state whatever its flags say; `topPredicates`
            // explains why, since supersession is refused for any predicate outside the six the
            // relation vocabulary declares single-valued.
            supersessionStore = storeBlock,
        };

        File.WriteAllText(
            Path.ChangeExtension(reportPath, null) + ".provenance.json",
            JsonSerializer.Serialize(provenance, new JsonSerializerOptions { WriteIndented = true }) +
            Environment.NewLine);
    }

    /// <summary>
    /// The commit HEAD pointed at when this process started — captured ONCE, not per artifact.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Read at write time this was wrong, and measurably so.</b> Provenance is written when a run
    /// ENDS, and these runs last four to six hours; a banded <c>--runs 3</c> invocation writes three
    /// artifacts over half a day. Anything committed meanwhile moved HEAD, so the field recorded "the
    /// commit that existed when the run finished" — which for a long run is a commit whose binary
    /// never executed.
    /// </para>
    /// <para>
    /// Caught on a live run: the temporal band launched at <c>f520c7c</c> and two commits landed while
    /// it was ingesting, so its artifacts would have claimed code that was not in them. A static
    /// initialiser runs before the first run starts, which is the earliest moment this can be true.
    /// </para>
    /// <para>
    /// It is still a claim about the WORKING TREE rather than about the binary — a build from a dirty
    /// tree records a clean sha. Narrowing that needs a build-stamped assembly attribute, which is a
    /// larger change; this closes the failure that actually occurred.
    /// </para>
    /// </remarks>
    private static readonly string? StartupGitSha = ReadGitSha();

    /// <summary>
    /// The commit this ASSEMBLY was built from, or null when the build did not stamp one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Read from the assembly's own <c>AssemblyInformationalVersion</c>, which the SDK suffixes with
    /// <c>+&lt;SourceRevisionId&gt;</c>. This is the only value that answers "what produced these
    /// numbers"; <see cref="StartupGitSha"/> answers "what was checked out when it ran", and those
    /// are different questions that a long run makes visibly different.
    /// </para>
    /// <para>
    /// <b>Null rather than a fallback to the working tree.</b> Falling back would restore exactly the
    /// misleading value this replaces, and it would do so silently — a provenance field that is
    /// sometimes the binary and sometimes the checkout is worse than one that is sometimes absent.
    /// </para>
    /// </remarks>
    private static readonly string? BuildCommitSha = ReadBuildCommitSha();

    private static string? ReadBuildCommitSha()
    {
        var informational = typeof(TypedMemEvalProgram).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (informational is null) return null;

        var plus = informational.IndexOf('+', StringComparison.Ordinal);
        if (plus < 0 || plus == informational.Length - 1) return null;

        var sha = informational[(plus + 1)..].Trim();
        // A 40-character hex sha or nothing: the suffix is free-form and a build could put anything
        // there, and a provenance field that accepts anything is not a provenance field.
        return sha.Length == 40 && sha.All(Uri.IsHexDigit) ? sha : null;
    }

    /// <summary>The commit this ran on, or null when it cannot be determined.</summary>
    /// <remarks>
    /// Null rather than a guess. "unknown" written into a provenance field reads as a value and would
    /// let a run claim a commit it never had; a missing field reads as missing.
    /// </remarks>
    private static string? ReadGitSha()
    {
        try
        {
            var head = Path.Combine(".git", "HEAD");
            if (!File.Exists(head)) return null;

            var contents = File.ReadAllText(head).Trim();
            if (!contents.StartsWith("ref:", StringComparison.Ordinal)) return contents;

            var refPath = Path.Combine(".git", contents[4..].Trim().Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(refPath) ? File.ReadAllText(refPath).Trim() : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Stage 1 of the three-stage run protocol: prove the corpus, spend nothing.</summary>
    /// <remarks>
    /// Uses <c>TypedMemEvalCorpus.Load</c> through the same option mapping the real run uses, so it
    /// proves the corpus the run will actually read rather than a simulation of it — and it runs
    /// before any client or container exists, so "nothing spent" includes time.
    /// </remarks>
    private static int DryRun(TypedMemEvalRunOptions options)
    {
        foreach (var vertical in options.Verticals)
        {
            var descriptor = TypedMemEvalVerticals.For(vertical);
            var mapped = TypedMemEvalOptionMapping.ToExternalOptions(BuildFacade(options), descriptor);
            var entries = TypedMemEvalCorpus.Load(vertical, mapped);

            Console.WriteLine(
                $"typedmemeval: DRY RUN — {descriptor.DisplayName}, arm {options.Arm.FileToken()}, " +
                $"seed {options.RandomSeed?.ToString(CultureInfo.InvariantCulture) ?? "unseeded"}, " +
                $"{entries.Count} question(s) selected.");

            // Containment precondition: an empty selection cannot measure anything, and a window
            // holding none of the phenomenon has already cost this project a paid run.
            if (entries.Count == 0)
            {
                Console.Error.WriteLine(
                    $"typedmemeval: ABORT — {descriptor.Slug} selects NO questions under this seed " +
                    "and cap, so the run would measure nothing. Fix the selection before spending.");
                return 2;
            }

            foreach (var group in entries
                .GroupBy(entry => entry.QuestionType ?? "(none)")
                .OrderByDescending(group => group.Count()))
            {
                Console.WriteLine($"typedmemeval:   shape {group.Key}: {group.Count()}");
            }

            Console.WriteLine($"typedmemeval:   e.g. \"{Truncate(entries[0].Question)}\"");

            // 40.66. Proves the clocks before anything is spent: one question of each clock, with the instants the run
            // will recall it at. A belief question recalled at today's date would measure nothing.
            if (options.BitemporalClocks)
            {
                var asked = TypedMemEvalClocks.Read(vertical);
                foreach (var entry in entries.Where(e => asked.ContainsKey(e.QuestionId))
                             .GroupBy(e => asked[e.QuestionId].Clock ?? "none").Select(g => g.First()))
                {
                    var date = entry.QuestionDate is { } d ? TypedMemEvalClocks.ParseDate(d) : DateTimeOffset.MinValue;
                    var (valid, system) = TypedMemEvalClocks.Resolve(entry.Question, date, asked[entry.QuestionId]);
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"typedmemeval:   clock {asked[entry.QuestionId].Clock ?? "none"}: \"{Truncate(entry.Question)}\" asked {date:yyyy-MM-dd} -> valid {valid:yyyy-MM-dd}, believed {system:yyyy-MM-dd HH:mm}"));
                }
            }
        }

        Console.WriteLine("typedmemeval: DRY RUN COMPLETE — nothing spent.");
        return 0;
    }

    private static string Truncate(string value) =>
        value.Length <= 100 ? value : value[..100] + "…";

    /// <summary>
    /// Reports the score against the corpus's own REACHABLE ceiling, not against 1.0.
    /// </summary>
    /// <remarks>
    /// AgentEval ships <c>ceiling.by_g</c> and <c>structure.g_distribution</c> in every corpus's
    /// meta resource, and a question needing more gold sessions than <c>k_ref</c> cannot be fully
    /// answered from <c>k_ref</c>. Conjunction caps 13 of 65 questions, for a corpus ceiling of
    /// 0.947 — so a perfect engine cannot score 100%, and a scoreboard read against 1.0 overstates
    /// every gap it exists to rank. The numbers are read from the package the run loaded, never
    /// hardcoded, so a redrawn corpus brings its own ceiling.
    /// </remarks>
    private static void PrintReachableCeiling(
        TypedMemEvalVerticalDescriptor descriptor, ExternalBenchmarkResult result)
    {
        if (TypedMemEvalReachableCeiling.For(descriptor.Slug) is not { } ceiling)
        {
            Console.WriteLine(
                "typedmemeval: reachable ceiling — NOT DECLARED by this corpus (scores read against "
                + "1.0, which may overstate the gap).");
            return;
        }

        var header = string.Create(
            CultureInfo.InvariantCulture,
            $"typedmemeval: reachable ceiling — {ceiling.Fraction:P1} "
            + $"({ceiling.ReachableQuestions:F2} of {ceiling.Questions} questions reachable at "
            + $"k_ref={ceiling.KRef?.ToString(CultureInfo.InvariantCulture) ?? "?"}; "
            + $"{ceiling.CappedQuestions} structurally capped).");

        // The ceiling is declared over the WHOLE corpus, so a sampled run has no share-of-reachable:
        // dividing this run's correct count by the corpus denominator would read 1/65 for a
        // one-question stage-2 probe. The ceiling itself is still worth printing -- it is a property
        // of the corpus and true whatever was sampled -- but the score line is withheld and says why.
        if (result.ScoredQuestions < ceiling.Questions)
        {
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{header} PARTIAL RUN ({result.ScoredQuestions} of {ceiling.Questions} scored) — "
                + $"no share-of-reachable is reported; the ceiling's denominator is the whole corpus."));
            return;
        }

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{header} Score {result.CorrectQuestions}/{ceiling.Questions} = "
            + $"{ceiling.ShareOfReachable(result.CorrectQuestions):P1} OF REACHABLE."));
    }

    /// <summary>
    /// Reports predicate density — whether expansion has anything to widen on this corpus.
    /// </summary>
    /// <remarks>
    /// Wave 1 learned this the expensive way: prospective and temporal cost ten hours to establish
    /// that their relations are singletons, which expansion cannot widen by construction. Density is
    /// a property of the STORE and identical in both arms, so ONE ingestion answers it — no paired
    /// ratio, and no second run.
    /// </remarks>
    private static void PrintPredicateDensity(LongMemEvalPredicateDensity? density)
    {
        if (density is not { } d || d.Predicates == 0)
        {
            Console.WriteLine("typedmemeval: predicate density — NOT MEASURED (no probe, or empty store).");
            return;
        }

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"typedmemeval: predicate density — {d.Facts} fact(s) over {d.Predicates} predicate(s), "
            + $"mean {d.MeanFactsPerPredicate:F2}, largest relation {d.LargestRelation}, "
            + $"{d.MultiFactPredicates} ({d.MultiFactShare:P0}) hold >1 fact. Expansion can only "
            + $"widen the last group — a store of singletons cannot benefit whatever the run costs."));
    }

    /// <summary>
    /// Facts per question on an expansion arm — the go/no-go that makes a five-hour run unnecessary.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Wave 1 measured five verticals and the fact ratio against the default arm separated the
    /// outcomes perfectly: arithmetic 3.8× → +16 points, procedural 5.6× → +15, conjunction 4.7× → −1
    /// (dense, but its questions need hops rather than completeness), prospective 0.96× → −2,
    /// temporal 1.04× → 0. <b>Every vertical below 1.1× was flat; every gain came from one above
    /// 3.8×.</b>
    /// </para>
    /// <para>
    /// Expansion returns a relation WHOLE, so it can only add rows where relations are DENSE — many
    /// facts under one predicate. On a corpus of singleton relations it returns exactly what
    /// similarity already had, and no amount of running changes that.
    /// </para>
    /// <para>
    /// <b>ONE QUESTION IS NOT ENOUGH, and this line was nearly shipped claiming it was.</b> Measured
    /// immediately after writing it: temporal's one-question run reports <c>10.00</c> facts against
    /// the full run's mean of <c>5.54</c> — roughly 2× off, in the direction that would have made a
    /// sparse vertical look dense. Use a small sample (<c>--max-questions 5</c> or more) before
    /// reading the ratio as a go/no-go, and treat a borderline value as "unknown" rather than "go".
    /// The instrument is worth having because it is cheap, not because one sample is reliable.
    /// </para>
    /// </remarks>
    private static void PrintExpansionYield(
        TypedMemEvalRunOptions options, ExternalBenchmarkResult result)
    {
        if (!options.ExpandFactsByPredicate) return;

        var counts = result.QuestionResults
            .Select(question => question.Evidence?.AnswerContext?
                .Count(item => item.Id?.StartsWith("fact:", StringComparison.Ordinal) == true) ?? 0)
            .ToArray();
        if (counts.Length == 0) return;

        var mean = counts.Average();
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"typedmemeval: expansion yield — {mean:F2} fact(s)/question over {counts.Length} "
            + $"question(s). Compare against the SAME vertical's default arm: below ~1.1x the "
            + $"relations are singletons and expansion cannot help. NOTE: one question is a noisy "
            + $"estimate (temporal read 10.00 at n=1 against a 5.54 full-run mean) — sample 5+ "
            + $"before treating this as a go/no-go."));
    }

    /// <summary>
    /// Reports value-grained retrieval coverage, and reports the UNMEASURED count beside it.
    /// </summary>
    /// <remarks>
    /// Questions whose gold-bearing turns carry no amount or quantity are not scored zero — they are
    /// not measurable by this rule, and folding the two together is the constant-column failure this
    /// repository has hit three times. Procedural is entirely unmeasurable here (0 of 80 golds carry
    /// a value), and the line must say so rather than print a confident 0.00.
    /// </remarks>
    private static void PrintGoldValueCoverage(
        LongMemEvalGoldValueCoverageProbe probe, bool probeRan)
    {
        // Three states, not two. An empty sample set means "ran and found nothing measurable" ONLY
        // if the probe ran at all -- on the oracle arm there is no adapter, so nothing ever calls
        // Record and the same empty list means something entirely different. Printing one message
        // for both is the constant-column failure this instrument exists to avoid, made INSIDE the
        // instrument. Found in review; the null-vs-zero discipline has to apply to the reporting
        // line too, not only to the metric.
        if (!probeRan)
        {
            Console.WriteLine(
                "typedmemeval: gold-value coverage — NOT MEASURED (no probe on this arm).");
            return;
        }

        var samples = probe.Samples;
        if (samples.Count == 0)
        {
            Console.WriteLine(
                "typedmemeval: gold-value coverage — NOT MEASURABLE on this vertical "
                + "(probe ran; no gold-bearing turn carries an amount or quantity).");
            return;
        }

        var complete = samples.Count(sample => sample.IsComplete);
        var required = samples.Sum(sample => sample.RequiredValues);
        var present = samples.Sum(sample => sample.PresentValues);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"typedmemeval: gold-value coverage — {present}/{required} value(s) reached recall; "
            + $"{complete}/{samples.Count} question(s) fully covered."));
    }

    /// <summary>Announces what supersession actually wrote, loudly when it wrote nothing.</summary>
    private static void PrintSupersessionStore(LongMemEvalSupersessionStore? store)
    {
        if (store is null) return;

        Console.WriteLine(
            $"typedmemeval: supersession store — {store.SupersededByEdges} :SUPERSEDED_BY edge(s), " +
            $"{store.InvalidatedFacts}/{store.Facts} facts invalidated.");

        if (store.SupersededByEdges > 0) return;

        Console.WriteLine(
            "typedmemeval: WARNING supersession wrote NOTHING — this arm measured an OFF-STATE " +
            "regardless of its flags. Write-time supersession is refused for any predicate outside " +
            "the six the relation vocabulary declares single-valued. Top predicates extracted: " +
            string.Join(", ", store.TopPredicates.Take(8).Select(p => $"{p.Predicate}×{p.Count}")));
    }

    /// <summary>Reports what reaches fact objects: wrong grain, or lost content.</summary>
    private static void PrintObjectShape(LongMemEvalFactObjectShape? shape)
    {
        if (shape is null) return;

        Console.WriteLine(
            $"typedmemeval: fact objects — {shape.AmountBearing} amount-bearing, " +
            $"{shape.OtherNumeric} other-numeric, {shape.NonNumeric} non-numeric of {shape.Facts}.");
        foreach (var sample in shape.AmountSamples)
            Console.WriteLine($"typedmemeval:   [amount]  {sample}");
        foreach (var sample in shape.NumericSamples)
            Console.WriteLine($"typedmemeval:   [numeric] {sample}");
        foreach (var sample in shape.NonNumericSamples)
            Console.WriteLine($"typedmemeval:   [plain]   {sample}");
    }

    /// <summary>Reports subject-predicate pairs whose value cannot be attributed.</summary>
    private static void PrintSubjectAmbiguity(LongMemEvalSubjectAmbiguity? ambiguity)
    {
        if (ambiguity is null) return;

        if (ambiguity.Pairs.Count == 0)
        {
            // Registered in advance as informative: zero means the sample-line concern was an
            // artifact of reading three rows, and the retraction is the finding.
            Console.WriteLine(
                "typedmemeval: subject ambiguity — NONE. No subject/predicate pair carries more " +
                "than one distinct object; the C1b genericity flag does not reproduce.");
            return;
        }

        Console.WriteLine($"typedmemeval: subject ambiguity — {ambiguity.Pairs.Count} pair(s):");
        foreach (var pair in ambiguity.Pairs)
        {
            Console.WriteLine(
                $"typedmemeval:   \"{pair.Subject}\" | {pair.PredicateKey} | " +
                $"{pair.Objects.Count} distinct objects | {pair.DistinctEntities} entity(ies) " +
                $"→ {string.Join(" / ", pair.Objects.Take(4))}");
        }
    }

    /// <summary>
    /// E-1. Announces what the store holds on the identity axis, loudly when the arm asked for
    /// aliases and got none.
    /// </summary>
    /// <remarks>
    /// <b>This is the line that decides whether the rest of the run means anything.</b> Identity
    /// expansion traverses only entities carrying a declared alias; with zero of them the hop is
    /// inert and the arm measures its own off-state — the exact condition arms B and C each paid
    /// ~5.7h to discover. It is printed for every arm, because a zero is the expected and correct
    /// state where aliases were not requested, and only a warning where they were.
    /// </remarks>
    private static void PrintIdentityStore(
        TypedMemEvalRunOptions options, LongMemEvalIdentityStore? store)
    {
        if (store is not { } identity) return;

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"typedmemeval: identity store — {identity.AliasedEntities} of {identity.Entities} " +
            $"entity(ies) carry an alias, {identity.AboutEdges} :ABOUT edge(s)"));

        foreach (var sample in identity.Samples)
            Console.WriteLine($"typedmemeval:   alias — {sample.Trim()}");

        if (options.CaptureIdentityAliases && identity.AliasedEntities == 0)
        {
            Console.Error.WriteLine(
                "typedmemeval: ⛔ OFF-STATE — this arm asked for identity capture and the store holds "
                + "NO aliased entity. The expansion hop traverses only aliased entities, so it "
                + "followed nothing: any score below is this feature switched off, not this feature "
                + "measured. Record it as the cannot-capture finding rather than as a result.");
        }

        if (options.ExpandFactsByIdentity && identity.AboutEdges == 0)
        {
            Console.Error.WriteLine(
                "typedmemeval: ⛔ OFF-STATE — the hop was requested and the store holds NO :ABOUT "
                + "edge, so there is nothing to traverse. --expand-by-identity needs "
                + "--link-fact-entities.");
        }
    }

    /// <summary>
    /// Announces the render-state gate at the console, loudly when it fails.
    /// </summary>
    /// <remarks>
    /// Printed only for the arm that asked for rendering. Elsewhere a zero is the correct and
    /// expected state, and a warning there would train the reader to ignore this line -- which is how
    /// a gate stops being read at all.
    /// </remarks>
    private static void PrintRenderState(
        TypedMemEvalRunOptions options, LongMemEvalSupersessionRenderSummary? renderSummary)
    {
        if (!options.ResolveSupersessions) return;

        if (renderSummary is null)
        {
            Console.WriteLine(
                "typedmemeval: WARNING render-state NOT MEASURED (--resolve-supersessions was set). " +
                "Treat this run's scores as unreadable.");
            return;
        }

        Console.WriteLine(
            $"typedmemeval: supersession render — prompts {renderSummary.PromptsWithNoteInPrompt}" +
            $"/{renderSummary.PromptsInspected} carried a chain, notes {renderSummary.NotesInPrompt}" +
            $"/{renderSummary.NotesAnnotated} reached the prompt.");

        if (renderSummary.RenderConfirmed)
        {
            Console.WriteLine($"typedmemeval: render CONFIRMED — sample {renderSummary.Sample}");
            return;
        }

        // The two failures say different things and must not be collapsed: nothing annotated means
        // the feature or its edges are dark, while annotated-but-absent means the harness's own
        // prompt builder dropped the note. Only the second is a render-surface bug.
        Console.WriteLine(renderSummary.NotesAnnotated == 0
            ? "typedmemeval: WARNING render NOT confirmed — projection annotated NOTHING. Either the " +
              "renderer is off or no :SUPERSEDED_BY edges exist. Do not read this run's scores."
            : "typedmemeval: WARNING render NOT confirmed — projection annotated " +
              $"{renderSummary.NotesAnnotated} note(s) and NONE reached the prompt. Render-surface bug.");
    }

    private static void PrintRun(ExternalBenchmarkResult result, string destination)
    {
        if (result.TypedOutcomes is { } typed)
        {
            var counts = typed.Outcomes;
            Console.WriteLine(
                $"typedmemeval: N={counts.N} correct={counts.Correct} wrong={counts.Wrong} " +
                $"abstained={counts.Abstained} missed={counts.Missed} premature={counts.Premature} " +
                $"inconclusive={counts.Inconclusive} unrun={counts.Unrun}");
            Console.WriteLine(
                $"typedmemeval: attribution observed share {typed.Attribution.ObservedShare:P0} " +
                $"(present {typed.Attribution.EvidencePresent}, absent {typed.Attribution.EvidenceAbsent}, " +
                $"unobserved {typed.Attribution.Unobserved})");
            if (typed.Coverage.MeanOverGoldBearing is { } realised)
            {
                var floor = typed.Coverage.CalibratedFloorMean;
                Console.WriteLine(
                    $"typedmemeval: realised coverage (gold-bearing mean) {realised:F3}" +
                    (floor is { } f
                        ? $" vs calibrated BM25 floor {f:F3}"
                        : string.Empty));
            }
        }

        Console.WriteLine($"typedmemeval: report {destination}");
    }

    private static void PrintBand(TypedMemEvalRunSetSummary band)
    {
        Console.WriteLine(
            $"typedmemeval: band over {band.Runs} runs of {band.Vertical} " +
            $"(corpus {band.CorpusSha256})");
        foreach (var pair in band.Outcomes.OrderBy(pair => pair.Key))
        {
            Console.WriteLine(
                $"typedmemeval:   {pair.Key,-12} {pair.Value.Minimum}..{pair.Value.Maximum} " +
                $"(mean {pair.Value.Mean.ToString("F1", CultureInfo.InvariantCulture)}, " +
                $"width {pair.Value.Width})");
        }

        Console.WriteLine(
            $"typedmemeval:   questions compared {band.QuestionsCompared}; " +
            $"questions with flips {band.QuestionsWithFlips}" +
            (band.QuestionsWithFlips > 0
                ? $" [{string.Join(", ", band.FlippedQuestionIds)}]"
                : string.Empty));
        if (band.AtMinimumRunCount)
        {
            Console.WriteLine(
                "typedmemeval:   two runs is the banding floor (three recommended); a zero-width " +
                "band here can be coincidence, so read it as weak evidence.");
        }
    }

    internal static TypedMemEvalRunOptions Parse(string[] args)
    {
        LongMemEvalArgumentValidator.Validate(args, KnownOptions);

        string? Value(string name)
        {
            var index = Array.IndexOf(args, name);
            if (index < 0) return null;
            if (index + 1 >= args.Length)
                throw new ArgumentException($"{name} requires a value.");
            return args[index + 1];
        }

        var verticals = ParseVerticals(
            Value("--typedmemeval")
            ?? throw new ArgumentException(
                "--typedmemeval requires a vertical " +
                $"({VerticalSlugs()}) or 'all'."));
        var options = new TypedMemEvalRunOptions(
            verticals,
            ParsePositive(Value("--max-questions"), "--max-questions"),
            ParseAnyInteger(Value("--random-seed"), "--random-seed"),
            ParseAnyInteger(Value("--answer-seed"), "--answer-seed"),
            ParsePositive(Value("--runs"), "--runs") ?? 1,
            Array.IndexOf(args, "--oracle") >= 0,
            Array.IndexOf(args, "--control") >= 0,
            new PhaseThirtyFeatures(
                WorkingMemory: Array.IndexOf(args, "--working-memory") >= 0,
                ArithmeticMemory: Array.IndexOf(args, "--arithmetic-memory") >= 0),
            Array.IndexOf(args, "--rescue-short-owner-results") >= 0,
            Array.IndexOf(args, "--supersede-replaced-facts") >= 0,
            ParseEvidenceDetail(Value("--evidence-detail")),
            Array.IndexOf(args, "--fact-weighted-budget") >= 0,
            Array.IndexOf(args, "--resolve-supersessions") >= 0,
            Array.IndexOf(args, "--expand-facts") >= 0,
            Array.IndexOf(args, "--resolve-query-relations") >= 0,
            Array.IndexOf(args, "--recall-fan-out") >= 0,
            ParseNonNegative(Value("--max-derived-facts"), "--max-derived-facts"),
            Array.IndexOf(args, "--dry-run") >= 0,
            Array.IndexOf(args, "--current-valid-time") >= 0,
            Array.IndexOf(args, "--prospective-firing") >= 0,
            Array.IndexOf(args, "--link-fact-entities") >= 0,
            Array.IndexOf(args, "--node-distance-rerank") >= 0,
            Array.IndexOf(args, "--temporal-validity") >= 0,
            Array.IndexOf(args, "--capture-identity-aliases") >= 0,
            Array.IndexOf(args, "--expand-by-identity") >= 0,
            Array.IndexOf(args, "--predicate-vocabulary") >= 0,
            Array.IndexOf(args, "--bitemporal-changes") >= 0,
            Array.IndexOf(args, "--bitemporal-clocks") >= 0,
            LongMemEvalPresets.Parse(Value(LongMemEvalPresets.Option)),
            ParsePositive(Value("--judge-max-output-tokens"), "--judge-max-output-tokens"));

        // Validated at parse time, before any container, client, or provider call exists: a run
        // set that cannot be banded, or a control arm with no pair to control, must stop here.
        if (options.Runs > 1 && options.RandomSeed is null)
        {
            throw new ArgumentException(
                "--runs above 1 requires --random-seed: unseeded runs draw different questions, and " +
                "TypedMemEvalRunSet.Summarize refuses to band different samples.");
        }

        // --runs ABOVE 1 SHARES ONE STORE ACROSS BAND MEMBERS, AND THAT INVALIDATES THE BAND.
        //
        // Measured 2026-09-15 on a temporal x3 attempt, stopped at run 3. All three members ingest
        // into the SAME container, so the store grows monotonically: run 1 searched 5,129 facts,
        // run 2 searched 10,324. Owner scoping keeps the results CORRECT -- each question recalls
        // under its own owner namespace and no foreign fact is ever returned -- but the indexed path
        // asks for a GLOBAL top-K and filters to the owner afterwards, so foreign rows consume the
        // budget before the filter runs. The yield collapsed with the growth:
        //
        //     run 1   150 searches   5 starved   mean returned 4.72
        //     run 2   150 searches  29 starved   mean returned 1.61
        //
        // and the scores fell with it -- 54.0% then 36.0%, against 62.0% for the same question set,
        // same seed, same judge and same corpus on an uncontaminated store. A band whose members
        // degrade monotonically measures STORE GROWTH, not run-to-run variance, which is the one
        // thing banding exists to measure.
        //
        // This refuses rather than silently banding: the fix is one process per member, which gets a
        // fresh container from Testcontainers and reproduces the uncontaminated condition exactly.
        // Making --runs itself allocate a store per member is the better repair and a larger one;
        // until it exists, the flag must not look like it works.
        if (options.Runs > 1)
        {
            throw new ArgumentException(
                $"--runs {options.Runs.ToString(CultureInfo.InvariantCulture)} is REFUSED: every " +
                "member would ingest into one shared store, and the indexed vector path takes a " +
                "global top-K before filtering to the owner -- so each member retrieves worse than " +
                "the last. Measured: mean returned 4.72 then 1.61, starved 5 then 29, scores 54.0% " +
                "then 36.0% against 62.0% uncontaminated. Run one process per band member instead " +
                "(each gets its own container), then band the artifacts.");
        }
        // AN UNSEEDED SAMPLE CANNOT BE ATTRIBUTED, SO THE MEMORY ARM REFUSES IT.
        //
        // Measured 2027-01-01 on Temporal and Prospective: the evidence index loads the corpus with
        // the same options as the runner (LongMemEvalEvidenceIndex.CreateTypedMemEval), so an
        // unseeded --max-questions sample is drawn twice, independently. The runner's question is
        // absent from the index, every question ends agent_error ("Injected LongMemEval history does
        // not match the evaluator-side evidence index"), and the run still exits 0. With a seed both
        // draws agree. The oracle arm builds no index, so it keeps the unseeded form.
        if (options.MaxQuestions is not null && options.RandomSeed is null && !options.Oracle)
        {
            throw new ArgumentException(
                "--max-questions without --random-seed is REFUSED on the memory arm: the runner and " +
                "the evidence index would each draw their own unseeded sample, so no question " +
                "resolves and every one ends agent_error while the run exits 0. Pass --random-seed.");
        }
        if (options.Control &&
            (options.Verticals.Count != 1 ||
             options.Verticals[0] != TypedMemEvalVertical.Prospective))
        {
            throw new ArgumentException(
                "--control is the Prospective pair's control arm (dates re-added to the text); " +
                "combine it with --typedmemeval prospective.");
        }

        return options;
    }

    /// <summary>Parses <c>--evidence-detail</c>, defaulting to the value this verb used to hard-code.</summary>
    /// <remarks>
    /// <c>identifiers</c> stays the default so every sealed measurement remains comparable: it is what
    /// the verb did before the flag existed. <c>content</c> is the escalation instrument -- it puts
    /// bounded evidence text in <c>AnswerContext[].Content</c>, which turns "was the needed VALUE
    /// rendered" from an inference into a measurement. It costs artifact size, so it is opt-in.
    /// </remarks>
    private static LongMemEvalEvidenceDetail ParseEvidenceDetail(string? value) => value switch
    {
        null or "" => LongMemEvalEvidenceDetail.Identifiers,
        "none" => LongMemEvalEvidenceDetail.None,
        "identifiers" => LongMemEvalEvidenceDetail.Identifiers,
        "content" => LongMemEvalEvidenceDetail.Content,
        _ => throw new ArgumentException(
            "--evidence-detail must be one of: none, identifiers, content."),
    };

    private static IReadOnlyList<TypedMemEvalVertical> ParseVerticals(string value)
    {
        if (string.Equals(value, "all", StringComparison.OrdinalIgnoreCase))
            return TypedMemEvalVerticals.All.Select(descriptor => descriptor.Vertical).ToArray();

        var descriptor = TypedMemEvalVerticals.All.FirstOrDefault(candidate =>
            string.Equals(candidate.Slug, value.Trim(), StringComparison.OrdinalIgnoreCase));
        return descriptor is null
            ? throw new ArgumentException(
                $"Unknown TypedMemEval vertical '{value}'. " +
                $"--typedmemeval must name a vertical ({VerticalSlugs()}) or 'all'.")
            : [descriptor.Vertical];
    }

    private static string VerticalSlugs() =>
        string.Join("|", TypedMemEvalVerticals.All.Select(descriptor => descriptor.Slug));

    /// <summary>
    /// Zero is a LEGAL value here — it means "exclude derived facts" — so this cannot reuse
    /// <see cref="ParsePositive"/>, whose whole job is to reject it.
    /// </summary>
    private static int? ParseNonNegative(string? value, string option)
    {
        if (value is null) return null;
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ||
            parsed < 0)
        {
            throw new ArgumentException($"{option} must be zero or a positive integer.");
        }

        return parsed;
    }

    private static int? ParsePositive(string? value, string option)
    {
        if (value is null) return null;
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ||
            parsed <= 0)
        {
            throw new ArgumentException($"{option} must be a positive integer.");
        }

        return parsed;
    }

    /// <summary>
    /// A sampling seed is not a count: zero and negative values are legal, and a value the parser
    /// cannot read must stop the run rather than fall back to "unseeded" while the operator
    /// believes otherwise.
    /// </summary>
    private static int? ParseAnyInteger(string? value, string option)
    {
        if (value is null) return null;
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : throw new ArgumentException($"{option} must be an integer.");
    }

    private static string RequiredEnvironment(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException(
                $"{name} is required; refusing to create a synthetic TypedMemEval score.");

    /// <summary>
    /// AgentEval's double-count guard, applied at the one place this verb assembles results across
    /// verticals: the twelve time-grounded probe questions were carried into
    /// TypedMemEval-Prospective, so a result set containing both corpora double-counts them in any
    /// total. <see cref="TypedMemEvalRunSet.DetectSeedOverlap"/> is the upstream authority on the
    /// corpus identifiers; this method only decides where its warning surfaces.
    /// </summary>
    /// <returns>True when the warning was printed — the tests' observable.</returns>
    internal static bool WarnOnSeedOverlap(
        IEnumerable<ExternalBenchmarkResult> results, TextWriter output)
    {
        if (TypedMemEvalRunSet.DetectSeedOverlap(results) is { } warning)
        {
            output.WriteLine($"typedmemeval: WARNING — {warning}");
            return true;
        }

        return false;
    }

    internal sealed record TypedMemEvalRunOptions(
        IReadOnlyList<TypedMemEvalVertical> Verticals,
        int? MaxQuestions,
        int? RandomSeed,
        int? AnswerSeed,
        int Runs,
        bool Oracle,
        bool Control,
        PhaseThirtyFeatures Phase30,
        // 30.9c re-measure instrument. Owner starvation reaches this eval because the harness assigns
        // one owner per question into a shared index (ScopeId("owner", _questionNumber)); stored runs
        // show owner-scoped recall returning ~48% of what it asks for. This flag is the mitigation
        // arm. It stays OFF by default here for the same reason it ships off: measurements taken
        // without it must remain comparable.
        bool RescueShortOwnerResults,
        bool SupersedeReplacedFacts,
        LongMemEvalEvidenceDetail EvidenceDetail,
        // Arm A finding (2026-08-21): the structured budget splits three ways, so an arithmetic
        // question spends two thirds of its context on entities and preferences -- kinds that cannot
        // carry a value. This reallocates the SAME total toward facts.
        bool FactWeightedBudget,
        // 30.9d. The renderer (`SupersessionProjectionFeature`) was built, gated on
        // MemoryProjectionOptions.ResolveSupersessions = false, and never set by any harness -- so
        // every scored run rendered supersession chains DARK. Appended last for the positional-safety
        // reason documented on TypedMemEvalArm.ResolveSupersessions.
        bool ResolveSupersessions,
        // C-D finding (2026-09-05): the aggregation levers. The adapter's own comments say they
        // exist "for the aggregation questions top-K structurally cannot answer" and "the
        // multi-relation case top-K structurally cannot nominate" -- precisely the shapes that
        // scored 0/15, 0/10 and 0/20 across the family. Never set by this verb until now.
        bool ExpandFactsByPredicate,
        bool ResolveQueryRelations,
        bool RecallFanOut,
        // W2. Null = pre-existing (and measured-harmful); 0 = exclude; >0 = own budget.
        int? MaxDerivedFacts,
        // Stage 1 of the three-stage protocol; spends nothing and exits before the profile starts.
        bool DryRun,
        // FIRING. Separate because the engine gates firing on both, so only a third arm
        // (valid-time on, firing off) can separate the two effects.
        bool CurrentValidTimeOnly = false,
        bool ProspectiveFiring = false,
        // W-E1. An INGESTION lever: it changes the store, so an arm carrying it is a different
        // corpus and can never be banded with one that does not.
        bool LinkFactsToEntities = false,
        // The read side of the identity edge; only informative together with LinkFactsToEntities.
        bool NodeDistanceReranking = false,
        // Ingestion lever, and the precondition for firing and for valid-time filtering alike.
        bool TemporalValidity = false,
        // E-1 INGESTION lever: it changes what extraction records, so an arm carrying it is a
        // different store and may never be banded with one that does not.
        bool CaptureIdentityAliases = false,
        // E-1 READ lever. Requires both of the above to mean anything: the hop walks :ABOUT (so it
        // needs --link-fact-entities) and only through entities carrying an alias (so it needs
        // --capture-identity-aliases). The whole intervention is all three together.
        bool ExpandFactsByIdentity = false,
        // INGESTION lever. Steers extraction towards the declared relation vocabulary instead of a
        // predicate invented per sentence -- measured at 700 facts under 421 distinct predicates.
        // It is the precondition for supersession: `CanSupersede` requires a CANONICAL single-valued
        // predicate, and a free-form one can never be recognised as replacing anything.
        bool UsePredicateVocabulary = false,
        // 40.65. An INGESTION lever: how a closing is recorded, so arms differing by it are two stores.
        bool BitemporalChanges = false,
        // 40.66. Replayed session dates as transaction time, and the two clocks each question asks on.
        bool BitemporalClocks = false,
        // A product configuration (LongMemEvalPreset); Sealed keeps every measured path.
        LongMemEvalPreset Preset = LongMemEvalPreset.Sealed,
        // Null keeps AgentEval's calibrated default; a judge setting, so not part of the memory arm.
        int? JudgeMaxOutputTokens = null)
    {
        /// <summary>
        /// Every lever this run had on, composed into one identity for the filename and the sidecar.
        /// </summary>
        /// <remarks>
        /// Derived rather than stored, so it cannot drift from the flags it describes: an arm token
        /// that disagreed with the options that produced it would be worse than no token at all.
        /// </remarks>
        internal TypedMemEvalArm Arm =>
            new(Phase30, RescueShortOwnerResults, SupersedeReplacedFacts, FactWeightedBudget,
                ResolveSupersessions, ExpandFactsByPredicate, ResolveQueryRelations, RecallFanOut,
                MaxDerivedFacts, CurrentValidTimeOnly, ProspectiveFiring, LinkFactsToEntities,
                NodeDistanceReranking, TemporalValidity, CaptureIdentityAliases,
                ExpandFactsByIdentity, UsePredicateVocabulary, BitemporalChanges, BitemporalClocks,
                LongMemEvalPresets.Token(Preset));
    }
}
