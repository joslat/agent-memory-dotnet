using AgentMemory.Abstractions.Options;
using AgentMemory.Scenarios;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// The scenario tool's held-record-pass switches (<c>--identity-held-pass</c>, <c>--held-pass-model</c>, <c>--held-pass-effort</c>,
/// <c>--held-pass-min-candidates</c>, <c>--held-pass-decider</c>). With none of them, the run is as it was.
/// </summary>
public sealed class HeldPassFlagsTests
{
    [Fact]
    public void With_no_switch_the_pass_is_off_and_nothing_is_said()
    {
        var settings = HeldPassFlags.Parse(["--identity-validation", "--identity-place-names"]);

        settings.Enabled.Should().BeFalse();
        settings.Model.Should().BeNull();
        settings.Describe().Should().BeEmpty();
        var options = new IdentityResolutionOptions();
        settings.Apply(options);
        options.HeldRecordPass.Should().BeEquivalentTo(new HeldRecordPassOptions());
    }

    [Fact]
    public void The_switches_are_read_and_applied_to_the_identity_options()
    {
        var settings = HeldPassFlags.Parse(["--identity-held-pass", "--held-pass-model", "zai-org/GLM-5.3-Flash", "--held-pass-effort", "low",
            "--held-pass-min-candidates", "2"]);

        settings.Enabled.Should().BeTrue();
        settings.Model.Should().Be("zai-org/GLM-5.3-Flash");
        var options = new IdentityResolutionOptions();
        settings.Apply(options);
        options.HeldRecordPass.Should().BeEquivalentTo(new HeldRecordPassOptions
        {
            Enabled = true, ReasoningEffort = "low", MinCandidates = 2,
            ReaderModelId = "zai-org/GLM-5.3-Flash",
        });
        settings.Describe().Should().Contain("--identity-held-pass").And.Contain("zai-org/GLM-5.3-Flash").And.Contain("min candidates 2");
    }

    [Fact]
    public void Omit_sends_no_effort()
    {
        var settings = HeldPassFlags.Parse(["--identity-held-pass", "--held-pass-effort", "omit"]);

        var options = new IdentityResolutionOptions();
        settings.Apply(options);
        options.HeldRecordPass.ReasoningEffort.Should().BeNull();
    }

    [Theory]
    [InlineData("--held-pass-min-candidates", "0")]
    [InlineData("--held-pass-min-candidates", "x")]
    [InlineData("--held-pass-effort", "extreme")]
    public void A_bad_value_is_refused_not_ignored(string flag, string value)
    {
        FluentActions.Invoking(() => HeldPassFlags.Parse(["--identity-held-pass", flag, value])).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void A_pass_option_without_the_pass_is_refused_so_a_run_is_never_silently_the_base()
    {
        FluentActions.Invoking(() => HeldPassFlags.Parse(["--held-pass-model", "m"])).Should().Throw<ArgumentException>()
            .WithMessage("*--identity-held-pass*");
    }

    [Fact]
    public void A_flag_missing_its_value_is_refused()
    {
        FluentActions.Invoking(() => HeldPassFlags.Parse(["--identity-held-pass", "--held-pass-model"])).Should().Throw<ArgumentException>();
    }
}
