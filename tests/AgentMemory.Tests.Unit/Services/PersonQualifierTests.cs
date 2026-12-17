using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Extraction;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Services;

public sealed class PersonQualifierTests
{
    private static readonly ExtractedFact Detail = new() { Subject = "Lila North", Predicate = "tends", Object = "orchids" };

    [Fact]
    public void Embedded_action_requires_both_citation_boundaries_and_cannot_be_an_introduction()
    {
        const string text = "Lila North, who tends orchids, is the niece of Max Young.";
        var cue = PersonQualifier.RelativeClause(text, Detail.Subject, Detail.Predicate, Detail.Object)!;
        cue.Source.Should().Be("Max Young");
        cue.Role.Should().Be("niece");
        text[..cue.SubjectEnd].Should().Be(Detail.Subject);
        text[cue.SubjectEnd..cue.ClauseEnd].Should().Be(", who tends orchids");
        cue.Matches(text, Detail.Subject, Detail.Predicate, Detail.Object).Should().BeTrue();
        (cue with { ClauseEnd = cue.ClauseEnd - 1 }).Matches(text, Detail.Subject, Detail.Predicate, Detail.Object).Should().BeFalse();
        (cue with { Source = "Sam Wade" }).Matches(text, Detail.Subject, Detail.Predicate, Detail.Object).Should().BeFalse();
        cue.Matches(text, Detail.Subject, "paints", Detail.Object).Should().BeFalse();
        PersonQualifier.NamedRole(text, Detail.Subject, Detail.Predicate, Detail.Object).Should().BeNull();
        PersonQualifier.TryPriorAssertion(text, Detail.Subject, Detail.Predicate, Detail.Object, out _).Should().BeFalse();
        PersonQualifier.DescribedIntroduction(text, Detail.Subject, Detail.Predicate, Detail.Object).Should().BeNull();
    }

    [Theory]
    [InlineData("Lila North, who tends orchids, is a niece of Max Young.")]
    [InlineData("Lila North, who tends orchids, is the niece of Lila North Rose.")]
    [InlineData("Lila North, who drinks salt water, is the niece of Salt Water.", "drinks", "salt water")]
    [InlineData("Lila North, who tends lila north, is the niece of Max Young.", "tends", "lila north")]
    [InlineData("Lila North, who tends orchids, is the niece of Max Young?")]
    [InlineData("Lila North, who tends orchids, is the niece of Max Young. Or is she?")]
    [InlineData("Lila North, who tends orchids, is the niece of Max Young and Joe Hart.")]
    [InlineData("Lila North, who tends orchids, is the manager of Max Young.")]
    [InlineData("Lila North, who never tends orchids, is the niece of Max Young.")]
    [InlineData("Lila North, who tends no orchids, is the niece of Max Young.", "tends", "no orchids")]
    [InlineData("Lila North, who tends orchids too, is the niece of Max Young.", "tends", "orchids too")]
    [InlineData("Lila North, who claims responsibility, is the niece of Max Young.", "claims", "responsibility")]
    [InlineData("Max Young, who tends orchids, is the uncle of Lila North.")]
    public void Embedded_action_must_be_an_exact_unqualified_return(string text, string predicate = "tends", string value = "orchids")
    {
        PersonQualifier.RelativeClause(text, Detail.Subject, predicate, value).Should().BeNull();
    }

    [Theory]
    [InlineData("orchids too")]
    [InlineData("orchids also")]
    [InlineData("orchids additionally")]
    [InlineData("orchids as well")]
    [InlineData("orchids perhaps")]
    [InlineData("orchids maybe")]
    public void An_addition_or_uncertainty_is_not_part_of_the_object_to_correct(string value)
    {
        string text = $"I was wrong about what she tends. Lila North, Maya Hall's aunt, tends {value}.";
        WriterRevision.ReadRole(text, Detail.Subject, Detail.Predicate, value, true).Should().BeNull();
        WriterRevision.ReadRole($"Correction: Lila North, Maya Hall's aunt, tends {value}.",
            Detail.Subject, Detail.Predicate, value, true).Should().BeNull();
    }

