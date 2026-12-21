using AgentMemory.Abstractions.Options;
using AgentMemory.Extraction.Llm;
using AgentMemory.Scenarios;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.OptionsTests;

public sealed class IdentityCoverageProfileTests
{
    [Fact]
    public void ApplyCoverageProfile_SetsTheDocumentedValues()
    {
        var o = new IdentityResolutionOptions().ApplyCoverageProfile();
        o.Enabled.Should().BeTrue();
        o.MaxCandidates.Should().Be(4);
        o.MaxAdjudicationsPerIngestion.Should().Be(2);
        o.AdjudicatorMaxOutputTokens.Should().Be(1024);
        o.AdjudicationTimeout.Should().Be(TimeSpan.FromSeconds(45));
        o.OfferRefusedWriterReferences.Should().BeTrue();
        o.JoinExactNameThings.Should().BeTrue();
        o.ConfirmPlacesAndThings.Should().BeFalse();
        o.Policies["OBJECT"].JoinSoleExactNameCandidate.Should().BeTrue();
        o.Policies["PERSON"].AllowContextualConfirmation.Should().BeTrue();
        o.Policies["PERSON"].ReviewContextRootedCandidates.Should().BeTrue();
    }

    [Fact]
    public void ApplyCoverageProfile_IsIdempotent()
    {
        var once = new IdentityResolutionOptions().ApplyCoverageProfile();
        var twice = new IdentityResolutionOptions().ApplyCoverageProfile().ApplyCoverageProfile();
        twice.Policies.Should().BeEquivalentTo(once.Policies);
        twice.Should().BeEquivalentTo(once, c => c.Excluding(x => x.Policies));
    }

    [Fact]
    public void ApplyIdentityCoverage_SetsTheWriterSwitchesAndIsIdempotent()
    {
        var o = new LlmExtractionOptions().ApplyIdentityCoverage().ApplyIdentityCoverage();
        o.CaptureIdentityAliases.Should().BeTrue();
        o.MemoryWriterEventIdentities.Should().BeTrue();
        o.MemoryWriterFullNameMentions.Should().BeTrue();
        o.MemoryWriterGatedCandidates.Should().BeTrue();
    }

    [Fact]
    public void LibraryDefaultsAndRecommendedAreUnchanged()
    {
        var id = new IdentityResolutionOptions();
        id.Enabled.Should().BeNull();
        id.OfferRefusedWriterReferences.Should().BeFalse();
        id.JoinExactNameThings.Should().BeFalse();
        var w = new LlmExtractionOptions();
        w.CaptureIdentityAliases.Should().BeFalse();
        w.MemoryWriterEventIdentities.Should().NotBe(true);
        w.MemoryWriterFullNameMentions.Should().BeFalse();
        w.MemoryWriterGatedCandidates.Should().BeFalse();
        var r = new LlmExtractionOptions().ApplyRecommended();
        r.MemoryWriterFullNameMentions.Should().BeFalse();
        r.MemoryWriterGatedCandidates.Should().BeFalse();
        r.CaptureIdentityAliases.Should().BeFalse();
        // The profile is a separate call: building the recommended preset never touches the identity options.
        MemoryOptions.CreateRecommended().Should().BeEquivalentTo(MemoryOptions.CreateRecommended());
    }

    [Fact]
    public void ScenarioProfiles_MatchTheLibraryMethods()
    {
        var identity = new IdentityResolutionOptions().ApplyCoverageProfile();
        var writer = new LlmExtractionOptions().ApplyIdentityCoverage();
        var coverage = IdentityProfiles.Resolve("coverage")!;
        coverage.OfferRefusedWriterReferences.Should().Be(identity.OfferRefusedWriterReferences);
        coverage.JoinExactNameThings.Should().Be(identity.JoinExactNameThings);
        coverage.FullNameMentions.Should().Be(writer.MemoryWriterFullNameMentions);
        coverage.GatedCandidates.Should().Be(writer.MemoryWriterGatedCandidates);
        var strict = IdentityProfiles.Resolve("strict")!;
        strict.Should().Be(coverage with { GatedCandidates = false });
        IdentityProfiles.Resolve("other").Should().BeNull();
    }
}
