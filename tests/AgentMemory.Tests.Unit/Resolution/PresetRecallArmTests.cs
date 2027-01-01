using AgentMemory.Abstractions.Options;
using AgentMemory.Scenarios;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// Wiring check for <c>--one-gate-every-lane</c> under <c>--preset-evidence-selection</c>: the preset builds its own recall
/// options, so a recall switch the run passes has to go through <see cref="PresetArm.Recall"/> or the preset drops it
/// without a word (the trap the identity half hit with the fact-end binding flag).
/// </summary>
public sealed class PresetRecallArmTests
{
    [Fact]
    public void The_switch_is_off_in_the_library_and_in_the_tool_by_default()
    {
        new RecallOptions().Proof.OneGateEveryLane.Should().BeFalse();
        MemoryOptions.CreateEvidenceSelection().Recall.Proof.OneGateEveryLane.Should().BeFalse("the preset leaves it off");
    }

    [Fact]
    public void With_no_switch_the_recall_is_the_preset_unchanged()
    {
        var preset = MemoryOptions.CreateEvidenceSelection().Recall;

        PresetArm.Recall(preset, oneGateEveryLane: false).Should().BeSameAs(preset);
    }

    [Fact]
    public void The_switch_passed_to_the_run_is_added_to_the_preset_and_nothing_else_moves()
    {
        var preset = MemoryOptions.CreateEvidenceSelection().Recall;

        var arm = PresetArm.Recall(preset, oneGateEveryLane: true);

        arm.Proof.OneGateEveryLane.Should().BeTrue();
        arm.Should().BeEquivalentTo(preset, o => o.Excluding(x => x.Proof), "only the one switch is added");
    }
}
