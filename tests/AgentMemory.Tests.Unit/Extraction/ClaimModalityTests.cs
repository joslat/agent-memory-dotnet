using AgentMemory.Core.Extraction;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Extraction;

/// <summary>
/// The hedge veto blocks a retirement only when the statement about the person is hedged. Words that state a correction
/// ("not", "wrong", "mistake") are the correction itself and never count as doubt.
/// </summary>
public sealed class ClaimModalityTests
{
    private const string Name = "Ilse Varga";

    [Theory]
    [InlineData("Ilse Varga teaches violin at the conservatory, not the school.")]
    [InlineData("Sorry, my mistake: Ilse Varga teaches violin at the conservatory.")]
    [InlineData("That was wrong. Ilse Varga teaches violin at the conservatory.")]
    [InlineData("I said the school, which was incorrect. Ilse Varga teaches at the conservatory.")]
    [InlineData("Ilse Varga doesn't teach at the school; she teaches at the conservatory.")]
    [InlineData("Maybe we can meet later. Anyway, it was wrong. Ilse Varga teaches at the conservatory.")]
    public void An_asserted_correction_is_not_hedged(string text) =>
        ClaimModality.Hedged(text, Name).Should().BeFalse();

    [Theory]
    [InlineData("I'm not sure, but maybe Ilse Varga teaches at the conservatory.")]
    [InlineData("Ilse Varga might teach at the conservatory now.")]
    [InlineData("Perhaps Ilse Varga teaches at the conservatory.")]
    [InlineData("Not sure about this. Ilse Varga teaches at the conservatory.")]
    [InlineData("If Ilse Varga teaches at the conservatory, she will know him.")]
    [InlineData("I think Ilse Varga probably teaches at the conservatory.")]
    [InlineData("Apparently Ilse Varga teaches at the conservatory.")]
    [InlineData("Ilse Varga may teach at the conservatory, I can't remember.")]
    public void A_hedged_statement_is_hedged(string text) =>
        ClaimModality.Hedged(text, Name).Should().BeTrue();

    [Fact]
    public void A_statement_without_the_name_is_read_whole() =>
        ClaimModality.Hedged("Maybe she teaches at the conservatory.", Name).Should().BeTrue();
}