    [Theory]
    [InlineData("I got what she tends wrong.")]
    [InlineData("I was mistaken about what she tends.")]
    [InlineData("I was wrong about what she tends.")]
    [InlineData("I mixed up what she tends.")]
    public void A_self_correction_describes_the_activity_but_cannot_supply_an_actor(string lead)
    {
        string text = $"{lead} Lila North, Maya Hall's aunt, tends orchids.";
        var claim = WriterRevision.ReadRole(text, Detail.Subject, Detail.Predicate, Detail.Object, true);
        claim.Should().NotBeNull();
        claim!.Source.Should().Be("Maya Hall");
        claim.Role.Should().Be("aunt");
        text[claim.SubjectEnd..].Should().Be(" tends orchids.");
        claim.Matches(text, Detail.Subject, Detail.Predicate, Detail.Object, new("old", true)).Should().BeTrue();
        claim.Matches(text, Detail.Subject, Detail.Predicate, Detail.Object, new("old", false)).Should().BeFalse();
        WriterRevision.ReadRole($"{lead} Lila North tends orchids.", Detail.Subject, "tends", "orchids", true).Should().BeNull();
        WriterRevision.ReadRole($"{lead} She tends orchids.", Detail.Subject, "tends", "orchids", true).Should().BeNull();
    }

    [Theory]
    [InlineData("I was wrong about what she sells. Lila North, Maya Hall's aunt, tends orchids.")]
    [InlineData("I wasn't wrong about what she tends. Lila North, Maya Hall's aunt, tends orchids.")]
    [InlineData("I mixed up what she tends. Lila North, Maya Hall's aunt, also tends orchids.")]
    [InlineData("I mixed up what she tends. Lila North, Maya Hall's aunt, might tend orchids.")]
    [InlineData("I mixed up what she tends. Lila North, Maya Hall's coach, tends orchids.")]
    [InlineData("I mixed up what she tends. Lila North, Maya Hall's aunt, tends orchids?")]
    [InlineData("I mixed up what she tends. Lila North, Maya Hall's aunt, tends orchids")]
    [InlineData("I mixed up what she tends. “Lila North, Maya Hall's aunt, tends orchids.”")]
    [InlineData("I mixed up what she tends. Lila North, Maya Hall's aunt, tends orchids. Perhaps.")]
    [InlineData("I mixed up what she tends. Lila North, Maya Hall's aunt, now tends orchids.")]
    [InlineData("Maybe I mixed up what she tends. Lila North, Maya Hall's aunt, tends orchids.")]
    [InlineData("If I mixed up what she tends. Lila North, Maya Hall's aunt, tends orchids.")]
    [InlineData("I mixed up what Vera Gold tends. Lila North, Maya Hall's aunt, tends orchids.")]
    public void A_correction_must_apply_to_the_named_subject_and_the_exact_activity(string text) =>
        WriterRevision.ReadRole(text, Detail.Subject, Detail.Predicate, Detail.Object, true).Should().BeNull();

    [Theory]
    [InlineData("Lila North, a sister of Maya Hall, tends orchids.", "sister")]
    [InlineData("Lila North (an aunt of Maya Hall) tends orchids.", "aunt")]
    [InlineData("Lila North, who is a cousin of Maya Hall, tends orchids.", "cousin")]
    [InlineData("An aunt of Maya Hall, Lila North, tends orchids.", "aunt")]
    public void An_indefinite_relative_can_be_introduced_but_cannot_identify_a_return(string text, string relation)
    {
        PersonQualifier.DescribedIntroduction(text, Detail.Subject, Detail.Predicate, Detail.Object)
            .Should().Be(("Maya Hall", relation));
        PersonQualifier.DescribedIntroduction(text, "Maya Hall", Detail.Predicate, Detail.Object).Should().BeNull();
        PersonQualifier.NamedRole(text, Detail.Subject, Detail.Predicate, Detail.Object).Should().BeNull();
        PersonQualifier.Parse(text, Detail, 4096).Should().BeNull();
        WriterRevision.ReadRole("Correction: " + text, Detail.Subject, Detail.Predicate, Detail.Object, true)
            .Should().BeNull();
    }

