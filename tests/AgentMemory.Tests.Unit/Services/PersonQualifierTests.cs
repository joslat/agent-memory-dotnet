using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Extraction;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Services;

public sealed class PersonQualifierTests
{
    private static readonly ExtractedFact Detail = new() { Subject = "Lila North", Predicate = "tends", Object = "orchids" };

    [Theory]
    [InlineData("Lila North, the cousin of Asha Bell,")]
    [InlineData("Lila North (Asha Bell's cousin)")]
    [InlineData("Lila North (the cousin of Asha Bell)")]
    [InlineData("Lila North, who is Asha Bell’s cousin,")]
    [InlineData("Lila North, who is the cousin of Asha Bell,")]
    [InlineData("Lila North — Asha Bell's cousin —")]
    [InlineData("Lila North—the cousin of Asha Bell—")]
    [InlineData("The cousin of Asha Bell, Lila North,")]
    public void The_identifying_description_names_the_subject_and_retains_its_end(string actor)
    {
        var parsed = PersonQualifier.Parse($"{actor} now tends orchids.", Detail, 256);
        parsed!.ByRole.Should().Be(new PersonQualifier.RoleReference("Asha Bell", "cousin", "tends", "orchids", actor.Length));
    }

    [Theory]
    [InlineData("Lila North, who was Asha Bell's cousin,")]
    [InlineData("Lila North, who is not Asha Bell's cousin,")]
    [InlineData("Lila North, who might be Asha Bell's cousin,")]
    [InlineData("Another Lila North, the cousin of Asha Bell,")]
    [InlineData("Lila North (another cousin of Asha Bell)")]
    [InlineData("Lila North (Asha Bell's cousin) or Mila West")]
    [InlineData("Lila North (Asha Bell's cousin), but Jess Reed")]
    [InlineData("Asha Bell (Lila North's cousin)")]
    [InlineData("Asha Bell, the cousin of Lila North,")]
    [InlineData("Lila North (Asha Bell’s cousin’s friend)")]
    [InlineData("Lila North (Asha Bell’s agency)")]
    [InlineData("Lila North (Lila North’s cousin)")]
    [InlineData("Lila North, the cousin of Asha Bell")]
    [InlineData("Lila North — Asha Bell’s cousin)")]
    [InlineData("Lila North, the cousin of Asha Bell, never")]
    [InlineData("Lila North, the cousin of Asha Bell, who")]
    [InlineData("If Lila North, the cousin of Asha Bell,")]
    [InlineData("Lila North is the cousin of Asha Bell, who")]
    public void An_unproven_description_cannot_identify_the_actor(string actor) =>
        PersonQualifier.Parse($"{actor} tends orchids.", Detail, 256).Should().BeNull();

    [Theory]
    [InlineData("Lila North met Asha Bell. She tends orchids.", true)]
    [InlineData("Asha Bell met Lila North. She tends orchids.", true)]
    [InlineData("Lila North met Asha Bell. Lila North tends orchids.", false)]
    [InlineData("Lila North paints signs. She tends orchids.", false)]
    [InlineData("My neighbor is Lila North. She tends orchids.", false)]
    [InlineData("Lila North, my neighbor, liked London. She tends orchids.", false)]
    [InlineData("Lila North met Al. Someone tends orchids.", false)]
    [InlineData("Asha Bell tends orchids. Lila North tends orchids.", true)]
    [InlineData("Lila North paints signs. Nora Lila North tends orchids.", true)]
    [InlineData("Asha Bell tends orchids weekly. Lila North attends classes.", true)]
    [InlineData("Lila North tends orchids. Lila North tends orchidstalks.", false)]
    public void Competing_full_names_and_pronouns_have_different_evidence_from_a_lone_mention(string text, bool conflict) =>
        PersonQualifier.ConflictingAction(text, Detail.Subject, [Detail]).Should().Be(conflict);

    [Fact]
    public void One_three_part_name_does_not_create_two_possible_people()
    {
        var detail = Detail with { Subject = "Lila May North" };
        PersonQualifier.ConflictingAction("Lila May North paints. She tends orchids.", detail.Subject, [detail]).Should().BeFalse();
    }

    [Theory]
    [InlineData("Lila North sings. Mara Dean tends orchids.", true)]
    [InlineData("Lila North sings. Mara Dean also tends orchids.", true)]
    [InlineData("Lila North sings with Mara Dean, who tends orchids.", true)]
    [InlineData("Lila North’s manager tends orchids.", true)]
    [InlineData("Lila North tends orchids. Mara Dean tends orchids.", true)]
    [InlineData("Mara Dean sings. Lila North tends orchids.", false)]
    [InlineData("Mara Dean sings and Lila North also tends orchids.", false)]
    [InlineData("Lila North tends orchids. Mara Dean waters mint.", false)]
    [InlineData("Lila North, who weaves scarves, also tends orchids.", false)]
    public void A_full_name_reference_cannot_transfer_another_named_persons_action(string text, bool conflict) =>
        PersonQualifier.ConflictingAction(text, Detail.Subject, [Detail]).Should().Be(conflict);

    [Fact]
    public void A_short_writer_quote_cannot_conceal_an_explicit_change_of_actor()
    {
        const string text = "Lila North weaves scarves. Mara Dean tends orchids.";
        var detail = Detail with { SourceQuoteStart = text.IndexOf("tends", StringComparison.Ordinal), SourceQuoteEnd = text.Length };
        var first = Detail with { Predicate = "weaves", Object = "scarves" };
        PersonQualifier.ConflictingAction(text, Detail.Subject, [first, detail]).Should().BeTrue();
        PersonQualifier.ConflictingAction(text, Detail.Subject, [first, detail with { Subject = "Mara Dean" }]).Should().BeFalse();
    }

