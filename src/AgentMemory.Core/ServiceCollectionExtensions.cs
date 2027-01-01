using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services;
using AgentMemory.Core.Services.Budgeting;
using AgentMemory.Core.Stubs;

namespace AgentMemory.Core;

/// <summary>
/// Extension methods for registering Core memory services with the DI container.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers all Core memory services from a fully-constructed <see cref="MemoryOptions"/>.
    /// </summary>
    /// <remarks>
    /// The <c>Action&lt;MemoryOptions&gt;</c> overload cannot configure anything.
    /// <see cref="MemoryOptions"/> is a record whose properties are all <c>init</c>-only, so a
    /// configure lambda cannot assign them — <c>options.EnableGraphRag = true</c> is a compile error,
    /// and the <c>options = options with { ... }</c> form that does compile rebinds the parameter
    /// local and is discarded the moment the lambda returns. Code written that way builds, runs, and
    /// silently keeps every default.
    /// <para>
    /// This overload takes the instance directly, which is how every working call site in this
    /// repository already builds options, and applies the same validators the other overload
    /// registers — a supplied instance is checked, not trusted.
    /// </para>
    /// <para>
    /// Added rather than changing the properties to <c>set</c>: that would alter the setter signature
    /// of a public type on a SemVer-locked surface and break binary compatibility for anyone already
    /// compiled against it. This is purely additive.
    /// </para>
    /// <para>
    /// <b>Limitation, stated rather than left to be discovered.</b> This replaces the registration of
    /// <see cref="IOptions{TOptions}"/> only. A host resolving <c>IOptionsMonitor&lt;MemoryOptions&gt;</c>
    /// or <c>IOptionsSnapshot&lt;MemoryOptions&gt;</c> would still go through the options factory and
    /// receive defaults. Nothing in this product resolves either — every consumer takes
    /// <c>IOptions&lt;MemoryOptions&gt;</c> — but a host that does would see two different values for
    /// the same options type, which is worth knowing before it happens rather than after.
    /// </para>
    /// </remarks>
    public static IServiceCollection AddAgentMemoryCore(
        this IServiceCollection services,
        MemoryOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        // Register everything the lambda overload does, including the validator chain, then take over
        // the resolution of IOptions<MemoryOptions>. An exact closed-generic registration wins over
        // the open IOptions<> one, so the supplied instance is what every consumer resolves.
        services.AddAgentMemoryCore(_ => { });
        services.AddSingleton<IOptions<MemoryOptions>>(serviceProvider =>
        {
            // The validators are the whole reason this is a factory rather than Options.Create: an
            // instance that skipped them would fail closed nowhere and misconfigure silently at the
            // first affected call, which is the exact failure the validator chain exists to prevent.
            var failures = serviceProvider
                .GetServices<IValidateOptions<MemoryOptions>>()
                .Select(validator => validator.Validate(Microsoft.Extensions.Options.Options.DefaultName, options))
                .Where(result => result.Failed)
                // Failures is only guaranteed non-null once Failed is true, which the Where above
                // establishes but the compiler cannot see.
                .SelectMany(result => result.Failures ?? [])
                .ToArray();
            if (failures.Length > 0)
            {
                throw new OptionsValidationException(
                    Microsoft.Extensions.Options.Options.DefaultName, typeof(MemoryOptions), failures);
            }

            return Microsoft.Extensions.Options.Options.Create(options);
        });

        return services;
    }

    /// <summary>
    /// Registers all Core memory services.
    /// Adapters (repositories, IEmbeddingGenerator, etc.) must be registered separately.
    /// </summary>
    public static IServiceCollection AddAgentMemoryCore(
        this IServiceCollection services,
        Action<MemoryOptions> configure)
    {
        // Configure root options
        // Stabilization fix: this tree of options previously had zero DI-time validation. A malformed
        // Isolation.Mode (e.g. an out-of-range int bound from JSON config) fell through
        // DefaultMemoryIsolationPolicy's switch to the most permissive (SingleTenant) behavior instead of
        // failing closed; numeric thresholds meant to be [0,1] or positive could silently misconfigure
        // deduplication/feedback/query-limit behavior with no error until the first affected call.
        services.AddOptions<MemoryOptions>()
            .Configure(configure)
            .Validate(
                o => Enum.IsDefined(typeof(MemoryIsolationMode), o.Isolation.Mode),
                "MemoryOptions.Isolation.Mode must be a defined MemoryIsolationMode value.")
            .Validate(
                o => o.LongTerm.MinConfidenceThreshold is >= 0 and <= 1,
                "MemoryOptions.LongTerm.MinConfidenceThreshold must be between 0 and 1.")
            .Validate(
                o => o.LongTerm.DeduplicationSimilarityThreshold is >= 0 and <= 1,
                "MemoryOptions.LongTerm.DeduplicationSimilarityThreshold must be between 0 and 1.")
            .Validate(
                o => o.LongTerm.DeduplicationConfidenceBump is >= 0 and <= 1,
                "MemoryOptions.LongTerm.DeduplicationConfidenceBump must be between 0 and 1.")
            .Validate(
                o => o.LongTerm.FeedbackConfidenceDelta is >= 0 and <= 1,
                "MemoryOptions.LongTerm.FeedbackConfidenceDelta must be between 0 and 1.")
            .Validate(
                o => o.ShortTerm.DefaultRecentMessageLimit > 0,
                "MemoryOptions.ShortTerm.DefaultRecentMessageLimit must be positive.")
            .Validate(
                o => o.ShortTerm.MaxMessagesPerQuery > 0,
                "MemoryOptions.ShortTerm.MaxMessagesPerQuery must be positive.")
            .Validate(
                o => o.ShortTerm.DefaultRecentMessageLimit <= o.ShortTerm.MaxMessagesPerQuery,
                "MemoryOptions.ShortTerm.DefaultRecentMessageLimit must not exceed MaxMessagesPerQuery.")
            .Validate(
                o => o.Reasoning.MaxTracesPerSession is null or > 0,
                "MemoryOptions.Reasoning.MaxTracesPerSession must be positive when set.")
            .Validate(
                o => o.Extraction.AutoMergeThreshold is >= 0 and <= 1,
                "MemoryOptions.Extraction.AutoMergeThreshold must be between 0 and 1.")
            .Validate(
                o => o.Extraction.SameAsThreshold is >= 0 and <= 1,
                "MemoryOptions.Extraction.SameAsThreshold must be between 0 and 1.")
            .Validate(
                o => o.Extraction.SameAsThreshold <= o.Extraction.AutoMergeThreshold,
                "MemoryOptions.Extraction.SameAsThreshold must not exceed AutoMergeThreshold.")
            .Validate(
                o => o.EmbeddingCacheCapacity >= 0,
                "MemoryOptions.EmbeddingCacheCapacity must not be negative.")
            .Validate(
                o => o.Extraction.EntityResolution.PartialNameMatchConfidence is >= 0 and <= 1,
                "MemoryOptions.Extraction.EntityResolution.PartialNameMatchConfidence must be between 0 and 1.")
            // Below SameAsThreshold a unique partial match would create a NEW entity and, being the first
            // matcher to answer, stop the chain before the semantic matcher: worse than leaving it off.
            .Validate(
                o => !o.Extraction.EntityResolution.EnablePartialNameMatch ||
                     o.Extraction.EntityResolution.PartialNameMatchConfidence >= o.Extraction.SameAsThreshold,
                "MemoryOptions.Extraction.EntityResolution.PartialNameMatchConfidence must be at least SameAsThreshold when EnablePartialNameMatch is on.")
            // At or above AutoMergeThreshold a unique partial match would MERGE "Priya" into "Priya Nair" as
            // an alias; once a second Priya is known, the exact matcher then resolves "Priya" through that
            // alias and the ambiguity check never runs: the feature's "never guess" rule would be defeated.
            .Validate(
                o => !o.Extraction.EntityResolution.EnablePartialNameMatch || !o.Extraction.EnableAutoMerge ||
                     o.Extraction.EntityResolution.PartialNameMatchConfidence < o.Extraction.AutoMergeThreshold,
                "MemoryOptions.Extraction.EntityResolution.PartialNameMatchConfidence must be below AutoMergeThreshold when EnablePartialNameMatch and EnableAutoMerge are on.")
            .Validate(
                o => o.Extraction.WithinExtractionDuplicateThreshold is > 0 and <= 1,
                "MemoryOptions.Extraction.WithinExtractionDuplicateThreshold must be in (0, 1].")
            .Validate(
                o => o.Extraction.EntityResolution.SemanticCandidateLimit > 0,
                "MemoryOptions.Extraction.EntityResolution.SemanticCandidateLimit must be positive.")
            .Validate(
                o => o.Extraction.EntityResolution.PartialNameMatchTypes is not null,
                "MemoryOptions.Extraction.EntityResolution.PartialNameMatchTypes must not be null.")
            // 30.2/30.3. Every other numeric option here is validated; these were not, and a threshold
            // outside [0,1] is the worst kind of misconfiguration for this feature -- it does not fail,
            // it silently makes the near-miss marker fire on everything or on nothing, which reads as
            // "the feature does not work" rather than "the value is wrong".
            .Validate(
                o => o.Projection.NearMissThreshold is >= 0 and <= 1,
                "MemoryOptions.Projection.NearMissThreshold must be between 0 and 1.")
            .Validate(
                o => o.Projection.TraceNearMissThreshold is >= 0 and <= 1,
                "MemoryOptions.Projection.TraceNearMissThreshold must be between 0 and 1.")
            .Validate(
                o => o.Projection.MaxSupersessionChain > 0,
                "MemoryOptions.Projection.MaxSupersessionChain must be positive.")
            .Validate(
                o => o.Projection.MaxQuoteLength > 0,
                "MemoryOptions.Projection.MaxQuoteLength must be positive.")
            .Validate(
                o => o.Projection.MaxQuotesPerRecall > 0,
                "MemoryOptions.Projection.MaxQuotesPerRecall must be positive.")
            .Validate(
                o => o.Recall.MinTraceSimilarityScore is null or (>= 0 and <= 1),
                "MemoryOptions.Recall.MinTraceSimilarityScore must be between 0 and 1 when set.")
            // 30.6/30.7/30.8/30.12. Wave B's self-review found six new numeric options shipped with no
            // validation at all; Wave C then added eight more the same way, and an end-of-phase review
            // found them the same way. Every one of these misconfigures SILENTLY rather than failing:
            // a zero budget makes a feature look broken, a negative window inverts a comparison, and a
            // confidence outside [0,1] propagates into every ranking and dedup computation that reads it.
            .Validate(
                o => o.Recall.MaxDueItems >= 0,
                "MemoryOptions.Recall.MaxDueItems must not be negative.")
            .Validate(
                o => o.Recall.ExpiringWindow > TimeSpan.Zero,
                "MemoryOptions.Recall.ExpiringWindow must be positive.")
            .Validate(
                o => o.Recall.DueLookback > TimeSpan.Zero,
                "MemoryOptions.Recall.DueLookback must be positive.")
            .Validate(
                o => o.Recall.TombstoneProbeTopK > 0,
                "MemoryOptions.Recall.TombstoneProbeTopK must be positive.")
            .Validate(
                o => o.AccessTrackingQueueCapacity > 0,
                "MemoryOptions.AccessTrackingQueueCapacity must be positive.")
            // B-FILE-3. A class-aware close is decided on the close's premise, which only ClosurePremises writes: on alone it would
            // read as enabled and hold nothing.
            .Validate(
                o => !o.Extraction.ClassAwareClose || o.Extraction.ClosurePremises,
                "MemoryOptions.Extraction.ClassAwareClose needs MemoryOptions.Extraction.ClosurePremises: a close is held or applied "
                + "on its premise, which only ClosurePremises writes.")
            // CLOSE-ACROSS (1 Jan 2027): the narrower hold is a mode of ClassAwareClose.
            .Validate(
                o => !o.Extraction.ClassAwareCloseAcrossIdentitiesOnly || o.Extraction.ClassAwareClose,
                "MemoryOptions.Extraction.ClassAwareCloseAcrossIdentitiesOnly needs MemoryOptions.Extraction.ClassAwareClose: it narrows "
                + "which closes ClassAwareClose holds.")
            // F04 REOPEN (1 Jan 2027): a review reopens a close from its premise, which only ClosurePremises writes: on alone it would
            // read as enabled and reopen nothing.
            .Validate(
                o => !o.Extraction.ReopenClosesOnReview || o.Extraction.ClosurePremises,
                "MemoryOptions.Extraction.ReopenClosesOnReview needs MemoryOptions.Extraction.ClosurePremises: a review reopens a close "
                + "from its premise, which only ClosurePremises writes.")
            .Validate(
                o => o.Extraction.DerivedMemory.MaxDerivedFactsPerBatch > 0,
                "MemoryOptions.Extraction.DerivedMemory.MaxDerivedFactsPerBatch must be positive.")
            .Validate(
                o => o.Extraction.DerivedMemory.MaxGroupFanIn > 1,
                "MemoryOptions.Extraction.DerivedMemory.MaxGroupFanIn must be greater than 1 — no "
                + "operator can aggregate fewer than two facts, so a cap of 1 disables the feature "
                + "while it reads as enabled.")
            .Validate(
                o => o.Extraction.DerivedMemory.MaxEnumerationItems > 0,
                "MemoryOptions.Extraction.DerivedMemory.MaxEnumerationItems must be positive.")
            .Validate(
                o => o.Extraction.DerivedMemory.DerivedFactConfidence is >= 0 and <= 1,
                "MemoryOptions.Extraction.DerivedMemory.DerivedFactConfidence must be between 0 and 1.")
            // 30.4 working-memory tier. Validated late because it shipped without validation and an
            // end-of-phase sweep found it -- the third time in this phase. These misconfigure worse
            // than most: the three caps become a Cypher LIMIT, and a rebuild failure is deliberately
            // swallowed so the write still succeeds, so a negative cap yields a warning in a log nobody
            // reads and a block that simply never exists.
            .Validate(
                o => o.WorkingMemory.MaxTokens > 0,
                "MemoryOptions.WorkingMemory.MaxTokens must be positive — a zero budget renders an "
                + "empty block while the tier still reads as enabled.")
            .Validate(
                // Zero is allowed: omitting one section is a real configuration. Negative is the
                // Cypher LIMIT crash.
                o => o.WorkingMemory.MaxStableFacts >= 0,
                "MemoryOptions.WorkingMemory.MaxStableFacts must not be negative.")
            .Validate(
                o => o.WorkingMemory.RecentStableFactSlots >= 0,
                "MemoryOptions.WorkingMemory.RecentStableFactSlots must not be negative.")
            .Validate(
                o => o.WorkingMemory.MaxActivePreferences >= 0,
                "MemoryOptions.WorkingMemory.MaxActivePreferences must not be negative.")
            .Validate(
                o => o.WorkingMemory.MaxTopEntities >= 0,
                "MemoryOptions.WorkingMemory.MaxTopEntities must not be negative.")
            .Validate(
                o => o.WorkingMemory.MinFactMentionCount >= 1,
                "MemoryOptions.WorkingMemory.MinFactMentionCount must be at least 1 — the selection "
                + "reads coalesce(mention_count, 1), so anything below 1 admits every fact including "
                + "ones the world never re-asserted, which is a different tier than the documented one.")
            .Validate(
                o => o.WorkingMemory.MinPreferenceConfidence is >= 0 and <= 1,
                "MemoryOptions.WorkingMemory.MinPreferenceConfidence must be between 0 and 1.")
            // 30.10 fan-out. Added on an audit finding, which makes this the FOURTH time in this
            // phase that a feature shipped numeric options nothing validated -- the exact defect
            // class this chain's own comment documents.
            .Validate(
                o => o.FanOut.MaxSubQueries > 0,
                "MemoryOptions.FanOut.MaxSubQueries must be positive — a cap of zero disables fan-out "
                + "while the Enabled flag still reads as on, which is the silent-misconfiguration "
                + "shape this chain exists to stop.")
            .Validate(
                o => o.FanOut.MinDistinctEntityMentions > 0,
                "MemoryOptions.FanOut.MinDistinctEntityMentions must be positive — at zero rule E3 "
                + "fires on every query including a bare greeting.")
            .Validate(
                o => o.FanOut.WeakTopScoreThreshold is null or (>= 0 and <= 1),
                "MemoryOptions.FanOut.WeakTopScoreThreshold must be between 0 and 1 when set; it is "
                + "compared against the store's similarity score, (1 + cosine) / 2.")
            .Validate(
                o => o.SharedRecallBudget is null or >= 0,
                "MemoryOptions.SharedRecallBudget must be 0 or more when set.")
            .ValidateOnStart();

        // Bridge sub-options from parent MemoryOptions so services that depend on
        // IOptions<ShortTermMemoryOptions> etc. receive the values configured on MemoryOptions.
        services.TryAddSingleton<IOptions<ShortTermMemoryOptions>>(sp =>
            Options.Create(sp.GetRequiredService<IOptions<MemoryOptions>>().Value.ShortTerm));

        services.TryAddSingleton<IOptions<LongTermMemoryOptions>>(sp =>
            Options.Create(sp.GetRequiredService<IOptions<MemoryOptions>>().Value.LongTerm));

        services.TryAddSingleton<IOptions<ReasoningMemoryOptions>>(sp =>
            Options.Create(sp.GetRequiredService<IOptions<MemoryOptions>>().Value.Reasoning));

        services.TryAddSingleton<IOptions<ExtractionOptions>>(sp =>
            Options.Create(sp.GetRequiredService<IOptions<MemoryOptions>>().Value.Extraction));

        services.TryAddSingleton<IOptions<MemoryIsolationOptions>>(sp =>
            Options.Create(sp.GetRequiredService<IOptions<MemoryOptions>>().Value.Isolation));

        // Core services
        // Sensible defaults for the two ambient primitives that many services depend on (assembler,
        // reasoning, consolidation, dedup). TryAdd so a consumer can still register their own first.
        // Without these the meta package wasn't self-sufficient — every sample had to register them by hand.
        // Time (#164): the library reads TimeProvider. Register one (FakeTimeProvider in tests) and everything follows
        // it. A host that registered its own IClock, the 2.0 way to set time, keeps it: the default TimeProvider then
        // reads that clock. The default IClock reads the TimeProvider, for the public constructors that still take one.
        services.TryAddSingleton<TimeProvider>(sp => HostClock(services) is null
            ? TimeProvider.System
            : sp.GetRequiredService<IClock>().ToTimeProvider());
        services.TryAddSingleton<IClock, SystemClock>();
        services.TryAddSingleton<IIdGenerator, GuidIdGenerator>();
        services.TryAddSingleton<ISessionIdGenerator, SessionIdGenerator>();

        // Ambient owner context (IC8) — AsyncLocal-backed, safe as a singleton; set per request/agent
        // flow by adapters so the LLM-invokable facade tools scope by owner without trusting the model.
        services.TryAddSingleton<DefaultMemoryOwnerContext>();
        services.TryAddSingleton<IMemoryOwnerContext>(sp => sp.GetRequiredService<DefaultMemoryOwnerContext>());
        services.TryAddSingleton<IWritableMemoryOwnerContext>(sp => sp.GetRequiredService<DefaultMemoryOwnerContext>());

        // Centralized isolation-mode enforcement (#100). Stateless decision logic driven purely by
        // MemoryIsolationOptions -- no scoped dependencies, so it's a singleton like the ambient contexts above.
        services.TryAddSingleton<IMemoryIsolationPolicy, DefaultMemoryIsolationPolicy>();

        // Per-request ranking override (D3 query-intent presets). AsyncLocal-backed singleton, set by the
        // context assembler from RecallOptions.Intent and read by the long-term repositories' vector search.
        services.TryAddSingleton<DefaultMemoryRankingContext>();
        services.TryAddSingleton<IMemoryRankingContext>(sp => sp.GetRequiredService<DefaultMemoryRankingContext>());
        services.TryAddSingleton<IWritableMemoryRankingContext>(sp => sp.GetRequiredService<DefaultMemoryRankingContext>());
        services.TryAddScoped<IShortTermMemoryService, ShortTermMemoryService>();
        services.TryAddScoped<ILongTermMemoryService, LongTermMemoryService>();
        services.TryAddScoped<IReasoningMemoryService, ReasoningMemoryService>();

        // Context-budget truncation strategies (S9). Registered as an enumerable so a consumer can add or
        // replace a strategy for a given TruncationStrategy value; the assembler always falls back to its
        // four built-ins, so these registrations are an override surface rather than a requirement.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITruncationStrategy, OldestFirstTruncationStrategy>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITruncationStrategy, LowestScoreFirstTruncationStrategy>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITruncationStrategy, ProportionalTruncationStrategy>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITruncationStrategy, FailTruncationStrategy>());

        // GraphRAG is an optional source: resolve it with GetService so memory-only consumers
        // (who never call AddGraphRagAdapter) don't fail to construct the assembler. When the
        // GraphRAG adapter IS registered, that instance (incl. any observability decorator) is used.
        services.TryAddScoped<IMemoryContextAssembler>(sp => new MemoryContextAssembler(
            sp.GetRequiredService<IShortTermMemoryService>(),
            sp.GetRequiredService<ILongTermMemoryService>(),
            sp.GetRequiredService<IReasoningMemoryService>(),
            sp.GetService<IGraphRagContextSource>(),
            sp.GetRequiredService<IEmbeddingOrchestrator>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<IOptions<MemoryOptions>>(),
            sp.GetRequiredService<ILogger<MemoryContextAssembler>>(),
            sp.GetRequiredService<IMemoryIsolationPolicy>(),
            // Hand the assembler the SAME AsyncLocal ranking context the long-term repositories read
            // (registered above as both IMemoryRankingContext and IWritableMemoryRankingContext). Without
            // this the assembler can never publish the D3 per-request query intent, so RecallOptions.Intent
            // (Latest/Analog) is silently inert in every DI-wired deployment.
            rankingContext: sp.GetService<IWritableMemoryRankingContext>(),
            truncationStrategies: sp.GetServices<ITruncationStrategy>(),
            rerankers: sp.GetServices<IMemoryReranker>(),
            // 30.2. Enumerable and unconditional, the reranker pattern: every feature is registered,
            // every feature reads its own flag, and every flag is off by default. Gating registration
            // instead would mean a host that enables projection through IOptions reconfiguration still
            // gets nothing -- silently, which is how both rerankers shipped registered by nobody.
            projectionFeatures: sp.GetServices<Services.Projection.IProjectionFeature>(),
            // 30.4. Optional: the working-memory tier is registered by the Neo4j package, so a
            // memory-only Core consumer resolves null here and the block is simply never fetched.
            workingMemory: sp.GetService<IWorkingMemoryService>(),
            // 30.10. Optional for the same reason as every seam above it: a host that has not
            // registered a deriver resolves null and the planner never runs.
            subQueryDeriver: sp.GetService<Services.ISubQueryDeriver>(),
            identity: sp.GetService<IdentityActivation>(),
            // RECALL-LINE-JUDGE: both optional; asked only when RecallOptions.NamesakeLineJudge is on. A host that registers
            // no identity adjudicator never judges a line, whatever the option says.
            lineJudge: sp.GetService<IIdentityAdjudicator>(),
            messages: sp.GetService<Abstractions.Repositories.IMessageRepository>(),
            // AREAS-P3-RERANK: optional; asked only when RecallOptions.FactRerankPool is set above MaxFacts.
            passageScorer: sp.GetService<IPassageRelevanceScorer>(),
            isolationOptions: sp.GetService<IOptions<MemoryIsolationOptions>>(),
            // EVIDENCE-EDITOR: optional; read only when RecallOptions.ContestedEvidenceEditor is on.
            identityDecisions: sp.GetService<Abstractions.Repositories.IIdentityDecisionRepository>(),
            // TRACE-2b: optional; with no sink registered (AddIdentityTrace not called) a recall builds no record.
            trace: sp.GetService<IIdentityTraceSink>()));
        // 40.56. The core memory router, asked only when MemoryOptions.Routing.Enabled; built from the options so a host's
        // added rules (or a module's) are part of it.
        services.TryAddSingleton<IMemoryRouter>(sp =>
            new Routing.RuleBasedMemoryRouter(sp.GetRequiredService<IOptions<MemoryOptions>>().Value.Routing));
        services.TryAddScoped<IMemoryService, MemoryService>();
        // G5 (40.49): why a memory was not recalled, off the hot path.
        services.TryAddScoped<IMemoryRecallExplainer, MemoryRecallExplainer>();

        // 30.10. The deriver is selected by options, not registered twice. Two enumerable
        // registrations would let both run, and the witness would then name one deriver while the
        // other had produced the legs -- the reproducibility the DeriverId exists to guarantee.
        //
        // The LLM deriver needs an IChatClient. When the flag asks for it and no client is
        // registered, this falls back to the deterministic deriver rather than registering something
        // unresolvable: an unsatisfiable binding here takes the whole assembler down, which is the
        // exact break the 1.0 lockdown produced and the reason TryAddEnumerable is used above.
        services.TryAddScoped<Services.ISubQueryDeriver>(sp =>
        {
            var fanOut = sp.GetRequiredService<IOptions<MemoryOptions>>().Value.FanOut;
            if (fanOut.UseLlmDerivation)
            {
                var chatClient = sp.GetService<Microsoft.Extensions.AI.IChatClient>();
                if (chatClient is not null)
                {
                    return new Services.LlmSubQueryDeriver(
                        chatClient,
                        sp.GetRequiredService<ILogger<Services.LlmSubQueryDeriver>>());
                }

                sp.GetRequiredService<ILogger<Services.DeterministicSubQueryDeriver>>()
                    .LogWarning(
                        "FanOut.UseLlmDerivation is set but no IChatClient is registered; "
                        + "falling back to the deterministic deriver.");
            }

            return new Services.DeterministicSubQueryDeriver();
        });

        // The five projection features (30.2), registered unconditionally and enumerably.
        //
        // The three that read go through GetService, not GetRequiredService, and take a NULLABLE
        // repository. This is not defensive style, it is a resolvability requirement: a consumer may
        // register Core with their OWN ILongTermMemoryService and no repositories at all -- a shape that
        // exists in this repository's own tests and worked before this feature -- and a hard dependency
        // inside an enumerable registration makes the WHOLE IEnumerable<IProjectionFeature>
        // unresolvable, taking the assembler down with it. That is the same break an unconditional
        // binding with an unsatisfiable dependency caused during the 1.0 lockdown. Each feature reports
        // itself off when its repository is absent, which is more honest than accepting the flag and
        // contributing nothing.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<
            Services.Projection.IProjectionFeature, Services.Projection.MatchQualityProjectionFeature>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<
            Services.Projection.IProjectionFeature, Services.Projection.ConflictProjectionFeature>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<
            Services.Projection.IProjectionFeature, Services.Projection.ProcedureShapeProjectionFeature>());
        // The two-type-parameter factory overload, not the one-type one: TryAddEnumerable de-duplicates
        // by IMPLEMENTATION type, and a bare factory records the service type as its implementation,
        // which makes every entry "indistinguishable" and throws.
        services.TryAddEnumerable(ServiceDescriptor
            .Scoped<Services.Projection.IProjectionFeature, Services.Projection.SupersessionProjectionFeature>(
                sp => new Services.Projection.SupersessionProjectionFeature(
                    sp.GetService<Abstractions.Repositories.IFactRepository>())));
        services.TryAddEnumerable(ServiceDescriptor
            .Scoped<Services.Projection.IProjectionFeature, Services.Projection.SourceQuoteProjectionFeature>(
                sp => new Services.Projection.SourceQuoteProjectionFeature(
                    sp.GetService<Abstractions.Repositories.IMessageRepository>())));
        services.TryAddEnumerable(ServiceDescriptor
            .Scoped<Services.Projection.IProjectionFeature, Services.Projection.DateGroundingProjectionFeature>(
                sp => new Services.Projection.DateGroundingProjectionFeature(
                    sp.GetService<Abstractions.Repositories.IMessageRepository>())));

        // Context compressor (reflection/observation summarization). It uses an IChatClient when one is
        // registered and degrades to a verbatim passthrough when not, so this binding is always safe to
        // resolve. Without it, IContextCompressor consumers — e.g. the MCP memory-observations tool — fail
        // to resolve at runtime (it was previously injected but registered by no AddX).
        services.TryAddScoped<IContextCompressor, ContextCompressor>();

        // Role interfaces (ISP): bind each to the same scoped IMemoryService instance so consumers
        // can depend on a narrow contract (recall / ingestion / maintenance) without a second object.
        services.TryAddScoped<IMemoryRecall>(sp => sp.GetRequiredService<IMemoryService>());
        services.TryAddScoped<IMemoryIngestion>(sp => sp.GetRequiredService<IMemoryService>());
        services.TryAddScoped<IMemoryMaintenance>(sp => sp.GetRequiredService<IMemoryService>());

        // Render-ready query/command facade shared by framework adapters (MAF tools, SK plugin).
        services.TryAddScoped<IMemoryQueryFacade, MemoryQueryFacade>();

        // Entity resolution — CompositeEntityResolver replaces StubEntityResolver.
        // Callers may override by registering their own IEntityResolver before calling this method.
        services.TryAddScoped<IEntityResolver, CompositeEntityResolver>();

        // S1. The deterministic synthesizer is the default because a summary is regenerated every
        // time any of its sources moves; a completion per entity per change would scale cost with
        // exactly how much the conversation talks about its subjects. TryAdd, so a host wanting
        // prose registers an LLM synthesizer before calling this and keeps it.
        services.TryAddScoped<IEntitySummarySynthesizer, DeterministicEntitySummarySynthesizer>();
        services.TryAddScoped<IEntitySummaryService, EntitySummaryService>();

        // Keep StubEntityResolver available for explicit fallback use.
        services.TryAddScoped<StubEntityResolver>();

        // Extraction pipeline stages.
        // IExtractionStage receives IEnumerable<IExtractor> — all registered extractor implementations.
        services.TryAddSingleton<IMemoryPersistenceTransaction, PassThroughMemoryPersistenceTransaction>();
        // ILC-25: one decision on whether evidence-based identity runs, read by everything that follows it, and said on the
        // tiers line (the previous resolver, and why, where it does not run).
        services.TryAddSingleton<IdentityActivation>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMemoryTierSource, IdentityActivation>(sp => sp.GetRequiredService<IdentityActivation>()));
        services.TryAddScoped<IdentityIngestion>(sp =>
        {
            var active = sp.GetRequiredService<IdentityActivation>().Active;
            var candidates = active ? sp.GetService<IIdentityCandidateProvider>() : null;
            var configuration = IdentityConfiguration.Capture(sp.GetRequiredService<IOptions<IdentityResolutionOptions>>().Value,
                active, contextRootedLookup: candidates?.Capabilities?.ContextRootedLookup == true);
            var clock = sp.GetRequiredService<TimeProvider>();
            if (!configuration.Enabled) return new IdentityIngestion(configuration, clock);
            return new IdentityIngestion(configuration, clock,
                candidates, sp.GetService<Abstractions.Repositories.IIdentityDecisionRepository>(),
                sp.GetRequiredService<IEmbeddingOrchestrator>(), sp.GetRequiredService<IIdGenerator>(),
                sp.GetService<IIdentityContextProvider>(),
                configuration.MaxAdjudicationsPerIngestion > 0 ? sp.GetService<IIdentityAdjudicator>() : null,
                configuration.MaxAdjudicationsPerIngestion > 0 ? sp.GetService<IIdentitySourceProvider>() : null,
                // LINK-FACT-ENDS: the owner-scoped name read, only when the option is on. R9-RECORD: the fitting read of the
                // unresolved-mention records, only when a writer lists a turn's names (LlmExtractionOptions, opt-in).
                sp.GetService<Abstractions.Repositories.IEntityRepository>(),
                sp.GetService<IIdentityTraceSink>(),
                configuration.Proof.Enabled ? sp.GetService<IIdentityMentionStore>() : null,
                configuration.Proof.Enabled ? sp.GetService<IIdentityProofStore>() : null);
        });
        services.TryAddScoped<IExtractionStage, ExtractionStage>();
        // The held-record pass (design 41): registered by a factory that yields nothing unless it is switched on and identity runs,
        // so off, nothing resolves it and nothing is read, asked or written. Its decider is the reader (a host may register
        // its own, last), which asks the keyed "held-record-pass" adjudicator when there is one, else the default.
        services.TryAddScoped<IHeldRecordDecider>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<IdentityResolutionOptions>>().Value;
            var active = sp.GetRequiredService<IdentityActivation>().Active;
            if (!options.HeldRecordPass.Enabled || !active) return null!;
            var reader = sp.GetKeyedService<IIdentityAdjudicator>(HeldRecordPassOptions.AdjudicatorKey) ?? sp.GetService<IIdentityAdjudicator>();
            return reader is null ? null! : new ReaderHeldRecordDecider(reader,
                IdentityConfiguration.Capture(options, active, contextRootedLookup: false), sp.GetRequiredService<TimeProvider>());
        });
        services.TryAddScoped<IHeldRecordPass>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<IdentityResolutionOptions>>().Value;
            var active = sp.GetRequiredService<IdentityActivation>().Active;
            if (!options.HeldRecordPass.Enabled || !active) return null!;
            var decider = sp.GetService<IHeldRecordDecider>();
            var decisions = sp.GetService<Abstractions.Repositories.IIdentityDecisionRepository>();
            var entities = sp.GetService<Abstractions.Repositories.IEntityRepository>();
            var facts = sp.GetService<Abstractions.Repositories.IFactRepository>();
            return decider is null || decisions is null || entities is null || facts is null ? null!
                : new HeldRecordPass(IdentityConfiguration.Capture(options, active, contextRootedLookup: false), decisions, entities, facts, decider,
                    sp.GetRequiredService<TimeProvider>(), sp.GetService<IIdentityTraceSink>(),
                    // F04 REOPEN (opt-in): the pass's confirming review asks for the closes relying on a moved link to be undone.
                    sp.GetService<IOptions<ExtractionOptions>>()?.Value.ReopenClosesOnReview == true);
        });
        // The copy-join pass (MERGE-CEILING): opt-in, so off, nothing resolves it and nothing is read or written.
        services.TryAddScoped<ICopyJoinPass>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<IdentityResolutionOptions>>().Value;
            var active = sp.GetRequiredService<IdentityActivation>().Active;
            if (!options.CopyJoinPass.Enabled || !active) return null!;
            var decisions = sp.GetService<Abstractions.Repositories.IIdentityDecisionRepository>();
            var entities = sp.GetService<Abstractions.Repositories.IEntityRepository>();
            var embeddings = sp.GetService<IEmbeddingOrchestrator>();
            return decisions is null || entities is null || embeddings is null ? null!
                : new CopyJoinPass(IdentityConfiguration.Capture(options, active, contextRootedLookup: false), decisions, entities, embeddings, sp.GetService<IIdentityTraceSink>(), sp.GetRequiredService<TimeProvider>());
        });
        // The new-person review (NEW-PERSON-REVIEW): opt-in, so off, nothing resolves it and nothing is read, asked or written. It
        // asks the keyed "new-person-review" adjudicator when there is one, else the default.
        services.TryAddScoped<INewPersonReviewPass>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<IdentityResolutionOptions>>().Value;
            var active = sp.GetRequiredService<IdentityActivation>().Active;
            if (!options.NewPersonReview.Enabled || !active) return null!;
            var decisions = sp.GetService<Abstractions.Repositories.IIdentityDecisionRepository>();
            var entities = sp.GetService<Abstractions.Repositories.IEntityRepository>();
            var embeddings = sp.GetService<IEmbeddingOrchestrator>();
            var reader = sp.GetKeyedService<IIdentityAdjudicator>(NewPersonReviewOptions.AdjudicatorKey) ?? sp.GetService<IIdentityAdjudicator>();
            return decisions is null || entities is null || embeddings is null || reader is null ? null!
                : new NewPersonReviewPass(IdentityConfiguration.Capture(options, active, contextRootedLookup: false), decisions, entities, embeddings,
                    reader, sp.GetRequiredService<TimeProvider>());
        });
        // The one call a host makes when a conversation session ends: the held-record pass, then the new-person review, then the
        // copy join, each only when registered above. Always registered; with every option off it does nothing.
        services.TryAddScoped<IIdentitySessionEnd>(sp => new IdentitySessionEnd(sp.GetService<IHeldRecordPass>(), sp.GetService<ICopyJoinPass>(),
            sp.GetService<INewPersonReviewPass>()));

        // each leg's tier, said once on the first write (and to a host that asks, IMemoryTiers). The gate adds
        // retrieval's; dreaming is off until the library has it.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMemoryTierSource, Tiers.StorageTierSource>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMemoryTierSource, Tiers.DreamingTierSource>());
        services.TryAddSingleton<IMemoryTiers, Tiers.MemoryTierReport>();
        services.TryAddScoped<IPersistenceStage, PersistenceStage>();
        // The same closing policy for anything else that closes memories (module ingestion, Extensibility 0.12 W3).
        services.TryAddScoped<IMemoryClosingApprover, MemoryClosingApprover>();

        // Streaming (chunked) extraction (R4). The extractor is a pure text→chunks→entities helper; it
        // does NOT persist, so it carries no owner context itself — owner stamping (R1) happens when its
        // output is persisted via PersistenceStage with ExtractionRequest.UserId. Registered now that the
        // isolation surface has landed; was intentionally held back until then.
        services.TryAddScoped<IStreamingExtractor, Extraction.Streaming.StreamingExtractor>();

        // Unified extraction pipeline — composes the two stages. Registered via a factory because
        // MemoryExtractionPipeline's constructor is internal (its stage parameters are internal types),
        // which the default DI activator (public ctors only) cannot select.
        services.TryAddScoped<IMemoryExtractionPipeline>(sp => new MemoryExtractionPipeline(
            sp.GetRequiredService<IExtractionStage>(),
            sp.GetRequiredService<IPersistenceStage>(),
            sp.GetRequiredService<ILogger<MemoryExtractionPipeline>>(),
            sp.GetRequiredService<IMemoryIsolationPolicy>(),
            sp.GetService<IOptions<ExtractionOptions>>(),
            sp.GetServices<IMultiSessionUnifiedMemoryExtractor>(),
            sp.GetService<AgentMemory.Core.Extraction.Derivation.IDerivedMemoryAccountant>(),
            OwnedTurns(sp)));

        static OwnedConversationReader? OwnedTurns(IServiceProvider sp)
        {
            var identity = sp.GetRequiredService<IdentityActivation>();
            if (!identity.OwnerOnlyConversationEvidence) return null;
            var memory = sp.GetRequiredService<IOptions<MemoryOptions>>().Value;
            var reader = identity.Active &&
                sp.GetService<Abstractions.Repositories.IIdentityDecisionRepository>() is IOwnedConversationStore
                ? sp.GetService<Abstractions.Repositories.IMessageRepository>() as Abstractions.Repositories.IOwnedMessageReader
                : null;
            return new(reader,
                identity.ContextTurns(memory.Extraction.ExtractionContextTurns), memory.ShortTerm.MaxMessagesPerQuery,
                sp.GetRequiredService<TimeProvider>());
        }

        // 30.6. Registered UNCONDITIONALLY with the flag read inside AccountAsync -- the reranker
        // pattern. A conditional registration reads the options once, at container-build time, so a
        // host that enables derived memory through IOptions reconfiguration afterwards would find the
        // service simply absent and the feature silently off.
        //
        // GetService rather than GetRequiredService above, and a nullable IFactRepository is NOT used
        // here: SessionAccountant genuinely needs the repository, and Core already registers services
        // that require one (ILongTermMemoryService), so this introduces no dependency a resolvable
        // container did not already have.
        services.TryAddScoped<
            AgentMemory.Core.Extraction.Derivation.IDerivedMemoryAccountant,
            AgentMemory.Core.Extraction.Derivation.SessionAccountant>();

        // 30.12. A SINGLETON, owned by the root container — that placement is the whole feature.
        // MemoryOptions.DeferAccessTracking already made this write fire-and-forget, but it starts
        // inside the request scope, so a host that disposes the scope on response completion disposes
        // the repository under an in-flight write. This one resolves its own scope per batch from the
        // root provider, so the write outlives the request by construction.
        //
        // The factory closes over the ROOT provider deliberately, and creates a fresh scope per batch
        // rather than capturing one service: capturing a scoped dependency in a singleton is the
        // captive-dependency trap this codebase has already paid for once.
        services.TryAddSingleton<IMemoryAccessTracker>(sp => new MemoryAccessTrackingChannel(
            sp,
            sp.GetRequiredService<IOptions<MemoryOptions>>(),
            sp.GetRequiredService<ILogger<MemoryAccessTrackingChannel>>()));

        // Embedding orchestrator — centralizes embedding generation logic.
        services.TryAddSingleton<EmbeddingVectorCache>();
        services.TryAddScoped<IEmbeddingOrchestrator, EmbeddingOrchestrator>();

        // Memory decay service — scoring and pruning of stale memories.
        services.TryAddSingleton<IOptions<MemoryDecayOptions>>(sp =>
            Options.Create(sp.GetRequiredService<IOptions<MemoryOptions>>().Value.MemoryDecay));
        services.TryAddScoped<IMemoryDecayService, MemoryDecayService>();

        // Retrieval-ranking options (recency re-ranker / structural decay; opt-in, schema-neutral).
        // Consumed by the long-term repositories' SearchByVector and the GraphRAG traversal.
        services.TryAddSingleton<IOptions<MemoryRankingOptions>>(sp =>
            Options.Create(sp.GetRequiredService<IOptions<MemoryOptions>>().Value.Ranking));

        // Stub extractors as no-op defaults; replaced when AddLlmExtraction() is called.
        services.TryAddScoped<IEntityExtractor, StubEntityExtractor>();
        services.TryAddScoped<IFactExtractor, StubFactExtractor>();
        services.TryAddScoped<IPreferenceExtractor, StubPreferenceExtractor>();
        services.TryAddScoped<IRelationshipExtractor, StubRelationshipExtractor>();

        return services;
    }
    /// <summary>
    /// The host's own <see cref="IClock"/> registration, if it made one (the last registration wins, as in resolution);
    /// null when the clock is the default: <see cref="SystemClock"/> registered by type, as the library and the 2.0
    /// samples register it. That one reads <see cref="TimeProvider"/>, so it must not be read back.
    /// </summary>
    internal static ServiceDescriptor? HostClock(IServiceCollection services)
    {
        var clock = services.LastOrDefault(d => d.ServiceType == typeof(IClock) && !d.IsKeyedService);
        return clock is null || clock.ImplementationType == typeof(SystemClock) ? null : clock;
    }
}