    [Theory]
    [InlineData("Lila North, another sister of Maya Hall, tends orchids.")]
    [InlineData("Lila North, a former sister of Maya Hall, tends orchids.")]
    [InlineData("Lila North, a coach of Maya Hall, tends orchids.")]
    [InlineData("Lila North, a aunt of Maya Hall, tends orchids.")]
    [InlineData("Lila North, an sister of Maya Hall, tends orchids.")]
    [InlineData("Lila North, not an aunt of Maya Hall, tends orchids.")]
    [InlineData("Lila North, an aunt of Maya Hall or Ella Thorpe, tends orchids.")]
    [InlineData("Lila North, an aunt of Maya Hall, perhaps tends orchids.")]
    [InlineData("Lila North, an aunt of Maya Hall, tends orchids?")]
    [InlineData("Lila North, an aunt of Maya Hall, says Tom Lake tends orchids.")]
    [InlineData("Lila North, an aunt of Maya Hall, tends orchids. She does not.")]
    [InlineData("Lila North, a cousin of Lila North, tends orchids.")]
    public void An_indefinite_introduction_still_requires_two_people_and_a_whole_family_assertion(string text) =>
        PersonQualifier.DescribedIntroduction(text, Detail.Subject, Detail.Predicate, Detail.Object).Should().BeNull();

    [Theory]
    [InlineData("mother", "daughter", true)]
    [InlineData("mum", "son", true)]
    [InlineData("mother", "parent", false)]
    [InlineData("niece", "uncle", true)]
    [InlineData("niece", "sister", false)]
    [InlineData("brother", "sister", true)]
    [InlineData("grandson", "grandmother", true)]
    [InlineData("grandson", "mother", false)]
    public void The_prior_role_must_fit_the_direction_of_the_later_description(string said, string stored, bool fits)
    {
        string text = $"Lila North, whose {said} is Maya Hall, tends orchids.";
        var cue = ReciprocalPersonRole.Read(text, Detail.Subject, Detail.Predicate, Detail.Object, "mention")!;
        cue.Supports(stored).Should().Be(fits);
        cue.PriorSpellings().Contains(stored).Should().Be(fits);
        cue.Matches(text, Detail.Subject, Detail.Predicate, "roses").Should().BeFalse();
    }

    [Theory]
    [InlineData("Lila North, whose parents is Maya Hall, tends orchids.")]
    [InlineData("Lila North, whose mother is Lila North, tends orchids.")]
    [InlineData("Lila North, whose mother is Maya Hall or Vera Lane, tends orchids.")]
    [InlineData("Lila North, whose mother is Maya Hall, may tend orchids.")]
    [InlineData("Lila North, whose neighbor is Maya Hall, tends orchids.")]
    [InlineData("If Lila North, whose mother is Maya Hall, tends orchids.")]
    public void Speculation_and_ambiguous_relationships_cannot_supply_a_reciprocal_reference(string text) =>
        ReciprocalPersonRole.Read(text, Detail.Subject, Detail.Predicate, Detail.Object, "mention").Should().BeNull();

    [Fact]
    public void An_existing_role_receipt_keeps_the_same_serialized_shape()
    {
        var role = new PersonQualifier.RoleReference("Maya Hall", "sister", "tends", "orchids", 7);
        System.Text.Json.JsonSerializer.Serialize(role).Should().Be(
            """{"Source":"Maya Hall","Role":"sister","Predicate":"tends","Value":"orchids","SubjectEnd":7}""");
    }

    [Theory]
    [InlineData("Lila North (Maya Hall’s coach) tends orchids.")]
    [InlineData("The coach of Maya Hall — Lila North — tends orchids.")]
    [InlineData("As Maya Hall's coach, Lila North tends orchids.")]
    [InlineData("Lila North, who is the coach of Maya Hall, tends orchids.")]
    public void A_directed_description_can_support_an_explicit_role_return_only(string text)
    {
        PersonQualifier.DescribedIntroduction(text, Detail.Subject, Detail.Predicate, Detail.Object)
            .Should().Be(("Maya Hall", "coach"));
        PersonQualifier.Supports(text, Detail.Subject, Detail.Predicate, Detail.Object).Should().BeFalse();
        PersonQualifier.DescribedIntroduction(text, "Maya Hall", Detail.Predicate, Detail.Object).Should().BeNull();
        PersonQualifier.DescribedIntroduction(text, Detail.Subject, Detail.Predicate, "roses").Should().BeNull();
    }