    [Fact]
    public void A_name_only_quote_cannot_support_an_action_outside_the_quote()
    {
        const string text = "Lila North weaves scarves. Mara Dean tends orchids.";
        var detail = Detail with { SourceQuoteStart = 0, SourceQuoteEnd = Detail.Subject.Length };
        PersonQualifier.ConflictingAction(text, Detail.Subject, [detail]).Should().BeTrue();
    }

    [Theory]
    [InlineData("Lila North weaves scarves.", true)]
    [InlineData("Lila North weaves scarves", true)]
    [InlineData("Maya Hall's coach is Lila North. Lila North weaves scarves.", true)]
    [InlineData("Lila North weaves scarves. Maya Hall's coach is Lila North.", true)]
    [InlineData("Lila North is Maya Hall’s coach. Lila North weaves scarves.", true)]
    [InlineData("The coach of Maya Hall is Lila North. Lila North weaves scarves", true)]
    [InlineData("Lila North is the coach of Maya Hall.\nLila North weaves scarves.", true)]
    [InlineData("Maya Hall's coach is Lila North, who weaves scarves.", true)]
    [InlineData("Lila North is Maya Hall’s coach and weaves scarves.", true)]
    [InlineData("Lila North is the coach of Maya Hall and weaves scarves.", true)]
    [InlineData("Maya Hall has a coach named Lila North who weaves scarves.", true)]
    [InlineData("Maya Hall has a coach called Lila North, who weaves scarves.", true)]
    [InlineData("Maya Hall's coach, Lila North, weaves scarves.", true)]
    [InlineData("Lila North, Maya Hall's coach, weaves scarves.", true)]
    [InlineData("Lila North is the coach of Maya Hall, who weaves scarves.", false)]
    [InlineData("Lila North is Maya Hall's coach and Theo Wood weaves scarves.", false)]
    [InlineData("Maya Hall's coach is Lila North, who weaves scarves or hats.", false)]
    [InlineData("Maya Hall's coach is Lila North, who seldom weaves scarves.", false)]
    [InlineData("If Maya Hall's coach is Lila North, who weaves scarves.", false)]
    [InlineData("Lila North is Not Maya Hall’s coach and weaves scarves.", false)]
    [InlineData("Imagine Maya Hall’s coach is Lila North, who weaves scarves.", false)]
    [InlineData("Lila North is Lila North’s coach and weaves scarves.", false)]
    [InlineData("Maya Hall's coach is Lila North, who weaves scarves. This is false.", false)]
    [InlineData("Maya Hall's coach is Lila North, who weaves scarves?", false)]
    [InlineData("Maya Hall's coach is Lila North, who weaves scarves if paid.", false)]
    [InlineData("Maya Hall's coach is Lila North, who will not weave scarves.", false)]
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
    [InlineData("Lila North who weaves scarves tends orchids.")]
    [InlineData("The Lila North who weaves scarves also tends orchids.")]
    [InlineData("Lila North, the one who weaves scarves, also tends orchids.")]
    [InlineData("Lila North, the person who weaves scarves, tends orchids.")]
    [InlineData("The one who weaves scarves, Lila North, tends orchids.")]
    [InlineData("The person who weaves scarves, Lila North, tends orchids.")]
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
    [InlineData("A different Lila North who weaves scarves tends orchids.")]
    [InlineData("Another Lila North, the one who weaves scarves, tends orchids.")]
    [InlineData("The other person who weaves scarves, Lila North, tends orchids.")]
    [InlineData("The person who weaves scarves, not Lila North, tends orchids.")]
    [InlineData("Lila North, the one who weaves scarves, might tend orchids.")]
    [InlineData("The Lila North who weaves scarves or hats tends orchids.")]
    [InlineData("Do you remember whether Lila North weaves scarves? She tends orchids.")]
    [InlineData("Does Lila North, the one who weaves scarves, tend orchids?")]
    [InlineData("Remember Lila North, who weaves scarves? Joan Ward tends orchids.")]
    [InlineData("Do you remember Lila North, who weaves scarves? Perhaps she tends orchids.")]
    [InlineData("Lila North is not the one who weaves scarves. She tends orchids.")]
    [InlineData("Lila North is the one who weaves scarves. Her friend tends orchids.")]
    [InlineData("The one who weaves scarves is Lila North. She no longer tends orchids.")]
    [InlineData("The one who weaves scarves is Lila North. She tends orchids?")]
    [InlineData("Remember Lila North, who mentors my sister? She tends orchids.")]
    [InlineData("Remember Lila North, who weaves scarves? She also tends orchids.")]
    [InlineData("Do you remember Lila North, the one who weaves scarves? She tends orchids.")]
    [InlineData("Lila North is the one who weaves scarves. She tends orchids.")]
    [InlineData("The one who weaves scarves is Lila North. She tends orchids.")]
    [InlineData("Lila North is the one who coaches my niece. She tends orchids.")]
    [InlineData("The one who mentors her boss is Lila North. She tends orchids.")]
    [InlineData("Do you remember Lila North, who visits a florist? She tends orchids.")]
    public void An_ambiguous_or_incomplete_statement_cannot_supply_a_qualifier(string source)
    {
        PersonQualifier.Parse(source, Detail, 256).Should().BeNull();
    }
}
