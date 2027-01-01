using AgentMemory.Abstractions.Options;
using AgentMemory.Scenarios;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// Wiring check for <c>--keep-mentions-judged-different</c> (B4a): the identity writer arms, and under
/// <c>--preset-evidence-selection</c> the preset arm, get <see cref="IdentityResolutionOptions.KeepMentionsJudgedDifferent"/>.
/// With no switch the identity options are the arm's own, unchanged.
/// </summary>
public sealed class PresetKeepDifferentArmTests
{
    [Fact]
    public void The_switch_is_off_in_the_library_and_in_the_preset()
    {
        new IdentityResolutionOptions().KeepMentionsJudgedDifferent.Should().BeFalse();
        new IdentityResolutionOptions().ApplyEvidenceSelection().KeepMentionsJudgedDifferent.Should().BeFalse("the preset leaves it off");
    }

    [Fact]
    public void With_no_switch_the_identity_options_are_unchanged()
    {
        var identity = new IdentityResolutionOptions().ApplyEvidenceSelection();

        PresetArm.KeepDifferent(identity, keepMentionsJudgedDifferent: false).Should().BeSameAs(identity);
        identity.Should().BeEquivalentTo(new IdentityResolutionOptions().ApplyEvidenceSelection());
    }

    [Fact]
    public void The_switch_turns_on_keep_different_and_nothing_else_of_the_identity_options_moves()
    {
        var arm = PresetArm.KeepDifferent(new IdentityResolutionOptions().ApplyEvidenceSelection(), keepMentionsJudgedDifferent: true);

        arm.KeepMentionsJudgedDifferent.Should().BeTrue();
        arm.Should().BeEquivalentTo(new IdentityResolutionOptions().ApplyEvidenceSelection(), o => o.Excluding(x => x.KeepMentionsJudgedDifferent));
    }
}