    [Theory]
    [InlineData("Lila North (Maya Hall’s coach) still tends orchids.")]
    [InlineData("Lila North (Maya Hall’s coach) tends orchids?")]
    [InlineData("Lila North (Maya Hall’s coach) tends orchids. That is untrue.")]
    [InlineData("Lila North — the coach of Líla North — tends orchids.")]
    [InlineData("Lila North (Maya Hall’s former coach) tends orchids.")]
    [InlineData("Lila North (Maya Hall’s coach) might tend orchids.")]
    [InlineData("Lila North (Maya Hall’s coach) says Vera Hill tends orchids.")]
    [InlineData("Lila North (Maya Hall’s coach) tends orchids occasionally.")]
    [InlineData("Another Lila North (Maya Hall’s coach) tends orchids.")]
    [InlineData("Lila North (Vera Lila North's coach) tends orchids.")]
    public void Earlier_evidence_requires_the_entire_literal_activity_and_two_distinct_people(string text) =>
        PersonQualifier.DescribedIntroduction(text, Detail.Subject, Detail.Predicate, Detail.Object).Should().BeNull();

    [Theory]
    [InlineData("Vera Lake's sister Lila North tends orchids.")]
    [InlineData("Vera Lake’s sister, Lila North, tends orchids.")]
    public void The_repeat_receipt_keeps_exactly_one_shared_name(string text)
    {
        var fragment = new IdentitySourceFragment { SourceId = "later", Text = text, OriginIds = ["later"] };
        var role = PersonQualifier.NamedRole(text, Detail.Subject, Detail.Predicate, Detail.Object)!;
        int start = text.IndexOf(Detail.Subject, StringComparison.Ordinal);
        var claim = new RoleAssertion(2, "source", fragment.SourceId, 0, start + Detail.Subject.Length, 1, 1)
            { ActionQuoteStart = start, ActionQuoteEnd = text.Length };
        claim.Covers(fragment, Detail.Subject, role).Should().BeTrue();
        foreach (var other in new[]
        {
            claim with { Version = 1 }, claim with { Version = 3 }, claim with { QuoteStart = 1 },
            claim with { ActionQuoteStart = null }, claim with { ActionQuoteEnd = null },
            claim with { ActionQuoteEnd = text.Length - 1 }, claim with { MessageId = "earlier" }
        }) other.Covers(fragment, Detail.Subject, role).Should().BeFalse();
        for (int i = -1; i <= text.Length + 1; i++)
        {
            (claim with { QuoteEnd = i }).Covers(fragment, Detail.Subject, role).Should().Be(i == claim.QuoteEnd);
            (claim with { ActionQuoteStart = i }).Covers(fragment, Detail.Subject, role).Should().Be(i == start);
        }
        (claim with { Version = 1, QuoteEnd = text.Length, ActionQuoteStart = null, ActionQuoteEnd = null })
            .Covers(fragment, Detail.Subject, role).Should().BeTrue();
    }

    [Theory]
    [InlineData("Vera Lila North", "Lila North", false)]
    [InlineData("Líla North", "Vera Lila North", false)]
    [InlineData("Líla North", "Lila North", false)]
    [InlineData("Vera North", "Lila North", true)]
    [InlineData("Lila Northton", "Lila North", true)]
    public void The_introducer_cannot_also_hold_the_actors_whole_name(string other, string actor, bool supported)
    {
        string text = $"{other}'s cousin is {actor}. {actor} tends orchids.";
        PersonQualifier.Supports(text, actor, "tends", "orchids").Should().Be(supported);
    }

