using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// LINK-FACT-ENDS, round 7 (strategy 09-identity-win/13-graphiti-rethink.md, lever 1): the writer is shown up to twenty stored
/// entities, so a fact naming a stored person it was not shown got no identity decision at all (checkpoint 1: 35% of the
/// named, held, unlinked mentions). With <see cref="IdentityResolutionOptions.DecideStoredFactEnds"/> on, a fact end that the
/// message says whole, that is a proper name, not the user, no mention of this turn, and held whole by exactly one live
/// person, organisation or place of the owner becomes a gated implied mention of that entity: the clean-profile reader
/// decides it, only "same" confirms, and anything else is dropped like any refused implied reference (never a new identity).
/// </summary>
public sealed class IdentityStoredFactEndTests
{
    private const string Owner = "bruna";
    private const string Message = "Lucia Ferro sent the plans to Marco, and Tom said they look fine.";

    private readonly IEntityRepository _entities = Substitute.For<IEntityRepository>();
    private readonly Dictionary<string, Entity?> _live = new(StringComparer.OrdinalIgnoreCase);

    public IdentityStoredFactEndTests()
    {
        _entities.FindLiveByNameAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .Returns(call => _live.TryGetValue(call.ArgAt<string>(0), out var e) ? e : null);
    }

    private static Entity Held(string name, string type = "PERSON", string id = "e-1", string? owner = Owner) => new()
    {
        EntityId = id, Name = name, Type = type, OwnerId = owner, Confidence = 1, SourceMessageIds = ["prior"],
        CreatedAtUtc = DateTimeOffset.UnixEpoch,
    };

    private static ExtractedFact Fact(string subject, string @object) => new() { Subject = subject, Predicate = "met", Object = @object, Confidence = 1 };

    private IdentityIngestion Ingestion(bool on = true)
    {
        var store = Substitute.For<IIdentityDecisionRepository>();
        store.IsEnabled.Returns(true); store.SupportsAtomicIngestion.Returns(true);
        var candidates = Substitute.For<IIdentityCandidateProvider>();
        candidates.Capabilities.Returns(new IdentityCandidateCapabilities { BoundedReads = true, CalendarValueLookup = true, VerifiedKeyLookup = true });
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        var ids = Substitute.For<IIdGenerator>(); ids.GenerateId().Returns("temporary");
        var options = new IdentityResolutionOptions { Enabled = true, MaxCandidates = 4, MaxAdjudicationsPerIngestion = 2, DecideStoredFactEnds = on };
        return new IdentityIngestion(IdentityConfiguration.Capture(options), TimeProvider.System, candidates, store, embeddings, ids,
            adjudicator: Substitute.For<IIdentityAdjudicator>(), entities: _entities);
    }

    private Task<IReadOnlyList<ExtractedEntity>> Ends(IdentityIngestion ingestion, IReadOnlyList<ExtractedFact> facts,
        IReadOnlyList<ExtractedEntity>? mentions = null, string message = Message) =>
        ingestion.StoredFactEndsAsync(facts, mentions ?? [], message, MemoryScope.For(Owner, false), recordsKept: true, default);

    [Fact]
    public void The_option_is_off_by_default() => new IdentityResolutionOptions().DecideStoredFactEnds.Should().BeFalse();

    [Fact]
    public async Task Off_nothing_is_looked_up_or_added()
    {
        _live["Marco"] = Held("Marco");

        var ends = await Ends(Ingestion(on: false), [Fact("Lucia Ferro", "Marco")]);

        ends.Should().BeEmpty();
        await _entities.DidNotReceiveWithAnyArgs().FindLiveByNameAsync(default!, default, default!, default);
    }

