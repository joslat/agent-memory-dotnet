using AgentMemory.Gate;
using AgentMemory.Scenarios;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// RECALL-GATE (--recall-gate, strategy review 11 step 1): an arm with no gate of its own gets the retrieval gate on recall
/// only, so a recorded store can be asked under Recommended's real recall (the judge picks what reaches the prompt) while
/// its write path, and so the store, stays the one recorded. Off, every arm is as it was.
/// </summary>
public sealed class RecallGateArmTests
{
    [Fact]
    public void Off_an_arm_without_a_gate_has_none()
    {
        var before = RecallGate.On;
        try
        {
            RecallGate.On = false;
            RecallGate.For(null).Should().BeNull();
        }
        finally { RecallGate.On = before; }
    }

    [Fact]
    public void On_an_arm_without_a_gate_judges_recall_and_leaves_the_write_path_alone()
    {
        var before = RecallGate.On;
        try
        {
            RecallGate.On = true;
            var gate = RecallGate.For(null);
            gate.Should().NotBeNull();

            // As the graph memory registers it: Recommended's gate half first, then the arm's own setting.
            var options = new MemoryGateOptions().ApplyRecommended();
            gate!(options);
            options.Mode.Should().Be(MemoryGateMode.Judge, "the judge picks what reaches the prompt, as in Recommended");
            options.UpdateJudge.Should().BeFalse("the write path stays the recorded one, so the store replays exactly");
        }
        finally { RecallGate.On = before; }
    }

    [Fact]
    public void An_arm_with_its_own_gate_keeps_it_either_way()
    {
        var before = RecallGate.On;
        try
        {
            Action<MemoryGateOptions> own = _ => { };
            RecallGate.On = true;
            RecallGate.For(own).Should().BeSameAs(own);
            RecallGate.On = false;
            RecallGate.For(own).Should().BeSameAs(own);
        }
        finally { RecallGate.On = before; }
    }
}
