using System.Text.Json;
using AgentMemory.Abstractions.Options;
using AgentMemory.Scenarios;
using AgentMemory.Scenarios.Memories;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// Wiring check for <c>--class-aware-close</c> (B-FILE-3): the identity writer arms, and under <c>--preset-evidence-selection</c> the
/// preset arm, get <see cref="ExtractionOptions.ClassAwareClose"/> with the two switches it rests on (closure premises, which options
/// validation requires, and identity proof classes, without which no link is proved). With no switch the options are the arm's own,
/// unchanged, and a store snapshot written without it is serialized exactly as before.
/// </summary>
public sealed class PresetClosingArmTests
{
    [Fact]
    public void The_switch_is_off_in_the_library_and_in_the_preset()
    {
        new ExtractionOptions().ClassAwareClose.Should().BeFalse();
        var preset = MemoryOptions.CreateEvidenceSelection();
        preset.Extraction.ClassAwareClose.Should().BeFalse("the preset leaves it off");
        preset.Extraction.ClosurePremises.Should().BeFalse("the preset leaves closure premises off too");
    }

    [Fact]
    public void With_no_switch_the_options_are_unchanged()
    {
        var preset = MemoryOptions.CreateEvidenceSelection();

        PresetArm.Closing(preset, classAwareClose: false).Should().BeSameAs(preset);
        preset.Extraction.Should().BeEquivalentTo(MemoryOptions.CreateEvidenceSelection().Extraction);
        var identity = new IdentityResolutionOptions().ApplyEvidenceSelection();
        PresetArm.ClosingProof(identity, classAwareClose: false).Proof.Enabled.Should().BeFalse();
    }

    [Fact]
    public void The_switch_adds_class_aware_close_with_closure_premises_and_nothing_else_moves()
    {
        var arm = PresetArm.Closing(MemoryOptions.CreateEvidenceSelection(), classAwareClose: true);

        arm.Extraction.ClassAwareClose.Should().BeTrue();
        arm.Extraction.ClosurePremises.Should().BeTrue("the close is held on its premise, which only closure premises write");
        arm.Extraction.Should().BeEquivalentTo(MemoryOptions.CreateEvidenceSelection().Extraction, o => o
            .Excluding(x => x.ClassAwareClose).Excluding(x => x.ClosurePremises), "only the two switches are added");
    }

    [Fact]
    public void Premises_only_adds_closure_premises_and_proof_classes_and_holds_nothing()
    {
        var arm = PresetArm.Closing(MemoryOptions.CreateEvidenceSelection(), classAwareClose: false, premisesOnly: true);

        arm.Extraction.ClosurePremises.Should().BeTrue("every close records its premise, with its same-person or two-people label");
        arm.Extraction.ClassAwareClose.Should().BeFalse("nothing is held, so the store is the same as without it");
        arm.Extraction.Should().BeEquivalentTo(MemoryOptions.CreateEvidenceSelection().Extraction, o => o.Excluding(x => x.ClosurePremises));
        PresetArm.ClosingProof(new IdentityResolutionOptions().ApplyEvidenceSelection(), classAwareClose: false, premisesOnly: true)
            .Proof.Enabled.Should().BeTrue("the premise's hard or reopenable kind rests on proof classes, as under the class-aware close");
    }

    [Fact]
    public void The_across_identities_switch_adds_only_its_option_on_top_of_class_aware_close()
    {
        var plain = PresetArm.Closing(MemoryOptions.CreateEvidenceSelection(), classAwareClose: true);
        plain.Extraction.ClassAwareCloseAcrossIdentitiesOnly.Should().BeFalse("--class-aware-close alone holds every close that is not hard");

        var arm = PresetArm.Closing(MemoryOptions.CreateEvidenceSelection(), classAwareClose: true, acrossIdentitiesOnly: true);

        arm.Extraction.ClassAwareCloseAcrossIdentitiesOnly.Should().BeTrue();
        arm.Extraction.Should().BeEquivalentTo(plain.Extraction, o => o.Excluding(x => x.ClassAwareCloseAcrossIdentitiesOnly), "only the one switch is added");
        new ExtractionOptions().ClassAwareCloseAcrossIdentitiesOnly.Should().BeFalse();
        MemoryOptions.CreateEvidenceSelection().Extraction.ClassAwareCloseAcrossIdentitiesOnly.Should().BeFalse("the preset leaves it off");
    }

    [Fact]
    public void The_switch_turns_on_proof_classes_and_nothing_else_of_the_identity_options_moves()
    {
        var arm = PresetArm.ClosingProof(new IdentityResolutionOptions().ApplyEvidenceSelection(), classAwareClose: true);

        arm.Proof.Enabled.Should().BeTrue("without proof classes no link is proved, and every close between two linked people is held");
        arm.Should().BeEquivalentTo(new IdentityResolutionOptions().ApplyEvidenceSelection(), o => o.Excluding(x => x.Proof));
    }

    [Fact]
    public void A_snapshot_without_held_closes_is_serialized_as_before_and_one_with_them_lists_them()
    {
        var off = new GraphSnapshot([], [], [], [], []);
        var on = off with { HeldCloses = [new HeldClose("old", "new", "WriterNamed", "presumed", "proved", "same")] };

        JsonSerializer.SerializeToElement(off).EnumerateObject().Select(p => p.Name)
            .Should().Equal("Facts", "Closed", "Entities", "Relationships", "Preferences", "ClosedFacts");
        var held = JsonSerializer.SerializeToElement(on).GetProperty("HeldCloses").EnumerateArray().Should().ContainSingle().Subject;
        held.GetProperty("OldFactId").GetString().Should().Be("old");
        held.GetProperty("NewFactId").GetString().Should().Be("new");
        held.GetProperty("ClosedClass").GetString().Should().Be("presumed");
        held.GetProperty("ClosingClass").GetString().Should().Be("proved");
        held.GetProperty("SameIdentity").GetString().Should().Be("same");
    }
}
