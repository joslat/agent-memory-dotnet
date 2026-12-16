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

    [Fact]
    public void Capture_is_opt_in()
    {
        new IdentityResolutionOptions().ObserveQuotedRoleHolders.Should().BeFalse();
        new IdentityResolutionOptions().ObserveRoleHoldersForConfirmedSources.Should().BeFalse();
    }

    [Theory]
    [InlineData(Claim)]
    [InlineData("Zora Reyes, Elio Page’s tutor, studies art.")]
    [InlineData("Elio Page's tutor is Zora Reyes, who studies art.")]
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
    [InlineData("Zora Reyes is no longer Elio Page's tutor and studies art.")]
    [InlineData("Elio Page is Zora Reyes's tutor and studies art.")]
    public void Two_literal_names_cannot_establish_a_joint_assertion(string text) =>
        QuotedRoleHolder.Find(text, Facts(text), [Person("Elio Page")], 0.6).Should().BeNull();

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
