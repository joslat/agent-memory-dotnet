using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Extraction;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

public sealed class QuotedRoleHolderTests
{
    private const string Claim = "Elio Page's tutor, Zora Reyes, studies art.";
    private static ExtractedEntity Person(string name) => new() { Name = name, Type = "PERSON", Confidence = 1 };
    private static ExtractedFact[] Facts(string text) =>
    [
        new() { Subject = "Elio Page", Predicate = "tutor", Object = "Zora Reyes", SourceQuoteStart = 0, SourceQuoteEnd = text.Length },
        new() { Subject = "Zora Reyes", Predicate = "studies", Object = "art", SourceQuoteStart = 0, SourceQuoteEnd = text.Length }
    ];

    [Theory]
    [InlineData("coach", "Zora Reyes", "studies", "art")]
    [InlineData("architect", "Zora Reyes", "studies", "art")]
    [InlineData("doctor", "Northside Medical Group", "accepts", "new patients")]
    [InlineData("dentist", "Cedar Hill Clinic", "offers", "implants")]
    [InlineData("teacher", "Riverside Academy", "teaches", "drawing")]
    [InlineData("tutor", "Zora Reyes", "studies", "art or teaches math")]
    [InlineData("tutor", "Zora Reyes", "studies", "art unless she travels")]
    [InlineData("tutor", "Zora Reyes", "studies", "either art or history")]
    [InlineData("tutor", "Zora Reyes", "studies", "art but never history")]
    public void Neither_an_institution_nor_an_alternative_can_prove_a_person_and_activity(
        string role, string holder, string action, string value)
    {
        var text = $"Elio Page's {role}, {holder}, {action} {value}.";
        var pair = Facts(text);
        var relation = pair[0] with { Predicate = role, Object = holder };
        var detail = pair[1] with { Subject = holder, Predicate = action, Object = value };
        QuotedRoleHolder.Find(text, [relation, detail], [Person("Elio Page")], 0.6).Should().BeNull();
    }

    [Theory]
    [InlineData("doctor", "Marta Green", "accepts", "new patients")]
    [InlineData("teacher", "Luca Reed", "teaches", "music at home")]
    [InlineData("tutor", "Zoey Hill", "makes", "orange marmalade")]
    public void A_current_unqualified_action_still_supplies_the_named_holder(
        string role, string holder, string action, string value)
    {
        var text = $"Elio Page's {role}, {holder}, {action} {value}.";
        var pair = Facts(text);
        var observed = QuotedRoleHolder.Find(text, [
            pair[0] with { Predicate = role, Object = holder },
            pair[1] with { Subject = holder, Predicate = action, Object = value }
        ], [Person("Elio Page")], 0.6);
        observed.Should().NotBeNull();
        observed!.Name.Should().Be(holder);
    }

    [Fact]
    public void Capture_is_opt_in()
    {
        new IdentityResolutionOptions().ObserveQuotedRoleHolders.Should().BeFalse();
        new IdentityResolutionOptions().ObserveRoleHoldersForConfirmedSources.Should().BeFalse();
    }

    [Theory]
    [InlineData("Elio Page's tutor, Zora Reyes, studies art and plays chess.")]
    [InlineData("Zora Reyes is Elio Page’s tutor and plays chess and studies art.")]
    [InlineData("Elio Page's tutor is Zora Reyes, who plays chess and studies art.")]
    [InlineData("Zora Reyes, Elio Page's tutor, studies art, plays chess and keeps bees.", true)]
    [InlineData("Zora Reyes, Elio Page's tutor, keeps bees, plays chess, and studies art.", true)]
    public void Coordinated_actions_can_share_the_same_named_actor(string text, bool third = false)
    {
        var facts = Facts(text).ToList();
        facts.Add(facts[1] with { Predicate = "plays", Object = "chess", Confidence = 0.8 });
        if (third) facts.Add(facts[1] with { Predicate = "keeps", Object = "bees" });
        foreach (var list in new[] { facts.ToArray(), facts.AsEnumerable().Reverse().ToArray() })
        {
            var person = QuotedRoleHolder.Find(text, list, [Person("Elio Page")], 0.6);
            person.Should().NotBeNull();
            person!.Name.Should().Be("Zora Reyes");
            person.Confidence.Should().Be(0.8);
        }
    }

