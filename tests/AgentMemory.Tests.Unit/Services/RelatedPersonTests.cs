using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Services;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Services;

public sealed class RelatedPersonTests
{
    private static readonly PersonMentions.Person[] People =
        [new("source", ["Livia Cruz"]), new("target", ["Tomás Luna"])];

    private static readonly Fact Link = new()
    {
        FactId = "link", Subject = "Livia Cruz", Predicate = "mentor", Object = "Tomás Luna",
        OwnerId = "tenant", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch
    };

    [Theory]
    [InlineData("What does Livia Cruz’s mentor recommend?", true)]
    [InlineData("Where does Livia Cruz's mentor live?", true)]
    [InlineData("Where does Livia Cruz's mentor program meet?", false)]
    [InlineData("What does the coach and not Livia Cruz's mentor recommend?", false)]
    [InlineData("What does Livia Cruz's mentor's friend recommend?", false)]
    [InlineData("Is Livia Cruz's mentorship successful?", false)]
    [InlineData("What does Livia Cruz recommend?", false)]
    public void The_named_role_must_be_the_subject_of_the_question(string question, bool expected)
    {
        var route = MemoryContextAssembler.FindRelatedPerson(question, "source", People, [Link]);
        (route is not null).Should().Be(expected);
        if (route is null) return;
        route.FactId.Should().Be(Link.FactId);
        route.SourceId.Should().Be("source");
        route.TargetId.Should().Be("target");
    }

    [Fact]
    public void The_same_targets_newer_value_under_another_spelling_suppresses_the_old_answer()
    {
        var old = Link with { FactId = "old", Subject = Link.Object, Predicate = "lives in", Object = "Madrid" };
        var newer = old with { FactId = "new", Subject = "Tomás", Object = "Paris",
            CreatedAtUtc = DateTimeOffset.UnixEpoch.AddDays(1) };
        var now = DateTimeOffset.UnixEpoch.AddDays(2);
        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [], [old, newer], now, 2, 256)
            .Should().NotContain(f => f.FactId == old.FactId);
    }

    [Fact]
    public void No_room_or_a_duplicate_does_not_displace_direct_evidence()
    {
        var detail = Link with { FactId = "detail", Subject = Link.Object, Predicate = "lives in", Object = "Rome" };
        var now = DateTimeOffset.UnixEpoch;
        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [], [detail], now, 1, 1).Should().BeEmpty();
        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [detail], [detail], now, 1, 256).Should().BeEmpty();
        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [], [detail, detail], now, 2, 256).Should().Equal(detail);
    }

    [Fact]
    public void Ambiguity_reversal_and_self_reference_supply_no_route()
    {
        RecallOptions.Default.MaxRelatedPersonFacts.Should().Be(0);
        const string question = "What does Livia Cruz's mentor recommend?";
        void Refused(PersonMentions.Person[] people, params Fact[] facts) =>
            MemoryContextAssembler.FindRelatedPerson(question, "source", people, facts).Should().BeNull();
        Refused([.. People, new("namesake", ["Tomas Luna"], false)], Link);
        Refused([.. People, new("namesake", ["Livia Cruz"])], Link);
        Refused(People, Link with { Subject = Link.Object, Object = Link.Subject });
        Refused(People, Link with { Object = Link.Subject });
        Refused(People, Link, Link with { FactId = "second", Object = "Charlie" });
    }
}
