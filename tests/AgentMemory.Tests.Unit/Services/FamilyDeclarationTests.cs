using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Extraction;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Services;

public sealed class FamilyDeclarationTests
{
    [Fact]
    public void Family_declarations_default_off() =>
        new IdentityResolutionOptions().ConfirmPeopleByFamilyDeclaration.Should().BeFalse();

    [Theory]
    [InlineData("Drew Lane is Bo York's cousin.")]
    [InlineData("Drew Lane is the cousin of Bo York.")]
    [InlineData("Bo York’s cousin is Drew Lane.")]
    [InlineData("The cousin of Bo York is Drew Lane.")]
    public void Exactly_one_family_relationship_has_a_direction(string first)
    {
        PersonQualifier.DeclaresFamily(first, "Bo York", "cousin", "Drew Lane").Should().BeTrue();
        PersonQualifier.DeclaresFamily(first, "Drew Lane", "cousin", "Bo York").Should().BeFalse();
    }

    [Theory]
    [InlineData("Probably Drew Lane is Bo York's cousin.", "Bo York", "cousin", "Probably Drew Lane")]
    [InlineData("Presumably Bo York's cousin is Drew Lane.", "Presumably Bo York", "cousin", "Drew Lane")]
    [InlineData("Drew Lane is Bo York's coach.", "Bo York", "coach", "Drew Lane")]
    [InlineData("Drew Lane is Drew Lane's cousin.", "Drew Lane", "cousin", "Drew Lane")]
    [InlineData("Drew Lane is Bo York's cousin?", "Bo York", "cousin", "Drew Lane")]
    [InlineData("Drew Lane is Bo York's cousin. No.", "Bo York", "cousin", "Drew Lane")]
    [InlineData("Drew Lane is not Bo York's cousin.", "Bo York", "cousin", "Drew Lane")]
    [InlineData("Drew Lane is Bo York's former cousin.", "Bo York", "cousin", "Drew Lane")]
    public void A_triple_cannot_override_the_sentence(string text, string source, string role, string actor) =>
        PersonQualifier.DeclaresFamily(text, source, role, actor).Should().BeFalse();
}
