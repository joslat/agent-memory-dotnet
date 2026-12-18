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

    [Theory]
    [InlineData("I'm not sure it was the same Ilse Varga.")]
    [InlineData("Not the same Ilse Varga, though. She teaches violin.")]
    [InlineData("It was someone else, not Ilse Varga, who teaches violin.")]
    [InlineData("Ilse Varga, or was it her cousin, teaches violin.")]
    [InlineData("I may have mixed them up. Ilse Varga teaches violin.")]
    public void Doubt_about_who_is_meant_is_read_as_identity_doubt(string text) =>
        ClaimModality.DoubtsIdentity(text, Name).Should().BeTrue();

    [Theory]
    [InlineData("Ilse Varga teaches violin, not cello.")]
    [InlineData("Sorry, my mistake: Ilse Varga teaches violin.")]
    [InlineData("The Ilse Varga I mentioned teaches violin.")]
    [InlineData("That same coach, Ilse Varga, teaches violin.")]
    [InlineData("I was wrong earlier. Ilse Varga teaches violin.")]
    public void A_plain_or_corrected_statement_does_not_doubt_the_person(string text) =>
        ClaimModality.DoubtsIdentity(text, Name).Should().BeFalse();

    [Fact]
    public void A_statement_without_the_name_is_read_whole() =>
        ClaimModality.Hedged("Maybe she teaches at the conservatory.", Name).Should().BeTrue();
}
