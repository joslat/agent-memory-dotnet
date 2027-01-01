using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AgentMemory.Neo4j.Services;

/// <summary>Opt-in registration of identity questions.</summary>
public static class IdentityQuestionsServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IIdentityQuestions"/>: the owner's open identity questions ("is this Anna the Anna you told me about?") and
    /// the owner's answers, recorded as the owner's own reviews. Nothing else registers it; without it nothing is read or written. Needs
    /// <c>AddNeo4jAgentMemory</c> with the identity-evidence extension and identity running; otherwise it lists nothing and refuses every
    /// answer (<c>not_supported</c>). An answer's reviews reopen the closes that relied on a moved link when
    /// <c>ExtractionOptions.ReopenClosesOnReview</c> is on. No model is called.
    /// </summary>
    public static IServiceCollection AddIdentityQuestions(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IIdentityQuestions>(sp =>
        {
            var active = sp.GetService<IdentityActivation>()?.Active == true;
            var options = sp.GetRequiredService<IOptions<IdentityResolutionOptions>>().Value;
            return new IdentityQuestions(IdentityConfiguration.Capture(options, active, contextRootedLookup: false),
                sp.GetRequiredService<IIdentityDecisionRepository>(), sp.GetRequiredService<IEntityRepository>(),
                sp.GetRequiredService<IFactRepository>(), sp.GetRequiredService<TimeProvider>(), active,
                sp.GetService<IOptions<ExtractionOptions>>()?.Value.ReopenClosesOnReview == true);
        });
        return services;
    }
}