    [Theory]
    [InlineData("Elio Page's tutor, Zora Reyes, studies art and Evan Cruz plays chess.")]
    [InlineData("Elio Page's tutor, Zora Reyes, studies art and never plays chess.")]
    [InlineData("Elio Page's tutor, Zora Reyes, studies art or plays chess.")]
    [InlineData("Elio Page's tutor, Zora Reyes, studies art and plays chess tomorrow.")]
    [InlineData("Elio Page's tutor, Zora Reyes, studies art and plays chess?")]
    [InlineData("Elio Page's tutor, Zora Reyes, studies art and plays chess and keeps bees.")]
    [InlineData("Elio Page's tutor is Zora Reyes. Zora Reyes studies art and plays chess.")]
    public void Coordinated_actions_cannot_drop_another_actor_or_a_qualifier(string text)
    {
        var pair = Facts(text);
        var extra = pair[1] with { Predicate = "plays", Object = "chess" };
        QuotedRoleHolder.Find(text, [.. pair, extra], [Person("Elio Page")], 0.6).Should().BeNull();
    }

    [Theory]
    [InlineData("a student who both writes essays")]
    [InlineData("a student that writes essays")]
    [InlineData("the class which writes essays")]
    [InlineData("a pupil while he writes essays")]
    [InlineData("a class but she writes essays")]
    [InlineData("a student whose friend writes essays")]
    [InlineData("someone who reads")]
    [InlineData("Evan teaches")]
    public void A_nested_subject_does_not_inherit_the_holders_identity(string complement)
    {
        var text = $"Elio Page's tutor, Zora Reyes, advises {complement} and studies music.";
        var pair = Facts(text);
        var advice = pair[1] with { Predicate = "advises", Object = complement };
        var music = pair[1] with { Object = "music" };
        QuotedRoleHolder.Find(text, [pair[0], advice, music], [Person("Elio Page")], 0.6).Should().BeNull();
    }

    [Fact]
    public void A_plural_noun_and_a_prepositional_phrase_are_not_another_action()
    {
        const string text = "Elio Page's tutor, Zora Reyes, sells paintings and prints of mountains.";
        var pair = Facts(text);
        var sells = pair[1] with { Predicate = "sells", Object = "paintings" };
        var prints = pair[1] with { Predicate = "prints", Object = "of mountains" };
        QuotedRoleHolder.Find(text, [pair[0], sells, prints], [Person("Elio Page")], 0.6).Should().BeNull();
    }

    [Fact]
    public void Every_coordinated_operation_must_supply_complete_current_evidence()
    {
        const string text = "Elio Page's tutor, Zora Reyes, studies art and plays chess.";
        var pair = Facts(text);
        var extra = pair[1] with { Predicate = "plays", Object = "chess" };
        void Reject(ExtractedFact fact) => QuotedRoleHolder.Find(text, [.. pair, fact],
            [Person("Elio Page")], 0.6).Should().BeNull();
        Reject(extra with { Subject = "Elio Page" });
        Reject(extra with { SourceQuoteStart = 17 });
        Reject(extra with { Confidence = 0.2 });
        Reject(extra with { ValidUntil = DateTimeOffset.UtcNow });
        Reject(extra with { Replaces = "go" });
        Reject(extra with { Predicate = "studies" });
    }

    [Theory]
    [InlineData(Claim)]
    [InlineData("Zora Reyes, Elio Page’s tutor, studies art.")]
    [InlineData("Elio Page's tutor is Zora Reyes, who studies art.")]
    [InlineData("The tutor of Elio Page is Zora Reyes, who studies art.")]
    [InlineData("The tutor of Elio Page is Zora Reyes who studies art.")]
    [InlineData("Elio Page has a tutor, Zora Reyes, who studies art.")]
    [InlineData("Elio Page has a tutor named Zora Reyes who studies art.")]
    [InlineData("Zora Reyes is Elio Page’s tutor and studies art.")]
    [InlineData("Zora Reyes is the tutor of Elio Page and studies art.")]
    public void A_joint_assertion_supplies_a_mention_but_no_reference(string text)
    {
        var facts = Facts(text);
        foreach (var list in new[] { facts, facts.Reverse().ToArray() })
        {
            var holder = QuotedRoleHolder.Find(text, list, [Person("Elio Page")], 0.6);
            holder.Should().NotBeNull();
            holder!.Name.Should().Be("Zora Reyes");
            holder.Type.Should().Be("PERSON");
            holder.Reference.Should().BeNull();
        }
    }