    [Fact]
    public void Read_only_context_cannot_replace_or_share_the_current_statement()
    {
        var target = new IdentitySourceFragment { SourceId = "current", Text = "Current", OriginIds = ["current"] };
        var history = new IdentitySourceFragment { SourceId = "earlier", Text = "Earlier", OriginIds = ["earlier"] };
        var context = new EntityIdentityResolutionContext { SourceMessageIds = ["current"], Sources = [history, target] };
        PersonQualifier.CurrentStatement(context).Should().BeSameAs(target);
        PersonQualifier.CurrentStatement(context with { SourceMessageIds = ["current", "earlier"] }).Should().BeNull();
        PersonQualifier.CurrentStatement(context with { Sources = [history] }).Should().BeNull();
        PersonQualifier.CurrentStatement(context with { Sources = [target, target with { Text = "Different" }] }).Should().BeNull();
        PersonQualifier.CurrentStatement(context with { Sources = [target with { OriginIds = [] }] }).Should().BeNull();
        PersonQualifier.CurrentStatement(context with { Sources = [target, history with { OriginIds = ["current"] }] }).Should().BeNull();
        PersonQualifier.CurrentStatement(context with { Sources = [target with { OriginIds = ["earlier"] }] }).Should().BeNull();
    }

    [Theory]
    [InlineData("Lila North — Maya Hall’s coach — still", "Lila North — Maya Hall’s coach —")]
    [InlineData("Lila North (the coach of Maya Hall)", "Lila North (the coach of Maya Hall)")]
    [InlineData("Maya Hall’s coach (Lila North) now", "Maya Hall’s coach (Lila North)")]
    [InlineData("Maya Hall’s coach—Lila North—", "Maya Hall’s coach—Lila North—")]
    [InlineData("The coach of Maya Hall, Lila North,", "The coach of Maya Hall, Lila North,")]
    [InlineData("Lila North, who is the coach of Maya Hall, also", "Lila North, who is the coach of Maya Hall,")]
    [InlineData("Lila North, the coach of Maya Hall,", "Lila North, the coach of Maya Hall,")]
    [InlineData("Lila North, Maya Hall's coach, currently", "Lila North, Maya Hall's coach,")]
    [InlineData("As Maya Hall’s coach, Lila North", "As Maya Hall’s coach, Lila North")]
    [InlineData("As the coach of Maya Hall, Lila North", "As the coach of Maya Hall, Lila North")]
    public void One_named_subject_and_one_role_must_cover_the_whole_prefix(string prefix, string kept)
    {
        var text = $"{prefix} tends orchids.";
        var role = PersonQualifier.NamedRole(text, Detail.Subject, Detail.Predicate, Detail.Object);
        role.Should().NotBeNull();
        role!.Source.Should().Be("Maya Hall");
        role.Role.Should().Be("coach");
        text[..role.SubjectEnd].Should().Be(kept);
    }

    [Theory]
    [InlineData("Another Lila North (Maya Hall's coach) tends orchids.")]
    [InlineData("Maya Hall, Lila North's coach, tends orchids.")]
    [InlineData("The coach of Maya Hall, not Lila North, tends orchids.")]
    [InlineData("Lila North's assistant (Maya Hall's coach) tends orchids.")]
    [InlineData("Lila North is the coach of Maya Hall, who tends orchids.")]
    [InlineData("Lila North — Maya Hall’s coach – tends orchids.")]
    [InlineData("Lila North (Maya Hall's coach, tends orchids.")]
    [InlineData("Lila North, Maya Hall's coach, might still tend orchids.")]
    [InlineData("Lila North (Maya Hall's former coach) tends orchids.")]
    [InlineData("Lila North — Maya Hall’s coach — allegedly tends orchids.")]
    [InlineData("Lila North, who is Maya Hall's coach, says Gail Fox tends orchids.")]
    [InlineData("Lila North (Maya Hall's coach) tends orchids. Only joking.")]
    [InlineData("If Lila North (Maya Hall's coach) tends orchids.")]
    [InlineData("Lila North (Maya Hall's coach) tends orchids?")]
    [InlineData("Maya Hall’s coach (Lila North) tends orchids for me.")]
    [InlineData("As Maya Hall's coach, Lila North's friend tends orchids.")]
    [InlineData("As the coach of Maya Hall, a new Lila North tends orchids.")]
    [InlineData("Lila North (Maya Hall's coach) tends orchids weekly.")]
    public void A_role_fragment_cannot_account_for_another_actor_or_uncertain_claim(string text) =>
        PersonQualifier.NamedRole(text, Detail.Subject, Detail.Predicate, Detail.Object).Should().BeNull();

