using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentMemory.Extraction.Llm;

/// <summary>
/// The <c>evidence-selection</c> leg of the memory tiers line: <c>complete (version 1)</c>, or <c>partial (differs: …)</c>
/// with a warning logged once. When the host runs none of the preset the leg is left out, so its tiers line is unchanged.
/// </summary>
internal sealed class EvidenceSelectionTierSource(IServiceProvider services) : IMemoryTierSource
{
    /// <summary>The leg's name in the tiers line.</summary>
    public const string Leg = EvidenceSelectionPreset.Name;

    private int _warned;

    public MemoryTier Describe()
    {
        var status = EvidenceSelectionPreset.Check(
            services.GetRequiredService<IOptions<MemoryOptions>>().Value,
            services.GetRequiredService<IOptions<LlmExtractionOptions>>().Value,
            services.GetRequiredService<IOptions<IdentityResolutionOptions>>().Value);
        switch (status.Outcome)
        {
            case EvidenceSelectionOutcome.Complete:
                return new MemoryTier(Leg, "complete", $"version {EvidenceSelectionPreset.Version}");
            case EvidenceSelectionOutcome.Partial:
                var differing = string.Join(", ", status.Differing);
                if (Interlocked.Exchange(ref _warned, 1) == 0)
                    services.GetService<ILogger<EvidenceSelectionTierSource>>()?.LogWarning(
                        "Only part of the evidence-selection preset is applied, so the host does not run the evaluated "
                        + "configuration. Apply MemoryOptions.CreateEvidenceSelection(), LlmExtractionOptions.ApplyEvidenceSelection() "
                        + "and IdentityResolutionOptions.ApplyEvidenceSelection() together, or call AddNeo4jAgentMemoryEvidenceSelection. "
                        + "Differs: {Differing}", differing);
                return new MemoryTier(Leg, "partial", $"differs: {differing}");
            default:
                return new MemoryTier(Leg, string.Empty);
        }
    }
}
