using AgentMemory.Abstractions.Options;
using AgentMemory.Extraction.Llm;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.OptionsTests;

/// <summary>
/// The evidence-selection preset: the configuration the sealed who's-who reads (v18s, v19s) measured, as three opt-in
/// methods a host can call, so what ships is what was measured.
/// </summary>
public sealed class EvidenceSelectionPresetTests
{
    [Fact]
    public void CreateEvidenceSelection_IsRecommended_WithFourContextTurns_AndTheMeasuredSelection()
    {
        var expected = MemoryOptions.CreateRecommended();
        expected.Extraction.ExtractionContextTurns = 4;
        expected = expected with { Recall = expected.Recall.WithMeasuredSelection() };

        MemoryOptions.CreateEvidenceSelection().Should().BeEquivalentTo(expected);
    }

    [Fact]
    public void CreateEvidenceSelection_AddsNoFactsAfterTheReaderHasChosen()
    {
        // ONE-GATE (24 Dec, three sealed stores): without person and event details the facts block holds only the reader's
        // picks; set explicitly, so what ships is what was measured (the scenario arm had both on, a host's null meant
        // person details off and event details on).
        var recall = MemoryOptions.CreateEvidenceSelection().Recall;

        recall.PersonDetails.Should().BeFalse();
        recall.EventDetails.Should().BeFalse();
    }

    [Fact]
    public void CreateEvidenceSelection_LeavesRecommendedAndTheDefaultsUnchanged()
    {
        _ = MemoryOptions.CreateEvidenceSelection();

        MemoryOptions.CreateRecommended().Recall.FactSelectionReader.Should().BeFalse();
        MemoryOptions.CreateRecommended().Recall.PersonDetails.Should().NotBe(true);
        new MemoryOptions().Recall.Should().Be(RecallOptions.Default);
    }

    [Fact]
    public void Identity_ApplyEvidenceSelection_IsTheCoverageProfile_WithRecordReading()
    {
        // PRESET-LEAN (strategy review 10, step 2d, 25 Dec 2026): name-word filing left the preset. With it off, dry replays
        // of three sealed bank stores sent every recorded request again (one store) and gave 576 of 576 identical prompts
        // (three): no read uses a filing, so it was write-time work with no effect on recall.
        var expected = new IdentityResolutionOptions().ApplyCoverageProfile();
        expected.ReadUnresolvedMentions = true;

        var preset = new IdentityResolutionOptions().ApplyEvidenceSelection();

        preset.Should().BeEquivalentTo(expected);
        preset.FileFactsByNameWord.Should().BeFalse("name-word filing is not part of the preset");
        new IdentityResolutionOptions().ApplyEvidenceSelection().ApplyEvidenceSelection().Should().BeEquivalentTo(preset, "it is idempotent");
    }

    [Fact]
    public void Identity_ApplyEvidenceSelection_KeepsNameWordFilingWhenTheHostSetsIt()
    {
        var options = new IdentityResolutionOptions { FileFactsByNameWord = true };

        options.ApplyEvidenceSelection().FileFactsByNameWord.Should().BeTrue("the preset leaves a host's own filing switch as set");
    }

    [Fact]
    public void Writer_ApplyEvidenceSelection_IsRecommended_WithIdentityCoverage_AndUnresolvedMentionRecords()
    {
        var expected = new LlmExtractionOptions().ApplyRecommended().ApplyIdentityCoverage();
        expected.MemoryWriterUnresolvedMentions = true;

        var preset = new LlmExtractionOptions().ApplyEvidenceSelection();

        preset.Should().BeEquivalentTo(expected);
        new LlmExtractionOptions().ApplyEvidenceSelection().ApplyEvidenceSelection().Should().BeEquivalentTo(preset, "it is idempotent");
        new LlmExtractionOptions().ApplyRecommended().MemoryWriterUnresolvedMentions.Should().BeFalse("Recommended is unchanged");
    }
}
