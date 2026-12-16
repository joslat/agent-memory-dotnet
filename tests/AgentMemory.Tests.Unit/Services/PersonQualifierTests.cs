using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Extraction;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Services;

public sealed class PersonQualifierTests
{
    private static readonly ExtractedFact Detail = new() { Subject = "Lila North", Predicate = "tends", Object = "orchids" };

    [Theory]
    [InlineData("Lila North weaves scarves.", true)]
    [InlineData("Lila North weaves scarves", true)]
    [InlineData("Maya Hall's coach is Lila North. Lila North weaves scarves.", true)]
    [InlineData("Lila North weaves scarves. Maya Hall's coach is Lila North.", true)]
    [InlineData("Lila North is Maya Hall’s coach. Lila North weaves scarves.", true)]
    [InlineData("The coach of Maya Hall is Lila North. Lila North weaves scarves", true)]
    [InlineData("Lila North is the coach of Maya Hall.\nLila North weaves scarves.", true)]
    [InlineData("Imagine Maya Hall's coach is Lila North. Lila North weaves scarves.", false)]
    [InlineData("Lila North is Not Maya Hall's coach. Lila North weaves scarves.", false)]
    [InlineData("Lila North is Never Maya Hall's coach. Lila North weaves scarves.", false)]
    [InlineData("Lila North is the coach of Not Maya Hall. Lila North weaves scarves.", false)]
    [InlineData("What If Maya Hall's coach is Lila North. Lila North weaves scarves.", false)]
    [InlineData("Suppose Maya Hall's coach is Lila North. Lila North weaves scarves.", false)]
    [InlineData("If Maya Hall's coach is Lila North. Lila North weaves scarves.", false)]
    [InlineData("Maybe Maya Hall's coach is Lila North. Lila North weaves scarves.", false)]
    [InlineData("Lila North weaves scarves. Allegedly Maya Hall's coach is Lila North.", false)]
    [InlineData("Lila North weaves scarves. That is untrue.", false)]
    [InlineData("Lila North weaves scarves. Maya Hall's coach is Lina North.", false)]
    [InlineData("Lila North weaves scarves. Maya Hall's coach is Lila North?", false)]
    [InlineData("Maya Hall's coach is Lila North.Lila North weaves scarves.", false)]
    [InlineData("Maya Hall's coach is Lila North. Lila North never weaves scarves.", false)]
    [InlineData("Maya Hall's coach is Lila North. Lila North weaves scarves?", false)]
    [InlineData("Maya Hall's coach is Lila North. \"Lila North weaves scarves.\"", false)]
    [InlineData("Maya Hall's coach is Lila North. Lila North weaves scarves. That was a joke.", false)]
    public void The_prior_action_must_be_a_whole_affirmative_statement(string text, bool supported)
    {
        PersonQualifier.Supports(text, "Lila North", "weaves", "scarves").Should().Be(supported);
    }

    [Theory]
    [InlineData("Lila North, who weaves scarves, also tends orchids.")]
    [InlineData("Lila North (who weaves scarves) tends orchids.")]
    [InlineData("The same Lila North who weaves scarves now tends orchids.")]
    public void The_earlier_action_is_separate_from_the_new_assertion(string source)
    {
        PersonQualifier.Parse(source, Detail, 256).Should().Be(new PersonQualifier("weaves", "scarves", 256 - source.Length));
        PersonQualifier.Parse(source, Detail, source.Length).Should().BeNull();
    }

    [Theory]
    [InlineData("Lila North tends orchids.")]
    [InlineData("Another Lila North, who weaves scarves, tends orchids.")]
    [InlineData("Lila North, who never weaves scarves, tends orchids.")]
    [InlineData("Lila North, who weaves no scarves, tends orchids.")]
    [InlineData("If Lila North, who weaves scarves, tends orchids.")]
    [InlineData("Lila North, who weaves scarves, tends orchids?")]
    [InlineData("Lila North, who weaves scarves, maybe tends orchids.")]
    [InlineData("Lila North, who weaves scarves, says she tends orchids.")]
    [InlineData("Lila North, who tends orchids, tends orchids.")]
    [InlineData("Lila North, who weaves scarves, and Ali King tends orchids.")]
    [InlineData("Lila North, who weaves scarves or hats, tends orchids.")]
    [InlineData("Lila North (the one who weaves scarves) tends orchids. That is untrue.")]
    public void An_ambiguous_or_incomplete_statement_cannot_supply_a_qualifier(string source)
    {
        PersonQualifier.Parse(source, Detail, 256).Should().BeNull();
    }
}
