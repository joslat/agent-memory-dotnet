using AgentMemory.Abstractions.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgentMemory.Reranking.Onnx;

/// <summary>Registers the local cross-encoder (AREAS-P3-RERANK).</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="OnnxPassageRelevanceScorer"/> as the <see cref="IPassageRelevanceScorer"/>. Recall uses it only
    /// when <c>RecallOptions.FactRerankPool</c> is set above <c>MaxFacts</c> (opt-in; the measured pool is 50), best with
    /// <c>RecallOptions.NamesakeLineJudge</c> on.
    /// </summary>
    public static IServiceCollection AddOnnxPassageRelevanceScorer(this IServiceCollection services,
        Action<OnnxPassageScorerOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        services.Configure(configure);
        services.TryAddSingleton<OnnxPassageRelevanceScorer>();
        services.TryAddSingleton<IPassageRelevanceScorer>(sp => sp.GetRequiredService<OnnxPassageRelevanceScorer>());
        return services;
    }
}
