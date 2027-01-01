using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using AgentMemory.Neo4j.Schema.Extensions;
using AgentMemory.Abstractions.Options;
using Microsoft.Extensions.Options;
using Neo4j.Driver;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Extraction;
using AgentMemory.Abstractions.Services;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Neo4j.Services;

namespace AgentMemory.Neo4j.Infrastructure;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers Neo4j infrastructure services and all repository implementations.
    /// </summary>
    public static IServiceCollection AddNeo4jAgentMemory(
        this IServiceCollection services,
        Action<Neo4jOptions> configure,
        Action<MemoryStoreOptions>? configureStore = null)
    {
        services.AddOptions<Neo4jOptions>()
            .Configure(configure)
            .Validate(o => !string.IsNullOrWhiteSpace(o.Uri), "Neo4j Uri must be provided.")
            .Validate(o => Uri.TryCreate(o.Uri, UriKind.Absolute, out _), "Neo4j Uri must be a valid absolute URI.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.Username), "Neo4j Username must be provided.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.Database), "Neo4j Database must be provided.")
            .Validate(o => o.MaxConnectionPoolSize > 0, "Neo4j MaxConnectionPoolSize must be positive.")
            .Validate(
                o => o.TransactionTimeout is null || o.TransactionTimeout > TimeSpan.Zero,
                "Neo4j TransactionTimeout must be positive when set; use null for no deadline. "
                + "Zero or negative is rejected rather than silently treated as 'no timeout', because "
                + "an operator who configured a bound would then be running without one.")
            .Validate(o => o.EmbeddingDimensions > 0, "Neo4j EmbeddingDimensions must be positive.")
            .Validate(o => o.ConnectionAcquisitionTimeout > TimeSpan.Zero, "Neo4j ConnectionAcquisitionTimeout must be positive.")
            .Validate(
                o => o.ConnectionTimeout is null || o.ConnectionTimeout > TimeSpan.Zero,
                "Neo4j ConnectionTimeout must be positive when set; use null for the driver's default.")
            .Validate(
                o => o.MaxTransactionRetryTime is null || o.MaxTransactionRetryTime >= TimeSpan.Zero,
                "Neo4j MaxTransactionRetryTime must be zero (one attempt) or positive when set; use null for the driver's default.")
            .ValidateOnStart();

        // The working-memory tier (on by default) writes one :User node per owner, and its schema
        // extension carries the UNIQUE constraint that makes that MERGE race-safe and indexed. Derived
        // from the tier's own switch, so the two cannot disagree: a tier without its schema gets label
        // scans and, under concurrent first writes, duplicate :User nodes.
        services.AddOptions<Neo4jOptions>().PostConfigure<IOptions<MemoryOptions>>((neo4j, memory) =>
        {
            if (memory.Value.WorkingMemory.Enabled)
                neo4j.Extensions.Add(WorkingMemorySchemaExtension.ExtensionId);
        });

        // ILC-25: the identity schema follows the one decision on whether evidence-based identity runs (Core's
        // IdentityActivation), for the same reason: identity without its schema fails, and a schema without identity
        // changes what export and import accept.
        services.AddOptions<Neo4jOptions>().PostConfigure<IServiceProvider>((neo4j, provider) =>
        {
            if (provider.GetService<AgentMemory.Core.Resolution.IdentityActivation>()?.Active == true)
                neo4j.Extensions.Add(IdentityEvidenceSchemaExtension.ExtensionId);
        });

        // Infrastructure
        services.TryAddSingleton<INeo4jDriverFactory, Neo4jDriverFactory>();
        // Raw IDriver, for components (e.g. Neo4jGraphRagContextSource) that need direct driver access
        // rather than going through INeo4jDriverFactory. Same singleton instance/lifetime either way --
        // INeo4jDriverFactory still owns creation and disposal.
        services.TryAddSingleton<IDriver>(sp => sp.GetRequiredService<INeo4jDriverFactory>().GetDriver());
        services.TryAddSingleton<INeo4jSessionFactory, Neo4jSessionFactory>();
        // Singleton so repository instances in the same async flow can join the transaction opened
        // for one logical extraction-persistence operation.
        services.TryAddSingleton<INeo4jTransactionRunner, Neo4jTransactionRunner>();
        services.Replace(ServiceDescriptor.Singleton<IMemoryPersistenceTransaction, Neo4jMemoryPersistenceTransaction>());
        services.TryAddTransient<ISchemaBootstrapper, SchemaBootstrapper>();
        services.TryAddTransient<ISchemaInspector, SchemaInspector>();
        services.TryAddTransient<IMigrationRunner, MigrationRunner>();

        // Application / memory-store isolation tier (R1b). Additive: the SharedDatabase default with a
        // null ApplicationId routes to Neo4jOptions.Database, exactly reproducing single-store behavior.
        // IMemoryStoreContext is a singleton whose ApplicationId is AsyncLocal-backed, so it is safe to
        // set per request/agent-run flow (IC6) — concurrent requests cannot corrupt each other's routing.
        services.AddOptions<MemoryStoreOptions>()
            .Configure(o => configureStore?.Invoke(o))
            .Validate(
                o => o.Strategy != MemoryStorageStrategy.DatabasePerApplication || !string.IsNullOrWhiteSpace(o.DatabasePrefix),
                "MemoryStore DatabasePrefix must be non-blank when Strategy is DatabasePerApplication.")
            .ValidateOnStart();
        services.TryAddSingleton<DefaultMemoryStoreContext>();
        services.TryAddSingleton<IMemoryStoreContext>(sp => sp.GetRequiredService<DefaultMemoryStoreContext>());
        services.TryAddSingleton<IWritableMemoryStoreContext>(sp => sp.GetRequiredService<DefaultMemoryStoreContext>());
        services.TryAddSingleton<IMemoryStoreProvisioner, Neo4jMemoryStoreProvisioner>();

        // Short-term memory repositories
        services.TryAddTransient<IConversationRepository, Neo4jConversationRepository>();
        services.TryAddTransient<IMessageRepository, Neo4jMessageRepository>();

        // Long-term memory repositories
        services.TryAddTransient<IEntityRepository, Neo4jEntityRepository>();
        // Explicit capability, available for opt-in hosts; default extraction never calls it.
        services.TryAddScoped<Neo4jIdentityEvidenceRepository>();
        services.TryAddScoped<IIdentityCandidateProvider>(sp => sp.GetRequiredService<Neo4jIdentityEvidenceRepository>());
        services.TryAddScoped<IIdentityEvidenceRepository>(sp => sp.GetRequiredService<Neo4jIdentityEvidenceRepository>());
        services.TryAddScoped<IIdentitySourceProvider>(sp => sp.GetRequiredService<Neo4jIdentityEvidenceRepository>());
        services.TryAddScoped<IIdentityDecisionRepository, Neo4jIdentityDecisionRepository>();
        // B-SCHEMA-1: the proof schema's reads and writes. Registered for later build units; nothing calls the writes yet.
        services.TryAddScoped<IIdentityProofRepository, Neo4jIdentityProofRepository>();
        // B-STORE-1: where the said form of each person mention is written (IdentityResolutionOptions.Proof, opt-in; unused when off).
        services.TryAddScoped<AgentMemory.Core.Extraction.IIdentityMentionStore, Neo4jIdentityMentionStore>();
        // B-IDENT-1: where the record of each decision (class, basis, decider, candidates) is written (same switch; unused when off).
        services.TryAddScoped<AgentMemory.Core.Extraction.IIdentityProofStore, Neo4jIdentityProofStore>();
        // B-FILE-2: where what each fact close relied on is written, in the unit with the close (ExtractionOptions.ClosurePremises, opt-in; unused when off).
        services.TryAddScoped<AgentMemory.Core.Extraction.IClosurePremiseStore, Neo4jClosurePremiseStore>();
        services.TryAddTransient<IFactRepository, Neo4jFactRepository>();
        // G-14: owner row counts for owner-first recall, shared across the transient repositories.
        services.TryAddSingleton<OwnerRowCounts>();
        // 37.1b: whether the store holds shared memory at all, so an owner's recall skips an empty shared search.
        services.TryAddSingleton<AgentMemory.Core.Services.ISharedCorpusProbe, AgentMemory.Neo4j.Services.Neo4jSharedCorpusProbe>();
        services.TryAddTransient<IPreferenceRepository, Neo4jPreferenceRepository>();
        // S1. Registered beside the other repositories rather than behind a feature flag: an
        // unregistered store would make EntitySummaryService unresolvable, so the option that
        // enables summaries would fail at host start rather than simply doing nothing.
        services.TryAddTransient<IEntitySummaryRepository, Neo4jEntitySummaryRepository>();
        services.TryAddTransient<IRelationshipRepository, Neo4jRelationshipRepository>();

        // Provenance
        services.TryAddTransient<IExtractorRepository, Neo4jExtractorRepository>();

        // Custom entity-schema persistence (G4) — versioned :Schema nodes, global (not owner-scoped).
        services.TryAddTransient<ISchemaManager, Neo4jSchemaManager>();

        // Reasoning memory repositories
        services.TryAddTransient<IReasoningTraceRepository, Neo4jReasoningTraceRepository>();
        services.TryAddTransient<IReasoningStepRepository, Neo4jReasoningStepRepository>();
        services.TryAddTransient<IToolCallRepository, Neo4jToolCallRepository>();

        // 17.4b. Rerankers (R6 node-distance, R7 mention-frequency). Both shipped with full unit
        // suites and BOTH WERE REGISTERED BY NOTHING -- zero DI registrations and zero RerankAsync
        // call sites across the whole repository -- while `MemoryOptions.NodeDistanceReranking` and
        // `MentionFrequencyReranking` sat in the public surface documenting behaviour no consumer
        // could obtain, and Phase 10 was recorded COMPLETE.
        //
        // Registered unconditionally and enumerable, because each one already owns its own IsEnabled
        // gate reading those options. Gating the REGISTRATION on the flags instead would mean a host
        // using IOptions reconfiguration (or IOptionsSnapshot) could turn a flag on and still get
        // nothing -- the same class of defect one layer up. Both flags default false, so the default
        // recall path is unchanged.
        services.AddScoped<IMemoryReranker, NodeDistanceReranker>();
        services.AddScoped<IMemoryReranker, MentionFrequencyReranker>();

        // 30.14. Schema extensions, registered on exactly the reranker principle above: always
        // present, never active unless Neo4jOptions.Extensions names them. Registration is what makes
        // an extension *knowable* -- the owners report and the parity validator inspect every
        // registered extension, active or not, so a declaration that collides with base is caught on a
        // machine that has never enabled it. Empty Extensions set = base schema, byte-identical.
        // Registered from the SAME list the host-less callers read (the schema-parity CLI verb builds
        // no container), so DI and the CLI can never disagree about which extensions exist.
        foreach (var extension in Schema.Extensions.SchemaExtensionRegistry.CreateShipped())
            services.AddSingleton(extension);
        services.TryAddSingleton<Schema.Extensions.SchemaExtensionRegistry>();

        // 30.4. Registered unconditionally and self-gated on WorkingMemoryOptions.Enabled -- the
        // reranker pattern, so IOptions reconfiguration works.
        services.TryAddScoped<IWorkingMemoryService, Services.Neo4jWorkingMemoryService>();
        services.TryAddSingleton<Services.WorkingMemoryRebuildBackoff>();

        // 30.4b. MergeEntitiesAsync's rebuild seam is hooked INSIDE Neo4jEntityRepository, not by
        // decorating IEntityRepository here. A decorator implementing only IEntityRepository strips
        // the three capability interfaces the concrete repository also implements
        // (IUpsertPersistsProvenance, IBatchMemoryRepository<Entity>, IFusedBatchMemoryRepository<Entity>),
        // which collapses the batch write paths into per-item queries -- measured at 8 -> 115 Cypher
        // queries on the 50-message extraction scenario before the hermetic counter gate caught it.

        // Graph query service
        services.TryAddTransient<IGraphQueryService, Neo4jGraphQueryService>();

        // Long-term memory history / audit read model.
        services.TryAddTransient<IMemoryHistoryService, Neo4jMemoryHistoryService>();

        // G6 (40.50). Store integrity rules; read-only.
        services.TryAddTransient<IMemoryIntegrityService, Neo4jMemoryIntegrityService>();

        // TOOL-doctor: one read-only check of this host's memory (the round trip, what runs, traps in these options, store health).
        services.TryAddScoped<IMemoryDoctorStore, Neo4jMemoryDoctorStore>();
        services.TryAddScoped<IMemoryDoctor, Neo4jMemoryDoctor>();

        // G3 (40.47). Erase, export and import an owner's data. Scoped: it writes through the scoped repositories.
        services.TryAddScoped<IMemoryOwnerDataService, Neo4jMemoryOwnerDataService>();
        services.TryAddScoped<Neo4jConversationOwnerBackfill>();
        // TT-09: every generated embedding must have the store's configured length (and finite values) to be stored.
        services.TryAddSingleton(sp => new AgentMemory.Core.Services.EmbeddingShape(
            sp.GetRequiredService<IOptions<Neo4jOptions>>().Value.EmbeddingDimensions));
        // Applied-once writes (ExtractionRequest.OperationId): receipts on the stored message, in the persistence transaction.
        services.TryAddScoped<IMemoryOperationReceiptStore, Neo4jMemoryOperationReceiptStore>();

        // Memory-hygiene / consolidation (PR #113) — dry-run by default.
        services.TryAddTransient<IConsolidationService, Neo4jConsolidationService>();

        // Conflict / contradiction detection (detect-only).
        services.TryAddTransient<IConflictDetectionService, Neo4jConflictDetectionService>();

        // Memory decay / pruning — replace the Core portable no-op with the server-side Cypher
        // implementation. Replace (not TryAdd) because Core unconditionally registers its placeholder.
        services.Replace(ServiceDescriptor.Scoped<IMemoryDecayService, Neo4jMemoryDecayService>());

        return services;
    }

    /// <summary>
    /// Registers <see cref="Neo4jGraphRagContextSource"/> as the <see cref="IGraphRagContextSource"/>
    /// implementation and configures <see cref="GraphRagOptions"/>.
    /// </summary>
    public static IServiceCollection AddGraphRagAdapter(
        this IServiceCollection services,
        Action<GraphRagOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOptions<GraphRagOptions>()
            .Configure(configure)
            .Validate(o => !string.IsNullOrWhiteSpace(o.IndexName), "GraphRag IndexName must be provided.")
            .Validate(o => o.TopK > 0, "GraphRag TopK must be positive.")
            .Validate(
                o => o.SearchMode != AgentMemory.Abstractions.Domain.GraphRagSearchMode.Hybrid
                     || !string.IsNullOrWhiteSpace(o.FulltextIndexName),
                "GraphRag FulltextIndexName is required for Hybrid search mode.")
            .Validate(
                o => o.SearchMode != AgentMemory.Abstractions.Domain.GraphRagSearchMode.Graph
                     || o.MaxTraversalHops is >= 1 and <= 5,
                "GraphRag MaxTraversalHops must be between 1 and 5 for Graph search mode.")
            .ValidateOnStart();
        services.TryAddScoped<IGraphRagContextSource, Neo4jGraphRagContextSource>();
        return services;
    }

}
