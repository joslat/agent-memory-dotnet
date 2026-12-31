using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;

namespace AgentMemory.Extraction.Llm;

/// <summary>
/// DI registration helpers for the LLM extraction services.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers one optional contextual adapter with a dedicated host-owned singleton client.
    /// The factory stays lazy; this does not enable identity or alter extraction's client.
    /// The host keeps the client alive until this adapter has drained its in-flight calls.
    /// </summary>
    public static IServiceCollection AddIdentityAdjudication(this IServiceCollection services,
        Func<IServiceProvider, IChatClient> clientFactory, int maxInFlight = 8)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(clientFactory);
        if (maxInFlight is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(maxInFlight));
        // A dedicated client replaces the extraction model's default (AddLlmExtraction), whichever was registered first.
        var defaults = services.Where(d => d.ServiceType == typeof(IIdentityAdjudicator) && !d.IsKeyedService && d.ImplementationFactory == ExtractionModelAdjudicator).ToList();
        foreach (var descriptor in defaults) services.Remove(descriptor);
        services.TryAddSingleton<IIdentityAdjudicator>(provider => new ChatIdentityAdjudicator(
            clientFactory(provider) ?? throw new InvalidOperationException("The identity client factory returned null."), maxInFlight));
        return services;
    }

    /// <summary>
    /// Registers an identity adapter under a service key (a keyed <see cref="IIdentityAdjudicator"/>), so one part of identity can
    /// use another model than the default adjudicator: the held-record pass asks the one keyed
    /// <c>HeldRecordPassOptions.AdjudicatorKey</c> when it exists. The factory stays lazy, the client is the host's, and the
    /// default (unkeyed) adjudicator is neither added nor replaced.
    /// </summary>
    public static IServiceCollection AddKeyedIdentityAdjudication(this IServiceCollection services, object serviceKey,
        Func<IServiceProvider, IChatClient> clientFactory, int maxInFlight = 8)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(serviceKey);
        ArgumentNullException.ThrowIfNull(clientFactory);
        if (maxInFlight is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(maxInFlight));
        services.AddKeyedSingleton<IIdentityAdjudicator>(serviceKey, (provider, _) => new ChatIdentityAdjudicator(
            clientFactory(provider) ?? throw new InvalidOperationException("The identity client factory returned null."), maxInFlight));
        return services;
    }

    private static readonly Func<IServiceProvider, object> ExtractionModelAdjudicator =
        provider => new ChatIdentityAdjudicator(provider.GetRequiredService<IChatClient>(), 8);

    /// <summary>
    /// Registers LLM-backed extractors and their options.
    /// </summary>
    public static IServiceCollection AddLlmExtraction(
        this IServiceCollection services,
        Action<LlmExtractionOptions>? configure = null)
    {
        var llmOptions = configure is not null
            ? services.AddOptions<LlmExtractionOptions>().Configure(configure)
            : services.AddOptions<LlmExtractionOptions>();
        llmOptions
            .Validate(o => o.Temperature >= 0.0f, "LlmExtraction Temperature must be non-negative.")
            .Validate(o => o.MaxRetries >= 0, "LlmExtraction MaxRetries must be non-negative.")
            .Validate(o => o.MaxConcurrentBatchesPerExtraction > 0,
                "LlmExtraction MaxConcurrentBatchesPerExtraction must be positive.")
            .Validate(o => o.MaxConcurrentExtractionBatches >= 0,
                "LlmExtraction MaxConcurrentExtractionBatches must be non-negative.")
            // Unified extraction issues ONE prompt covering entities, facts, preferences and relations,
            // so the four per-kind override prompts cannot be applied to it. Before this guard they were
            // read by nobody and dropped in silence: a consumer who had configured FactExtractionPrompt
            // and then enabled unified extraction got neither their prompt nor any sign it was ignored.
            // Failing closed turns that into a startup error naming the offending property.
            //
            // EntityTypes is deliberately NOT in this list - it is the one setting unified now honours,
            // wired up in LlmUnifiedMemoryExtractor.BuildSystemPrompt at the same time as this check.
            .Validate(o => !o.UseUnifiedExtraction || o.EntityExtractionPrompt is null,
                "LlmExtraction EntityExtractionPrompt cannot be combined with UseUnifiedExtraction: "
                + "unified extraction uses a single prompt for all memory kinds. Disable "
                + "UseUnifiedExtraction to use per-kind prompt overrides.")
            .Validate(o => !o.UseUnifiedExtraction || o.FactExtractionPrompt is null,
                "LlmExtraction FactExtractionPrompt cannot be combined with UseUnifiedExtraction: "
                + "unified extraction uses a single prompt for all memory kinds. Disable "
                + "UseUnifiedExtraction to use per-kind prompt overrides.")
            .Validate(o => !o.UseUnifiedExtraction || o.RelationshipExtractionPrompt is null,
                "LlmExtraction RelationshipExtractionPrompt cannot be combined with UseUnifiedExtraction: "
                + "unified extraction uses a single prompt for all memory kinds. Disable "
                + "UseUnifiedExtraction to use per-kind prompt overrides.")
            .Validate(o => !o.UseUnifiedExtraction || o.PreferenceExtractionPrompt is null,
                "LlmExtraction PreferenceExtractionPrompt cannot be combined with UseUnifiedExtraction: "
                + "unified extraction uses a single prompt for all memory kinds. Disable "
                + "UseUnifiedExtraction to use per-kind prompt overrides.")
            .Validate(o => o.MemoryWriterCandidates > 0, "LlmExtraction MemoryWriterCandidates must be positive.")
            .Validate(o => o.MemoryWriterMaxOperations > 0, "LlmExtraction MemoryWriterMaxOperations must be positive.")
            .Validate(o => o.MemoryWriterMaxOutputTokens > 0, "LlmExtraction MemoryWriterMaxOutputTokens must be positive.")
            .ValidateOnStart();

        // Replace (not TryAdd) so the real extractors authoritatively override the Core no-op stub
        // extractors — AddAgentMemoryCore registers StubEntityExtractor et al. via TryAddScoped FIRST
        // (the meta package calls AddAgentMemoryCore before AddLlmExtraction), so a TryAdd here would be a
        // silent no-op and leave LLM extraction inert. This mirrors how the Neo4j package Replaces the
        // Core portable IMemoryDecayService no-op. Replace also works standalone (adds when none present).
        services.Replace(ServiceDescriptor.Scoped<IEntityExtractor, LlmEntityExtractor>());
        services.Replace(ServiceDescriptor.Scoped<IFactExtractor, LlmFactExtractor>());
        services.Replace(ServiceDescriptor.Scoped<IPreferenceExtractor, LlmPreferenceExtractor>());
        services.Replace(ServiceDescriptor.Scoped<IRelationshipExtractor, LlmRelationshipExtractor>());
        services.TryAddSingleton<LlmExtractionBatchDiagnostics>();
        services.TryAddScoped<IUnifiedMemoryExtractor, LlmUnifiedMemoryExtractor>();
        services.TryAddSingleton<LlmExtractionBatchConcurrencyLimiter>();
        services.TryAddScoped<IMultiSessionUnifiedMemoryExtractor, LlmMultiSessionUnifiedMemoryExtractor>();
        // Registered always, asked only when UseMemoryWriter is on: it reads the store only when asked.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IMemoryWriter, LlmMemoryWriter>());
        // The evidence-selection leg of the tiers line: left out unless the host applies some of the preset.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMemoryTierSource, EvidenceSelectionTierSource>());
        // ILC-25: what evidence-based identity was measured with follows it, decided once by Core (IdentityActivation):
        // the writer's event identities (unless the host chose) and alias capture where it runs, nothing where it does not.
        llmOptions.PostConfigure<IServiceProvider>((options, provider) =>
        {
            var identity = provider.GetService<IdentityActivation>()?.ActiveWith(options.UseMemoryWriter) == true;
            options.MemoryWriterEventIdentities ??= identity;
            if (identity) options.CaptureIdentityAliases = true;
        });
        // The second opinion on an uncertain identity asks the extraction model unless the host gives it its own client
        // (AddIdentityAdjudication). Asked only where identity runs and only for a mention it cannot settle.
        if (!services.Any(d => d.ServiceType == typeof(IIdentityAdjudicator) && !d.IsKeyedService))
            services.Add(ServiceDescriptor.Singleton(typeof(IIdentityAdjudicator), ExtractionModelAdjudicator));
        // The update judge's second tier, asked only when ChatModelUpdateJudge is on and no outside judge answers.
        services.TryAddScoped<IMemoryUpdateJudgeFallback, ChatModelUpdateJudge>();
        // AMDREAM001. Asked only by a consolidation run with CloseUnsaidPreferences on (one chat call per source message).
        services.TryAddScoped<IPreferenceSourceCheck, ChatModelPreferenceSourceCheck>();

        return services;
    }
}
