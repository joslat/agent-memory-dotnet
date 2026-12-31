using AgentMemory.Abstractions.Options;
using AgentMemory.Scenarios;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// FEB-PRESET wiring (27 Dec 2026): under <c>--preset-evidence-selection</c> the scenario tool's identity writer arm is the
/// library's evidence-selection identity half. An opt-in switch the run passes that the preset leaves off is added on top;
/// a switch the preset decides itself is reported, not applied. Before this, <c>--identity-bind-fact-ends</c> was dropped
/// without a word, and a replay "with" it was the preset unchanged.
/// </summary>
public sealed class PresetIdentityArmTests
{
    [Fact]
    public void With_no_switch_the_arm_is_the_preset_unchanged()
    {
        var arm = new IdentityResolutionOptions();
        PresetArm.Identity(arm, placeSharedNames: false, bindFactEnds: false);

        arm.Should().BeEquivalentTo(new IdentityResolutionOptions().ApplyEvidenceSelection());
    }

    [Fact]
    public void Fact_end_binding_passed_to_the_run_is_added_to_the_preset()
    {
        var arm = new IdentityResolutionOptions();
        PresetArm.Identity(arm, placeSharedNames: false, bindFactEnds: true);

        arm.BindStoredFactEnds.Should().BeTrue();
        arm.Should().BeEquivalentTo(new IdentityResolutionOptions().ApplyEvidenceSelection(),
            o => o.Excluding(x => x.BindStoredFactEnds), "nothing else of the preset moves");
    }

    [Fact]
    public void Shared_name_placement_is_still_added_as_before()
    {
        var arm = new IdentityResolutionOptions();
        PresetArm.Identity(arm, placeSharedNames: true, bindFactEnds: false);

        arm.PlaceSharedNames.Should().BeTrue();
        arm.BindStoredFactEnds.Should().BeFalse();
    }

    [Fact]
    public void Name_word_review_passed_to_the_run_is_added_to_the_preset()
    {
        // NWR-HELD (29 Dec 2026): short and full forms of a name are kept as candidates for the held-record pass.
        var arm = new IdentityResolutionOptions();
        PresetArm.Identity(arm, placeSharedNames: false, bindFactEnds: false, nameWordReview: true);
        var preset = new IdentityResolutionOptions().ApplyEvidenceSelection();

        arm.ReviewNameWordContainment.Should().BeTrue();
        foreach (var type in new[] { "PERSON", "ORGANIZATION" })
        {
            arm.Policies[type].ReviewNameWordContainment.Should().BeTrue();
            arm.Policies[type].Should().BeEquivalentTo(preset.Policies[type], o => o.Excluding(x => x.ReviewNameWordContainment));
        }
        arm.Policies.Keys.Should().BeEquivalentTo(preset.Policies.Keys);
        foreach (var type in preset.Policies.Keys.Except(["PERSON", "ORGANIZATION"]))
            arm.Policies[type].Should().BeEquivalentTo(preset.Policies[type]);
        arm.Should().BeEquivalentTo(preset, o => o.Excluding(x => x.ReviewNameWordContainment).Excluding(x => x.Policies),
            "nothing else of the preset moves");
    }

    [Fact]
    public void Switches_the_preset_decides_are_named_when_passed()
    {
        PresetArm.IgnoredUnderPreset(confirmPlacesAndThings: true, decideStoredFactEnds: true, fileFactsByNameWord: true)
            .Should().Equal("--identity-confirm-places-things", "--identity-fact-ends", "--identity-file-by-name");
        PresetArm.IgnoredUnderPreset(false, false, false).Should().BeEmpty();
    }

