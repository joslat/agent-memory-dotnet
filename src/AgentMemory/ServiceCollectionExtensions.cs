using Microsoft.Extensions.DependencyInjection.Extensions;
using AgentMemory.Abstractions.Services;
using Microsoft.Extensions.DependencyInjection;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core;
using AgentMemory.Enrichment;
using AgentMemory.Extraction.AzureLanguage;
using AgentMemory.Extraction.Llm;
using AgentMemory.Observability;
using NeoInfra = AgentMemory.Neo4j.Infrastructure;

namespace AgentMemory;

/// <summary>
/// Convenience DI registration for the full Neo4j Agent Memory stack.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the full Neo4j-backed memory stack from a fully-constructed
    /// <see cref="MemoryOptions"/>.
    /// </summary>
    /// <remarks>
    /// Use this when you want to assign a nested option object wholesale — <c>Recall</c>,
    /// <c>ContextBudget</c>, <c>MemoryDecay</c> and <c>Ranking</c> remain <c>init</c>-only because they
    /// default to process-wide shared singletons (see the remarks on <see cref="MemoryOptions"/>), so
    /// replacing one needs an object initialiser:
    /// <c>new MemoryOptions { Recall = RecallOptions.Default with { MaxFacts = 5 } }</c>.
    /// <para>
    /// <b>The <c>Action&lt;MemoryOptions&gt;</c> overload is no longer second-class.</b> It previously
    /// could not configure a single option, because all 19 properties were <c>init</c>-only; as of 25.1
    /// every scalar option is settable, so the idiomatic configure lambda works for all of them.
    /// </para>
    /// <para>
    /// Binary compatibility is unaffected. There is one narrow source-level consequence: an untyped
    /// <c>null</c> as the second argument now converts to both this overload and the lambda one, so
    /// <c>AddNeo4jAgentMemory(null!, ...)</c> becomes ambiguous and needs an explicit
    /// <c>(Action&lt;MemoryOptions&gt;)</c> cast. That shape appears once in this repository, in a
    /// null-guard test; it is not something production code writes.
    /// </para>
    /// </remarks>
    public static IServiceCollection AddNeo4jAgentMemory(
        this IServiceCollection services,
        MemoryOptions memoryOptions,
        Action<NeoInfra.Neo4jOptions> configureNeo4j,
        Action<LlmExtractionOptions>? configureLlm = null,
        Action<NeoInfra.MemoryStoreOptions>? configureStore = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(memoryOptions);
        ArgumentNullException.ThrowIfNull(configureNeo4j);

        services.AddAgentMemoryCore(memoryOptions);
        NeoInfra.ServiceCollectionExtensions.AddNeo4jAgentMemory(services, configureNeo4j, configureStore);
        if (configureLlm is not null)
            services.AddLlmExtraction(configureLlm);

        return services;
    }

    /// <summary>
    /// Registers core, Neo4j and LLM extraction for a chosen preset: its memory half and its extraction half, then the
    /// caller's overrides. Choose the preset with <c>AgentMemoryPresets.Choose(configuration)</c> (AgentMemory.Gate):
    /// Recommended unless configured otherwise, Conversational when no retrieval judge is configured.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="preset">The preset decision; registered as a singleton and reported in the memory tiers line.</param>
    /// <param name="configureNeo4j">Configures Neo4j connection options.</param>
    /// <param name="configureMemory">Optional: overrides on the preset's memory options.</param>
    /// <param name="configureLlm">Optional: overrides on the preset's extraction options.</param>
    /// <param name="configureStore">Optional: the application / memory-store isolation tier.</param>
    /// <remarks>
    /// The retrieval gate and the Agent Framework adapter have halves of their own:
    /// <c>services.AddAgentMemoryGate(preset, configuration)</c> registers the gate only when the preset runs a judge,
    /// and <c>AgentFrameworkOptions.ApplyPreset(preset.Effective)</c> sets the adapter. With
    /// <see cref="MemoryPreset.LowLevel"/> and no <paramref name="configureLlm"/>, extraction stays the Core stubs, as
    /// with the other overloads.
    /// </remarks>
    public static IServiceCollection AddNeo4jAgentMemory(
        this IServiceCollection services,
        MemoryPresetChoice preset,
        Action<NeoInfra.Neo4jOptions> configureNeo4j,
        Action<MemoryOptions>? configureMemory = null,
        Action<LlmExtractionOptions>? configureLlm = null,
        Action<NeoInfra.MemoryStoreOptions>? configureStore = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(configureNeo4j);

        var memory = preset.CreateMemoryOptions();
        configureMemory?.Invoke(memory);
        services.AddAgentMemoryCore(memory);
        NeoInfra.ServiceCollectionExtensions.AddNeo4jAgentMemory(services, configureNeo4j, configureStore);
        if (preset.Effective != MemoryPreset.LowLevel || configureLlm is not null)
        {
            services.AddLlmExtraction(llm =>
            {
                llm.ApplyPreset(preset.Effective);
                configureLlm?.Invoke(llm);
            });
        }

        services.AddSingleton(preset);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMemoryTierSource>(new PresetTierSource(preset)));
        return services;
    }

    /// <summary>
    /// Registers core, Neo4j, LLM extraction and identity adjudication with the evidence-selection preset in one call: the
    /// memory half (<see cref="MemoryOptions.CreateEvidenceSelection"/>), the writer half
    /// (<see cref="LlmExtractionOptions.ApplyEvidenceSelection"/>) and the identity half
    /// (<see cref="IdentityResolutionOptions.ApplyEvidenceSelection"/>), then the caller's overrides on each.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configureNeo4j">Configures Neo4j connection options.</param>
    /// <param name="adjudicatorClient">
    /// The chat model identity adjudication and the recall readers ask (<c>AddIdentityAdjudication</c>). The preset's readers
    /// start together, so it is registered to take up to <paramref name="adjudicatorMaxInFlight"/> calls at once.
    /// </param>
    /// <param name="configureMemory">Optional: overrides on the memory half.</param>
    /// <param name="configureLlm">Optional: overrides on the writer half.</param>
    /// <param name="configureIdentity">Optional: overrides on the identity half, for example host identity keys.</param>
    /// <param name="configureStore">Optional: the application / memory-store isolation tier.</param>
    /// <param name="adjudicatorMaxInFlight">Calls the adjudicator takes at once; at least 3 (default 8).</param>
    /// <remarks>
    /// Opt-in: the defaults and <see cref="MemoryOptions.CreateRecommended"/> do not change. The memory tiers line reports
    /// <c>evidence-selection: complete</c>, or <c>partial</c> with the settings an override changed
    /// (<see cref="EvidenceSelectionPreset.Check"/>). The writer keeps its default retries.
    /// </remarks>
    public static IServiceCollection AddNeo4jAgentMemoryEvidenceSelection(
        this IServiceCollection services,
        Action<NeoInfra.Neo4jOptions> configureNeo4j,
        Func<IServiceProvider, Microsoft.Extensions.AI.IChatClient> adjudicatorClient,
        Action<MemoryOptions>? configureMemory = null,
        Action<LlmExtractionOptions>? configureLlm = null,
        Action<IdentityResolutionOptions>? configureIdentity = null,
        Action<NeoInfra.MemoryStoreOptions>? configureStore = null,
        int adjudicatorMaxInFlight = 8)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureNeo4j);
        ArgumentNullException.ThrowIfNull(adjudicatorClient);
        if (adjudicatorMaxInFlight < 3) throw new ArgumentOutOfRangeException(nameof(adjudicatorMaxInFlight),
            "The preset's readers start together and need at least 3 adjudicator calls at once.");

        var memory = MemoryOptions.CreateEvidenceSelection();
        configureMemory?.Invoke(memory);
        services.AddAgentMemoryCore(memory);
        NeoInfra.ServiceCollectionExtensions.AddNeo4jAgentMemory(services, configureNeo4j, configureStore);
        services.AddLlmExtraction(llm =>
        {
            llm.ApplyEvidenceSelection();
            configureLlm?.Invoke(llm);
        });
        services.Configure<IdentityResolutionOptions>(identity =>
        {
            identity.ApplyEvidenceSelection();
            configureIdentity?.Invoke(identity);
        });
        services.AddIdentityAdjudication(adjudicatorClient, adjudicatorMaxInFlight);
        return services;
    }

    /// <summary>
    /// Registers all core, Neo4j infrastructure, and LLM extraction services in one call.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configureMemory">Configures core memory options.</param>
    /// <param name="configureNeo4j">Configures Neo4j connection options.</param>
    /// <param name="configureLlm">Optional: configures LLM extraction options.</param>
    /// <param name="configureStore">
    /// Optional: configures the application / memory-store isolation tier (R1b) — e.g.
    /// <c>MemoryStorageStrategy.DatabasePerApplication</c> to route each <c>ApplicationId</c> to its own
    /// Neo4j database (requires Enterprise/AuraDB). Defaults to <c>SharedDatabase</c> (single database,
    /// owner-scoped), which reproduces the original single-store behavior.
    /// </param>
    public static IServiceCollection AddNeo4jAgentMemory(
        this IServiceCollection services,
        Action<MemoryOptions> configureMemory,
        Action<NeoInfra.Neo4jOptions> configureNeo4j,
        Action<LlmExtractionOptions>? configureLlm = null,
        Action<NeoInfra.MemoryStoreOptions>? configureStore = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureMemory);
        ArgumentNullException.ThrowIfNull(configureNeo4j);

        services.AddAgentMemoryCore(configureMemory);
        NeoInfra.ServiceCollectionExtensions.AddNeo4jAgentMemory(services, configureNeo4j, configureStore);

        // Only wire LLM-backed extraction when the caller OPTS IN (configureLlm provided). Otherwise the
        // Core no-op stub extractors remain, so a memory-only consumer does not need to register an
        // IChatClient just to resolve the extraction pipeline. When opted in, AddLlmExtraction
        // authoritatively Replaces the stubs (a TryAdd would be a no-op since the stubs are registered first).
        if (configureLlm is not null)
            services.AddLlmExtraction(configureLlm);

        return services;
    }

    /// <summary>
    /// Opt-in: adds OpenTelemetry-based metrics and instruments the memory service. Chain after
    /// <see cref="AddNeo4jAgentMemory"/>.
    /// </summary>
    public static IServiceCollection WithObservability(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddAgentMemoryObservability();
    }

    /// <summary>
    /// Opt-in: adds geocoding + entity enrichment services (Nominatim geocoding, Wikimedia/Diffbot
    /// enrichment) with rate-limiting and caching decorators. Chain after <see cref="AddNeo4jAgentMemory"/>.
    /// </summary>
    public static IServiceCollection WithEnrichment(
        this IServiceCollection services,
        Action<GeocodingOptions>? configureGeocoding = null,
        Action<WikimediaEnrichmentOptions>? configureEnrichment = null,
        Action<EnrichmentCacheOptions>? configureCaching = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddEnrichmentServices(configureGeocoding, configureEnrichment, configureCaching);
    }

    /// <summary>
    /// Opt-in: adds Azure AI Language-backed extractors as an alternative/supplement to the LLM
    /// extractors. Chain after <see cref="AddNeo4jAgentMemory"/>.
    /// </summary>
    public static IServiceCollection WithAzureLanguageExtraction(
        this IServiceCollection services,
        Action<AzureLanguageOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        return services.AddAzureLanguageExtraction(configure);
    }
}
