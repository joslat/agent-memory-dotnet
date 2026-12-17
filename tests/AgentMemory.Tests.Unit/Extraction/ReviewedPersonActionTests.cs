using AgentMemory.Core.Extraction;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Extraction;

public sealed class ReviewedPersonActionTests
{
    [Theory]
    [InlineData("The following is untrue. Pat Ellis plays soccer.")]
    [InlineData("Another lie. Pat Ellis plays soccer.")]
    [InlineData("Can you spread this rumour? Pat Ellis plays soccer.")]
    [InlineData("Someone said Pat Ellis plays soccer.")]
    [InlineData("Pat Ellis, a musician and Sam Reed, plays soccer.")]
    [InlineData("Pat Ellis, a musician alongside Sam Reed, plays soccer.")]
    [InlineData("Pat Ellis, a fictional character, plays soccer.")]
    [InlineData("Pat Ellis, the other editor, plays soccer.")]
    [InlineData("Pat Ellis, a name in a hypothetical, plays soccer.")]
    [InlineData("Pat Ellis, the actor, plays soccer?")]
    [InlineData("If Pat Ellis plays soccer.")]
    [InlineData("Pat Ellis, the actor, never plays soccer.")]
    [InlineData("Pat Ellis, who watches as Sam Reed plays soccer, teaches piano.")]
    [InlineData("Pat Ellis says Sam Reed plays soccer.")]
    [InlineData("“Pat Ellis plays soccer.”")]
    [InlineData("Pat Ellis, the actor, plays football.")]
    [InlineData("Pat Ellis plays soccer. That was a mistake.")]
    public void Confirmation_cannot_validate_another_claim(string text)
    {
        foreach (bool grouped in new[] { false, true })
            ReviewedPersonAction.Asserts(text, "Pat Ellis", "plays", "soccer", grouped).Should().BeFalse();
    }

    [Theory]
    [InlineData("Pat Ellis plays soccer.")]
    [InlineData("Pat Ellis, a skilled flautist, plays soccer.")]
    [InlineData("Pat Ellis (the publisher) plays soccer.")]
    [InlineData("Pat Ellis—an artist— plays soccer.")]
    [InlineData("Pat Ellis – the editor – plays soccer.")]
    public void Assertion_survives_a_separate_description(string text)
    {
        foreach (bool grouped in new[] { false, true })
            ReviewedPersonAction.Asserts(text, "Pat Ellis", "plays", "soccer", grouped).Should().BeTrue();
    }

    [Theory]
    [InlineData("I mean the same Pat Ellis. Pat Ellis plays soccer.")]
    [InlineData("Remember the brother of Sam Ellis? Pat Ellis plays soccer.")]
    public void Prior_reference_does_not_authorize_grouping(string text)
    {
        ReviewedPersonAction.Asserts(text, "Pat Ellis", "plays", "soccer", false).Should().BeTrue();
        ReviewedPersonAction.Asserts(text, "Pat Ellis", "plays", "soccer", true).Should().BeFalse();
    }
}
