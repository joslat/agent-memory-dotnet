using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Extraction;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

public sealed class PreviousPersonRoleTests
{
    [Fact]
    public void The_previous_role_option_defaults_off() =>
        new IdentityResolutionOptions().ConfirmPeopleByPreviousRole.Should().BeFalse();

    [Fact]
    public void An_explicit_resumption_pins_the_named_source_and_the_earlier_conversation()
    {
        const string text = "Returning to Sarah Hunt’s niece. Lucy Lowe repairs bicycles.";
        PreviousPersonRole.Read(text, "Lucy Lowe", "repairs", "bicycles").Should().BeNull();
        var parsed = PreviousPersonRole.Read(text, "Lucy Lowe", "repairs", "bicycles", allowResumption: true)!;
        parsed.RepeatedSource.Should().Be("Sarah Hunt");
        text[parsed.SubjectEnd..].Should().Be(" repairs bicycles.");
        var held = parsed.From("Sarah Hunt", new string('A', 64));
        held.Matches(text, "Lucy Lowe", "repairs", "bicycles").Should().BeTrue();
        (held with { Source = "Sarah Hyatt" }).Matches(text, "Lucy Lowe", "repairs", "bicycles").Should().BeFalse();
        (held with { PreviousContext = null }).Matches(text, "Lucy Lowe", "repairs", "bicycles").Should().BeFalse();
        (held with { Resumed = false }).Matches(text, "Lucy Lowe", "repairs", "bicycles").Should().BeFalse();
        PreviousPersonRole.ReadWithdrawal("Scratch the cars. " + text, "Lucy Lowe", "repairs", "bicycles")
            .Should().BeNull();
    }

    [Theory]
    [InlineData("That was Sarah Hunt’s niece I mentioned earlier.", true)]
    [InlineData("That is Sarah Hunt's niece I just mentioned.", true)]
    [InlineData("That’s Sarah Hunt's niece I mentioned.", true)]
    [InlineData("That was Sarah Hunt's niece.", false)]
    [InlineData("That was not Sarah Hunt's niece I mentioned.", false)]
    [InlineData("That was Sarah Hunt's niece he mentioned.", false)]
    [InlineData("That was Sarah Hunt's niece I mentioned last year.", false)]
    [InlineData("That was Sarah Hunt's other niece I mentioned.", false)]
    [InlineData("That might be Sarah Hunt's niece I mentioned.", false)]
    [InlineData("That was Sarah Hunt's colleague I mentioned.", false)]
    [InlineData("I mentioned Sarah Hunt's niece earlier.", false)]
    [InlineData("That was Lucy Lowe's niece I mentioned earlier.", false)]
    [InlineData("That was Sarah Hunt's niece I mentioned earlier?", false)]
    public void Recalling_a_named_relative_needs_an_explicit_reference_by_the_speaker(string lead, bool qualifies)
    {
        string text = lead + " Lucy Lowe repairs bicycles.";
        PreviousPersonRole.Read(text, "Lucy Lowe", "repairs", "bicycles").Should().BeNull();
        var parsed = PreviousPersonRole.Read(text, "Lucy Lowe", "repairs", "bicycles", allowResumption: true);
        if (!qualifies)
        {
            parsed.Should().BeNull();
            return;
        }
        parsed.Should().NotBeNull();
        parsed!.RepeatedSource.Should().Be("Sarah Hunt");
        parsed.Role.Should().Be("niece");
        text[parsed.SubjectEnd..].Should().Be(" repairs bicycles.");
        var evidence = parsed.From("Sarah Hunt", new string('A', 64));
        evidence.Matches(text, "Lucy Lowe", "repairs", "bicycles").Should().BeTrue();
        evidence.Matches(text, "Lucy Lowe", "repairs", "bicycles", new("earlier", true)).Should().BeFalse();
    }

    [Theory]
    [InlineData("The same niece, Lucy Lowe, repairs bicycles.")]
    [InlineData("That same niece, Lucy Lowe, repairs bicycles.")]
    [InlineData("The niece I mentioned, Lucy Lowe, repairs bicycles.")]
    [InlineData("That niece I just mentioned, Lucy Lowe, repairs bicycles.")]
    [InlineData("Lucy Lowe, that niece I mentioned, repairs bicycles.")]
    [InlineData("Lucy Lowe, the niece I just mentioned, repairs bicycles.")]
    [InlineData("Lucy Lowe, the niece we discussed, also repairs bicycles.")]
    public void Only_the_store_can_supply_the_earlier_endpoint(string text)
    {
        var relative = PreviousPersonRole.Read(text, "Lucy Lowe", "repairs", "bicycles");
        relative.Should().NotBeNull();
        relative!.Role.Should().Be("niece");
        text[..relative.SubjectEnd].Should().EndWith(",");
        var held = relative.From("Sarah Hunt", new string('A', 64));
        held.Matches(text, "Lucy Lowe", "repairs", "bicycles").Should().BeTrue();
        held.Matches(text, "Lucy Lowe", "repairs", "cars").Should().BeFalse();
        held.Matches(text, "Lucy Lowe", "repairs", "bicycles", new("target", true)).Should().BeFalse();
        (held with { CounterpartDecisionId = "other" }).Matches(text, "Lucy Lowe", "repairs", "bicycles").Should().BeFalse();
        PersonQualifier.NamedRole(text, "Lucy Lowe", "repairs", "bicycles").Should().BeNull();
    }

    [Theory]
    [InlineData("That same niece, Lucy Lowe, repairs bicycles?")]
    [InlineData("That same niece, Lucy Lowe, never repairs bicycles.")]
    [InlineData("That same niece, Lucy Lowe, says Sid Owen repairs bicycles.")]
    [InlineData("The same niece, Lucy Lowe, repairs bicycles or skis.")]
    [InlineData("Lucy Lowe, the same lawyer, repairs bicycles.")]
    [InlineData("Lucy Lowe, the niece, repairs bicycles.")]
    [InlineData("Lucy Lowe, another niece we discussed, repairs bicycles.")]
    [InlineData("Lucy Lowe, the niece I have not mentioned, repairs bicycles.")]
    [InlineData("That niece I never mentioned, Lucy Lowe, repairs bicycles.")]
    [InlineData("That niece I just mentioned. Lucy Lowe repairs bicycles.")]
    [InlineData("That niece I just mentioned, Lucy Lowe, might repair bicycles.")]
    [InlineData("A niece I just mentioned, Lucy Lowe, repairs bicycles.")]
    [InlineData("That niece I just mentioned, Sally Howe, repairs bicycles.")]
    [InlineData("The niece I mentioned, Lucy Lowe, usually repairs bicycles.")]
    [InlineData("I think that same niece, Lucy Lowe, repairs bicycles.")]
    [InlineData("That same niece, Lucy, repairs bicycles.")]
    [InlineData("Lucy Lowe, the same niece, and Ted West repairs bicycles.")]
    public void A_title_or_incomplete_statement_cannot_supply_a_reference(string text) =>
        PreviousPersonRole.Read(text, "Lucy Lowe", "repairs", "bicycles").Should().BeNull();
}
