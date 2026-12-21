using AgentMemory.Abstractions.Options;
using AgentMemory.Extraction.Llm;

namespace AgentMemory.Scenarios;

/// <summary>
/// The scenario tool's named identity profiles (<c>--identity-profile coverage|strict</c>), taken from the library's own
/// <see cref="IdentityResolutionOptions.ApplyCoverageProfile"/> and <see cref="LlmExtractionOptions.ApplyIdentityCoverage"/>
/// so the measured configuration and the shipped one cannot drift. Strict is Coverage without the writer's gated candidates.
/// </summary>
public static class IdentityProfiles
{
    /// <summary>The switches a profile turns on in <c>Arms</c>' static flags; later flags still add to or override them.</summary>
    public sealed record Switches(bool OfferRefusedWriterReferences, bool JoinExactNameThings, bool FullNameMentions, bool GatedCandidates);

    /// <summary>The switches of <paramref name="profile"/> ("coverage" or "strict"); null for any other name.</summary>
    public static Switches? Resolve(string profile)
    {
        if (profile is not ("coverage" or "strict")) return null;
        var identity = new IdentityResolutionOptions().ApplyCoverageProfile();
        var writer = new LlmExtractionOptions().ApplyIdentityCoverage();
        return new Switches(
            identity.OfferRefusedWriterReferences,
            identity.JoinExactNameThings,
            writer.MemoryWriterFullNameMentions,
            profile == "coverage" && writer.MemoryWriterGatedCandidates);
    }
}