    [Theory]
    [InlineData("Maybe " + Claim)]
    [InlineData(Claim + " Zora Reyes is also the name of a teacher.")]
    [InlineData("Elio Page's tutor, Zora Reyes, studies art?")]
    [InlineData("Elio Page's tutor, Zora Reyes, never studies art.")]
    [InlineData("Elio Page's tutor is Zora Reyes. Zora Reyes studies art.")]
    [InlineData("Elio Page's tutor, Zora Reyes-Lee, studies art.")]
    [InlineData("Zora Reyes, not Elio Page's tutor, studies art.")]
    [InlineData("Elio Page has no tutor named Zora Reyes who studies art.")]
    [InlineData("Elio Page has a tutor named Zora Reyes who never studies art.")]
    [InlineData("Zora Reyes is Elio Page's tutor and Theo studies art.")]
    [InlineData("Zora Reyes is Elio Page's tutor and maybe studies art.")]
    [InlineData("Zora Reyes is the tutor of Elio Page, who studies art.")]
    [InlineData("The tutor of Zora Reyes is Elio Page, who studies art.")]
    [InlineData("The tutor of Elio Page is another Zora Reyes, who studies art.")]
    [InlineData("The tutor of Elio Page is Zora Reyes, who never studies art.")]
    [InlineData("Zora Reyes is no longer Elio Page's tutor and studies art.")]
    [InlineData("Elio Page is Zora Reyes's tutor and studies art.")]
    public void Two_literal_names_cannot_establish_a_joint_assertion(string text) =>
        QuotedRoleHolder.Find(text, Facts(text), [Person("Elio Page")], 0.6).Should().BeNull();

    [Theory]
    [InlineData("The sister of Elio Page is Zora Reyes, who studies art.", true)]
    [InlineData("The sister of Elio Page is Zora Reyes who studies art.", true)]
    [InlineData("Zora Reyes is the sister of Elio Page, who studies art.", false)]
    [InlineData("The sister of Zora Reyes is Elio Page, who studies art.", false)]
    [InlineData("The sister of Elio Page could be Zora Reyes, who studies art.", false)]
    [InlineData("The sister of Elio Page is Zora Reyes, who no longer studies art.", false)]
    public void The_prior_action_requires_the_named_antecedent(string text, bool supported)
    {
        PersonQualifier.TryPriorAssertion(text, "Zora Reyes", "studies", "art", out var introduction)
            .Should().Be(supported);
        if (supported) introduction.Should().Be(("Elio Page", "sister"));
        else introduction.Should().BeNull();
    }

    [Fact]
    public void Repeated_names_and_ambiguous_types_cannot_create_a_person()
    {
        const string repeated = "Elio Page's tutor, Zora Reyes, studies Zora  Reyes.";
        var repeatedFacts = Facts(repeated);
        repeatedFacts[1] = repeatedFacts[1] with { Object = "Zora  Reyes" };
        QuotedRoleHolder.Find(repeated, repeatedFacts, [Person("Elio Page")], 0.6).Should().BeNull();
        const string agency = "Elio Page's manager, Pacific Talent Agency, handles bookings.";
        var operations = Facts(agency);
        operations[0] = operations[0] with { Predicate = "manager", Object = "Pacific Talent Agency" };
        operations[1] = operations[1] with { Subject = "Pacific Talent Agency", Predicate = "handles", Object = "bookings" };
        QuotedRoleHolder.Find(agency, operations, [Person("Elio Page")], 0.6).Should().BeNull();
    }

    [Fact]
    public void Rejects_unsupported_conflicting_or_already_emitted_operations()
    {
        var source = Person("Elio Page");
        var facts = Facts(Claim);
        var role = facts[0];
        var detail = facts[1];
        void Reject(params ExtractedFact[] input) => QuotedRoleHolder.Find(Claim, input, [source], 0.6).Should().BeNull();
        Reject(role);
        Reject(detail);
        Reject(role, detail, role with { Object = "Zoe Reyes" });
        Reject(role with { SourceQuoteStart = 1 }, detail);
        Reject(role, detail with { SourceQuoteEnd = 8 });
        Reject(role, detail with { SourceQuoteEnd = null });
        Reject(role, detail with { Object = "music" });
        Reject(role, detail with { Confidence = 0.4 });
        Reject(role, detail with { Replaces = "dancing" });
        QuotedRoleHolder.Find(Claim, facts, [source, Person("Zora Reyes")], 0.6).Should().BeNull();
        QuotedRoleHolder.Find(Claim, facts, [source with { Type = "ORGANIZATION" }], 0.6).Should().BeNull();
        QuotedRoleHolder.Find(Claim, facts, [source with { Reference = new() { EntityId = "earlier", Quote = source.Name, Implied = true } }], 0.6)
            .Should().BeNull();
        QuotedRoleHolder.Find(Claim, facts, [source with { Aliases = ["Zora Reyes"] }], 0.6).Should().BeNull();
        const string other = "Elio Page's business, Zora Reyes, studies art.";
        QuotedRoleHolder.Find(other, [role with { Predicate = "business", SourceQuoteEnd = other.Length },
            detail with { SourceQuoteEnd = other.Length }], [source], 0.6).Should().BeNull();
    }
}
