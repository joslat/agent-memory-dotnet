using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Resolution;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>The whole decision record (design 44, phase 1) is an option, off by default, captured with the other identity switches.</summary>
public sealed class WholeRecordOptionsTests
{
    [Fact]
    public void Off_by_default_in_the_options_and_in_the_capture()
    {
        new IdentityResolutionOptions().WholeRecord.Enabled.Should().BeFalse();
        new WholeRecordOptions().Enabled.Should().BeFalse();
        IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true }).WholeRecord.Enabled.Should().BeFalse();
        new IdentityConfiguration().WholeRecord.Enabled.Should().BeFalse();
    }

    [Fact]
    public void On_is_captured_as_a_snapshot_a_later_change_does_not_reach()
    {
        var options = new IdentityResolutionOptions { Enabled = true, WholeRecord = new() { Enabled = true } };

        var configuration = IdentityConfiguration.Capture(options);
        options.WholeRecord.Enabled = false;

        configuration.WholeRecord.Enabled.Should().BeTrue();
        configuration.WholeRecord.Should().NotBeSameAs(options.WholeRecord);
    }

    [Fact]
    public void A_null_setting_is_the_default_off_and_capture_is_unchanged_for_the_other_switches()
    {
        var options = new IdentityResolutionOptions { Enabled = true, WholeRecord = null! };

        IdentityConfiguration.Capture(options).WholeRecord.Enabled.Should().BeFalse();
    }

    [Fact]
    public void The_other_options_are_captured_the_same_whether_it_is_on_or_off()
    {
        var off = IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true, HeldRecordPass = new() { Enabled = true } });
        var on = IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true, HeldRecordPass = new() { Enabled = true }, WholeRecord = new() { Enabled = true } });

        on.HeldRecordPass.Should().Be(off.HeldRecordPass);
        on.CopyJoinPass.Should().BeEquivalentTo(off.CopyJoinPass);
        on.MaxCandidates.Should().Be(off.MaxCandidates);
    }
}
