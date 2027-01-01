using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Extraction;
using AgentMemory.Neo4j.Repositories;
using FluentAssertions;
using NSubstitute;

namespace AgentMemory.Tests.Unit.Extraction;

/// <summary>ClosurePremises: the pipeline's use of the premise store, and how the store reads two subject links into a kind.</summary>
public sealed class ClosurePremiseTests
{
    private readonly IFactRepository _facts = Substitute.For<IFactRepository>();
    private readonly IClosurePremiseStore _store = Substitute.For<IClosurePremiseStore>();
    private static readonly MemoryScope Owned = MemoryScope.For("owner", includeShared: false);

    private ClosingPipeline Pipeline(bool on, IClosurePremiseStore? store = null) => new(_facts, Substitute.For<IPreferenceRepository>(),
        Substitute.For<IRelationshipRepository>(), Substitute.For<IEntityRepository>(), new ExtractionOptions { ClosurePremises = on },
        store ?? _store);

    [Fact]
    public async Task Off_the_store_is_never_asked_and_the_close_is_the_repository_s()
    {
        _store.IsEnabled.Returns(true);
        _facts.SupersedeAsync("old", "new", Owned, Arg.Any<CancellationToken>()).Returns(true);

        (await Pipeline(on: false).ApplyAsync(ClosingProposal.Fact("old", "new", FactClosureReason.Change, null, Owned, ClosingSource.WriterNamed)))
            .Should().BeTrue();

        _store.ReceivedCalls().Where(call => call.GetMethodInfo().Name == nameof(IClosurePremiseStore.CloseAsync)).Should().BeEmpty();
    }

    [Fact]
    public async Task On_the_close_runs_inside_the_store_and_its_answer_is_the_closes()
    {
        _store.IsEnabled.Returns(true);
        _facts.SupersedeAsync("old", "new", Owned, Arg.Any<CancellationToken>()).Returns(true);
        _store.CloseAsync("owner", Arg.Any<ClosurePremiseRequest>(), Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>())
            .Returns(call => new ClosurePremiseOutcome { Closed = call.ArgAt<Func<CancellationToken, Task<bool>>>(2)(CancellationToken.None).Result });

        (await Pipeline(on: true).ApplyAsync(ClosingProposal.Fact("old", "new", FactClosureReason.Change, null, Owned, ClosingSource.SimilarityJudge)))
            .Should().BeTrue();

        await _store.Received(1).CloseAsync("owner", Arg.Is<ClosurePremiseRequest>(r =>
            r.ClosedFactId == "old" && r.ClosingFactId == "new" && r.Source == "SimilarityJudge"), Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        await _facts.Received(1).SupersedeAsync("old", "new", Owned, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_premise_that_could_not_be_written_means_the_close_is_not_applied_and_is_not_journalled()
    {
        _store.IsEnabled.Returns(true);
        _store.CloseAsync(Arg.Any<string>(), Arg.Any<ClosurePremiseRequest>(), Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>())
            .Returns(new ClosurePremiseOutcome { Closed = false, Failed = true });
        var journal = new List<(string Winner, string Loser)>();
        PersistenceClosingJournal.Begin(journal);

        (await Pipeline(on: true).ApplyAsync(ClosingProposal.Fact("old", "new", FactClosureReason.Change, null, Owned, ClosingSource.WriterNamed)))
            .Should().BeFalse();

        await _facts.DidNotReceiveWithAnyArgs().SupersedeAsync(default!, default!, default(MemoryScope), default);
        journal.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task A_close_with_no_owner_or_a_store_that_keeps_no_premises_is_applied_as_before(bool storeEnabled, bool ownerless)
    {
        _store.IsEnabled.Returns(storeEnabled);
        var scope = ownerless ? null : Owned;
        _facts.SupersedeAsync("old", "new", scope, Arg.Any<CancellationToken>()).Returns(true);

        (await Pipeline(on: true).ApplyAsync(ClosingProposal.Fact("old", "new", FactClosureReason.Change, null, scope, ClosingSource.WriterNamed)))
            .Should().BeTrue();

        _store.ReceivedCalls().Where(call => call.GetMethodInfo().Name == nameof(IClosurePremiseStore.CloseAsync)).Should().BeEmpty();
    }

    private static SubjectLink Link(string entity, string? cls, string decision = "d") => new(entity, decision, 1, cls);

    [Fact]
    public void No_link_on_either_side_is_unknown_and_hard()
    {
        Neo4jClosurePremiseStore.Decide(new CloseContext { Closed = [Link("a", "presumed")], Closing = [] }).Should().BeEquivalentTo(
            new { SameIdentity = "unknown", Kind = "hard" }, o => o.ExcludingMissingMembers());
        Neo4jClosurePremiseStore.Decide(new CloseContext()).Should().BeEquivalentTo(new { SameIdentity = "unknown", Kind = "hard" }, o => o.ExcludingMissingMembers());
    }

    [Theory]
    [InlineData("proved", "proved", "hard")]
    [InlineData("proved", "presumed", "reopenable")]
    [InlineData("presumed", "proved", "reopenable")]
    [InlineData("presumed", "presumed", "reopenable")]
    [InlineData(null, null, "reopenable")]
    [InlineData("proved", null, "reopenable")]
    public void One_person_is_hard_only_when_both_classes_are_proved(string? closedClass, string? closingClass, string kind)
    {
        var shape = Neo4jClosurePremiseStore.Decide(new CloseContext { Closed = [Link("a", closedClass)], Closing = [Link("a", closingClass)] });
        shape.SameIdentity.Should().Be("same"); shape.Kind.Should().Be(kind);
    }

    [Fact]
    public void Two_people_are_different_and_reopenable_even_when_both_are_proved()
    {
        var shape = Neo4jClosurePremiseStore.Decide(new CloseContext { Closed = [Link("a", "proved")], Closing = [Link("b", "proved")] });
        shape.SameIdentity.Should().Be("different"); shape.Kind.Should().Be("reopenable");
    }

    [Fact]
    public void A_person_shared_among_several_links_is_the_one_both_sides_relied_on()
    {
        var shape = Neo4jClosurePremiseStore.Decide(new CloseContext
        { Closed = [Link("a", "presumed", "d1"), Link("b", "proved", "d2")], Closing = [Link("b", "proved", "d3")] });
        shape.SameIdentity.Should().Be("same"); shape.Kind.Should().Be("hard");
        shape.Closed!.DecisionId.Should().Be("d2"); shape.Closing!.DecisionId.Should().Be("d3");
    }
}