    [Fact]
    public async Task A_fact_end_held_whole_by_one_live_person_becomes_a_gated_implied_mention_of_that_person()
    {
        _live["Marco"] = Held("Marco", id: "person-marco");

        var ends = await Ends(Ingestion(), [Fact("Lucia Ferro", "Marco")]);

        var end = ends.Should().ContainSingle().Subject;
        end.Name.Should().Be("Marco");
        end.Type.Should().Be("PERSON");
        end.Reference.Should().BeEquivalentTo(new ExtractedEntityReference
            { EntityId = "person-marco", Quote = "Marco", Implied = true, Gated = true, FactEnd = true });
    }

    [Fact]
    public async Task A_name_held_by_two_or_none_is_no_mention()
    {
        _live["Marco"] = null;   // the store's own guard: two holders read as none

        (await Ends(Ingestion(), [Fact("Lucia Ferro", "Marco")])).Should().BeEmpty();
    }

    [Theory]
    [InlineData("user")]
    [InlineData("I")]
    public async Task The_user_is_never_a_fact_end_to_decide(string self)
    {
        _live[self] = Held(self);

        (await Ends(Ingestion(), [Fact(self, "the plans")], message: "I sent the plans.")).Should().BeEmpty();
    }

    [Fact]
    public async Task An_end_this_turn_already_mentions_is_left_to_that_mention()
    {
        _live["Marco"] = Held("Marco");

        var ends = await Ends(Ingestion(), [Fact("Lucia Ferro", "Marco")], [new() { Name = "Marco", Type = "PERSON", Confidence = 1 }]);

        ends.Should().BeEmpty();
    }

    [Fact]
    public async Task An_end_a_mention_of_this_turn_names_apart_is_no_mention()
    {
        _live["Tom"] = Held("Tom");

        var ends = await Ends(Ingestion(), [Fact("Tom", "the plans")], [new() { Name = "user's neighbour Tom", Type = "PERSON", Confidence = 1 }]);

        ends.Should().BeEmpty("which Tom a bare end means is not the writer's word");
    }

    [Fact]
    public async Task An_end_the_message_does_not_say_whole_is_no_mention()
    {
        _live["Marco Bellini"] = Held("Marco Bellini");

        (await Ends(Ingestion(), [Fact("Lucia Ferro", "Marco Bellini")])).Should().BeEmpty("the writer expanded the name");
    }

    [Fact]
    public async Task A_holder_found_by_an_alias_only_is_no_mention()
    {
        _live["Marco"] = Held("Marco Bellini");

        (await Ends(Ingestion(), [Fact("Lucia Ferro", "Marco")])).Should().BeEmpty("the stored name must be held whole");
    }

    [Theory]
    [InlineData("OBJECT", Owner)]
    [InlineData("EVENT", Owner)]
    [InlineData("PERSON", null)]
    [InlineData("PERSON", "someone-else")]
    public async Task Only_the_owner_s_own_people_organisations_and_places_are_proposed(string type, string? owner)
    {
        _live["Marco"] = Held("Marco", type: type, owner: owner);

        (await Ends(Ingestion(), [Fact("Lucia Ferro", "Marco")])).Should().BeEmpty();
    }

    [Fact]
    public async Task A_lower_case_word_is_no_name_to_look_up()
    {
        _live["plans"] = Held("plans");

        (await Ends(Ingestion(), [Fact("Lucia Ferro", "plans")])).Should().BeEmpty();
    }

    [Fact]
    public async Task At_most_four_fact_ends_a_turn_are_proposed_and_each_name_once()
    {
        const string many = "Ana, Ben, Cora, Dan, Eva and Finn came, and Ana stayed.";
        foreach (var (name, i) in new[] { "Ana", "Ben", "Cora", "Dan", "Eva", "Finn" }.Select((n, i) => (n, i)))
            _live[name] = Held(name, id: "p-" + i);

        var ends = await Ends(Ingestion(), [Fact("Ana", "Ben"), Fact("Cora", "Dan"), Fact("Eva", "Finn"), Fact("Ana", "Ben")], message: many);

        ends.Should().HaveCount(4);
        ends.Select(e => e.Name).Should().OnlyHaveUniqueItems();
    }
}