    [Theory]
    [InlineData("unless", "orchids wilt")]
    [InlineData("nevertheless", "grows orchids")]
    [InlineData("sometimes", "grows orchids")]
    [InlineData("always", "grows orchids")]
    [InlineData("besides", "growing orchids")]
    [InlineData("this", "old tool")]
    [InlineData("works", "abroad")]
    [InlineData("trains", "outside")]
    [InlineData("sings", "alone")]
    [InlineData("comes", "here")]
    [InlineData("repairs", "nothing")]
    [InlineData("repairs", "nobody")]
    public void A_function_word_or_modifier_cannot_supply_a_missing_action_or_object(string verb, string value)
    {
        foreach (var actor in new[] { "Lila North (Maya Hall's coach)", "Lila North, Maya Hall's coach," })
            PersonQualifier.NamedRole($"{actor} {verb} {value}.", Detail.Subject, verb, value).Should().BeNull();
    }

    [Theory]
    [InlineData("weekly")]
    [InlineData("orchids allegedly")]
    [InlineData("orchids weekly")]
    [InlineData("orchids today")]
    [InlineData("orchids sometimes")]
    public void A_longer_writer_object_cannot_absorb_an_adverb_in_a_role_claim(string value) =>
        PersonQualifier.NamedRole($"Lila North (Maya Hall's coach) tends {value}.", Detail.Subject, Detail.Predicate, value)
            .Should().BeNull();

    [Theory]
    [InlineData("coach", true)]
    [InlineData("engineer", true)]
    [InlineData("lawyer", true)]
    [InlineData("parents", false)]
    [InlineData("horse", false)]
    [InlineData("agency", false)]
    [InlineData("customer", false)]
    public void Only_an_individual_role_can_describe_the_returning_actor(string role, bool accepted)
    {
        var text = $"Lila North, Maya Hall's {role}, tends orchids.";
        var mention = PersonQualifier.NamedRole(text, Detail.Subject, Detail.Predicate, Detail.Object);
        (mention is not null).Should().Be(accepted);
        if (accepted)
        {
            mention!.Source.Should().Be("Maya Hall");
            mention.Role.Should().Be(role);
        }
    }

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
    [InlineData("Remember Lila North, who weaves scarves? Lila North tends orchids.")]
    [InlineData("Do you remember Lila North, the one who weaves scarves? Lila North tends orchids.")]
    [InlineData("Remember Lila North, the person who weaves scarves? Lila North tends orchids.")]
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
    [InlineData("Remember Lila North, who weaves scarves? Lila tends orchids.")]
    [InlineData("Remember Lila North, who weaves scarves? Lila North tends orchids?")]
    [InlineData("Remember Lila North, who weaves scarves? Lila North tends orchids. Maybe.")]
    [InlineData("Remember Lila North, who weaves scarves? The other Lila North tends orchids.")]
    [InlineData("Remember Lila North, who weaves scarves? Lila North never tends orchids.")]
    [InlineData("Remember Lila North, who weaves scarves? Lila North says she tends orchids.")]
    [InlineData("Remember Lila North, who weaves scarves? If Lila North tends orchids.")]
    [InlineData("Remember Lila North, who never weaves scarves? Lila North tends orchids.")]
    [InlineData("Remember Lila North, who weaves scarves or hats? Lila North tends orchids.")]
    [InlineData("Remember Lila North, who weaves scarves? Lila North's aunt tends orchids.")]
    [InlineData("Do you remember whether Lila North weaves scarves? Lila North tends orchids.")]
    [InlineData("Remember Lila North, who weaves scarves? Lila North tends orchids")]
    [InlineData("Remember Lila North, who weaves scarves? Lila North also tends orchids.")]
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