    [Fact]
    public void Switches_the_preset_turns_on_are_named_when_the_run_leaves_them_off()
    {
        PresetArm.IgnoredUnderPreset(false, false, false, offerRefusedWriterReferences: false, joinExactNameThings: false,
                readUnresolvedMentions: false)
            .Should().Equal("--identity-offer-refused-references (the preset turns it on)",
                "--identity-join-exact-names (the preset turns it on)", "--identity-read-records (the preset turns it on)");
        PresetArm.IgnoredUnderPreset(false, false, false, offerRefusedWriterReferences: true, joinExactNameThings: true,
            readUnresolvedMentions: true).Should().BeEmpty();
    }

    [Fact]
    public void Each_switch_named_differs_from_what_the_preset_itself_sets()
    {
        var preset = PresetArm.Identity(new IdentityResolutionOptions(), placeSharedNames: false, bindFactEnds: false);

        PresetArm.IgnoredUnderPreset(!preset.ConfirmPlacesAndThings, !preset.DecideStoredFactEnds, !preset.FileFactsByNameWord,
                !preset.OfferRefusedWriterReferences, !preset.JoinExactNameThings, !preset.ReadUnresolvedMentions)
            .Should().HaveCount(6);
        PresetArm.IgnoredUnderPreset(preset.ConfirmPlacesAndThings, preset.DecideStoredFactEnds, preset.FileFactsByNameWord,
                preset.OfferRefusedWriterReferences, preset.JoinExactNameThings, preset.ReadUnresolvedMentions)
            .Should().BeEmpty();
    }

    // WRITER-VIEW's wiring check (31 Dec 2026): the preset arm's writer was the preset unchanged whatever writer switch the
    // run passed, so a dry replay "with" --writer-namesake-view changed no request. The writer half now follows the identity
    // half: an opt-in the preset leaves off is added on top; nothing else of the preset moves.

    [Fact]
    public void With_no_writer_switch_the_writer_is_the_preset_unchanged()
    {
        var writer = PresetArm.Writer(new AgentMemory.Extraction.Llm.LlmExtractionOptions(), namesakeView: false);

        var preset = new AgentMemory.Extraction.Llm.LlmExtractionOptions().ApplyEvidenceSelection();
        preset.MaxRetries = 0;
        writer.Should().BeEquivalentTo(preset);
    }

    [Fact]
    public void The_namesake_view_passed_to_the_run_is_added_to_the_preset_writer()
    {
        var writer = PresetArm.Writer(new AgentMemory.Extraction.Llm.LlmExtractionOptions(), namesakeView: true);

        writer.MemoryWriterNamesakeView.Should().BeTrue();
        var preset = new AgentMemory.Extraction.Llm.LlmExtractionOptions().ApplyEvidenceSelection();
        preset.MaxRetries = 0;
        writer.Should().BeEquivalentTo(preset, o => o.Excluding(x => x.MemoryWriterNamesakeView), "nothing else of the preset moves");
    }

    [Fact]
    public void Required_quotes_passed_to_the_run_are_added_to_the_preset_writer()
    {
        var writer = PresetArm.Writer(new AgentMemory.Extraction.Llm.LlmExtractionOptions(), namesakeView: false, requireQuotes: true);

        writer.MemoryWriterRequireQuotes.Should().BeTrue();
        writer.MemoryWriterNamesakeView.Should().BeFalse();
    }

    [Fact]
    public void Writer_switches_the_preset_decides_are_named_when_they_differ()
    {
        var preset = new AgentMemory.Extraction.Llm.LlmExtractionOptions().ApplyEvidenceSelection();

        PresetArm.WriterIgnoredUnderPreset(!preset.MemoryWriterFullNameMentions, preset.MemoryWriterGatedCandidates,
                preset.MemoryWriterUnresolvedMentions)
            .Should().ContainSingle().Which.Should().StartWith("--writer-full-name-mentions");
        PresetArm.WriterIgnoredUnderPreset(preset.MemoryWriterFullNameMentions, preset.MemoryWriterGatedCandidates,
                preset.MemoryWriterUnresolvedMentions)
            .Should().BeEmpty();
    }
}
