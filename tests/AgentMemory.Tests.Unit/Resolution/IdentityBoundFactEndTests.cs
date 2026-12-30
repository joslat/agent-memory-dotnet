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
/// FACT-END-BIND (strategy 20-rearchitecture/REGISTER.md, 23 Dec): most key mentions a store leaves unlinked sit in a turn
/// whose stored fact names a person the store already holds while no identity decision covers that turn (the thing was
/// linked earlier, the later fact was not). With <see cref="IdentityResolutionOptions.BindStoredFactEnds"/> on, a fact end
/// whose words hold the whole stored name of exactly one live person, organisation or place of the owner becomes an
/// implied, non-gated mention of it, which identity re-checks as any writer reference; no model call. A possessive's owner
/// and a common noun's place are not the end's referent, two holders abstain, and a name the store has seen disputed (an
/// owned unresolved-mention record the reader refused as a different or unsure person, said with that full name) abstains.
/// </summary>
public sealed class IdentityBoundFactEndTests
{
    private const string Owner = "bruna";
    private const string Message = "Yesterday my colleague Lucia Ferro met Marco Bellini for coffee near the station.";

    private readonly IEntityRepository _entities = Substitute.For<IEntityRepository>();
    private readonly IIdentityDecisionRepository _store = Substitute.For<IIdentityDecisionRepository>();
    private readonly List<Entity> _live = [];
    private readonly List<UnresolvedMention> _refused = [];
    private bool _disputesUnknown;

    public IdentityBoundFactEndTests()
    {
        _entities.FindFittingAsync(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<IReadOnlyCollection<string>?>(),
                Arg.Any<string?>(), Arg.Any<MemoryScope>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var words = call.ArgAt<IReadOnlyCollection<string>>(1);
                var types = call.ArgAt<IReadOnlyCollection<string>?>(2);
                var scope = call.ArgAt<MemoryScope>(4);
                return (IReadOnlyList<Entity>)_live.Where(e => e.OwnerId == scope.OwnerId && (types is null || types.Contains(e.Type)) &&
                    e.Aliases.Prepend(e.Name).Any(n => n.ToLowerInvariant().Split(' ').Any(words.Contains))).Take(call.ArgAt<int>(5)).ToList();
            });
        _store.IsEnabled.Returns(true); _store.SupportsAtomicIngestion.Returns(true);
        _store.ListRefusedNameRecordsAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => _disputesUnknown ? null : (IReadOnlyList<UnresolvedMention>?)_refused
                .Where(r => r.OwnerId == call.ArgAt<string>(1) && r.CandidateIds.Any(call.ArgAt<IReadOnlyCollection<string>>(0).Contains)).ToList());
    }

    private static Entity Held(string name, string id, string type = "PERSON", string? owner = Owner) => new()
    {
        EntityId = id, Name = name, Type = type, OwnerId = owner, Confidence = 1, SourceMessageIds = ["prior"],
        CreatedAtUtc = DateTimeOffset.UnixEpoch,
    };

    private static UnresolvedMention Refused(string said, string code, params string[] candidates) => new()
    {
        Id = "unresolved-mention-" + said.GetHashCode(StringComparison.Ordinal), OwnerId = Owner, Said = said,
        SaidCanonical = said.ToLowerInvariant(), Origin = UnresolvedMention.RefusedOrigin, RefusalCode = code, CandidateIds = candidates,
    };

    private static ExtractedFact Fact(string subject, string @object) => new() { Subject = subject, Predicate = "met", Object = @object, Confidence = 1 };

    private IdentityIngestion Ingestion(bool on = true)
    {
        var candidates = Substitute.For<IIdentityCandidateProvider>();
        candidates.Capabilities.Returns(new IdentityCandidateCapabilities { BoundedReads = true, CalendarValueLookup = true, VerifiedKeyLookup = true });
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        var ids = Substitute.For<IIdGenerator>(); ids.GenerateId().Returns("temporary");
        var options = new IdentityResolutionOptions { Enabled = true, MaxCandidates = 4, MaxAdjudicationsPerIngestion = 0, BindStoredFactEnds = on };
        // No adjudicator: binding a stored fact end asks no model.
        return new IdentityIngestion(IdentityConfiguration.Capture(options), TimeProvider.System, candidates, _store, embeddings, ids,
            entities: _entities);
    }

    private Task<IReadOnlyList<ExtractedEntity>> Ends(IdentityIngestion ingestion, IReadOnlyList<ExtractedFact> facts,
        IReadOnlyList<ExtractedEntity>? mentions = null, string message = Message, string owner = Owner, bool recordsKept = true) =>
        ingestion.StoredFactEndsAsync(facts, mentions ?? [], message, MemoryScope.For(owner, false), recordsKept, default);

    [Fact]
    public void The_option_is_off_by_default() => new IdentityResolutionOptions().BindStoredFactEnds.Should().BeFalse();

    [Fact]
    public async Task Off_nothing_is_looked_up_or_added()
    {
        _live.Add(Held("Marco Bellini", "person-marco"));

        (await Ends(Ingestion(on: false), [Fact("Lucia Ferro", "Marco Bellini")])).Should().BeEmpty();
        await _entities.DidNotReceiveWithAnyArgs().FindFittingAsync(default!, default!, default, default, default!, default, default);
        await _store.DidNotReceiveWithAnyArgs().ListRefusedNameRecordsAsync(default!, default!, default);
    }

    [Fact]
    public async Task Without_kept_records_no_dispute_can_be_seen_so_an_end_binds_nothing()
    {
        // WIRING-AUDIT W5: a writer that keeps no unresolved-mention records (MemoryWriterUnresolvedMentions off) leaves the
        // dispute read empty, not unknown, so the end bound with no guard. Now it binds nothing and reads nothing.
        _live.Add(Held("Marco Bellini", "person-marco"));

        (await Ends(Ingestion(), [Fact("user", "Marco Bellini")], recordsKept: false)).Should().BeEmpty();
        await _entities.DidNotReceiveWithAnyArgs().FindFittingAsync(default!, default!, default, default, default!, default, default);
        await _store.DidNotReceiveWithAnyArgs().ListRefusedNameRecordsAsync(default!, default!, default);
    }

    [Fact]
    public async Task An_end_holding_the_whole_name_of_one_live_person_becomes_an_implied_non_gated_mention_of_them()
    {
        _live.Add(Held("Marco Bellini", "person-marco"));

        var end = (await Ends(Ingestion(), [Fact("user", "Marco Bellini")])).Should().ContainSingle().Subject;

        end.Name.Should().Be("Marco Bellini");
        end.Type.Should().Be("PERSON");
        end.Reference.Should().BeEquivalentTo(new ExtractedEntityReference
            { EntityId = "person-marco", Quote = "Marco Bellini", Implied = true, Gated = false, FactEnd = true });
    }

    [Fact]
    public async Task An_end_that_says_more_than_the_name_is_left_unbound()
    {
        _live.Add(Held("Lucia Ferro", "person-lucia"));

        (await Ends(Ingestion(), [Fact("colleague Lucia Ferro", "coffee")])).Should().BeEmpty("a binding rests on the fact's own words");
    }

    [Fact]
    public async Task An_end_that_is_a_stored_alias_binds_under_the_alias()
    {
        _live.Add(Held("Lucia Ferro", "person-lucia") with { Aliases = ["Lulu"] });

        var end = (await Ends(Ingestion(), [Fact("Lulu", "coffee")], message: "Lulu brought coffee.")).Should().ContainSingle().Subject;

        end.Name.Should().Be("Lulu");
        end.Reference!.EntityId.Should().Be("person-lucia");
        end.Reference.Quote.Should().Be("Lulu");
    }

    [Fact]
    public async Task A_possessives_owner_is_not_the_ends_referent()
    {
        _live.Add(Held("Lucia Ferro", "person-lucia"));

        (await Ends(Ingestion(), [Fact("Lucia Ferro's brother", "coffee")])).Should().BeEmpty("the brother is meant, not Lucia");
    }

    [Fact]
    public async Task An_end_holding_only_part_of_a_stored_name_binds_nothing()
    {
        _live.Add(Held("Marco Bellini", "person-marco"));

        (await Ends(Ingestion(), [Fact("Marco", "coffee")], message: "Marco came for coffee."))
            .Should().BeEmpty("a short form is not the whole stored name");
    }

    [Fact]
    public async Task Two_holders_of_names_inside_the_end_abstain()
    {
        _live.Add(Held("Marco Bellini", "person-marco"));
        _live.Add(Held("Marco", "person-marco-2"));

        (await Ends(Ingestion(), [Fact("Lucia Ferro", "Marco Bellini")])).Should().BeEmpty("which one the end means is not settled by name");
    }

    [Fact]
    public async Task A_name_the_reader_refused_as_another_person_is_disputed_and_binds_nothing()
    {
        _live.Add(Held("Marco Bellini", "person-marco"));
        _refused.Add(Refused("Marco Bellini", "gated_different", "person-marco"));

        (await Ends(Ingestion(), [Fact("Lucia Ferro", "Marco Bellini")])).Should().BeEmpty("the store has met another Marco Bellini");
    }

    [Fact]
    public async Task An_unsure_refusal_of_the_same_name_disputes_it_too()
    {
        _live.Add(Held("Marco Bellini", "person-marco"));
        _refused.Add(Refused("Marco Bellini", "gated_unsure", "person-marco"));

        (await Ends(Ingestion(), [Fact("Lucia Ferro", "Marco Bellini")])).Should().BeEmpty();
    }

    [Fact]
    public async Task A_refusal_of_another_name_or_for_another_reason_is_no_dispute()
    {
        _live.Add(Held("Marco Bellini", "person-marco"));
        _refused.Add(Refused("Marco", "gated_different", "person-marco"));
        _refused.Add(Refused("Marco Bellini", "gated_unsupported_quote", "person-marco"));

        (await Ends(Ingestion(), [Fact("Lucia Ferro", "Marco Bellini")])).Should().ContainSingle()
            .Which.Reference!.EntityId.Should().Be("person-marco");
    }

    [Fact]
    public async Task A_backend_that_cannot_tell_disputes_binds_nothing()
    {
        _live.Add(Held("Marco Bellini", "person-marco"));
        _disputesUnknown = true;

        (await Ends(Ingestion(), [Fact("Lucia Ferro", "Marco Bellini")])).Should().BeEmpty();
    }

    [Fact]
    public async Task Another_owners_entity_is_never_bound()
    {
        _live.Add(Held("Marco Bellini", "person-marco", owner: "intruder"));

        (await Ends(Ingestion(), [Fact("Lucia Ferro", "Marco Bellini")])).Should().BeEmpty();
    }

    [Theory]
    [InlineData("user")]
    [InlineData("I")]
    public async Task The_user_is_never_a_fact_end_to_bind(string self)
    {
        _live.Add(Held(self, "person-self"));

        (await Ends(Ingestion(), [Fact(self, "the plans")], message: "I sent the plans.")).Should().BeEmpty();
    }

    [Fact]
    public async Task An_end_a_mention_of_this_turn_holds_is_left_to_that_mention()
    {
        _live.Add(Held("Marco Bellini", "person-marco"));

        (await Ends(Ingestion(), [Fact("Lucia Ferro", "Marco Bellini")], [new() { Name = "Marco", Type = "PERSON", Confidence = 1 }]))
            .Should().BeEmpty("the turn's own mention of Marco decides who is meant");
    }

    [Fact]
    public async Task A_thing_is_not_bound_by_name()
    {
        _live.Add(Held("Blue Bike", "thing-bike", type: "OBJECT"));

        (await Ends(Ingestion(), [Fact("user", "Blue Bike")], message: "I sold the Blue Bike.")).Should().BeEmpty();
    }

    [Fact]
    public async Task An_end_already_bound_once_this_turn_is_bound_once()
    {
        _live.Add(Held("Marco Bellini", "person-marco"));

        (await Ends(Ingestion(), [Fact("Lucia Ferro", "Marco Bellini"), Fact("Marco Bellini", "coffee")]))
            .Should().ContainSingle();
    }

    [Fact]
    public async Task Each_holder_is_read_once_for_disputes()
    {
        _live.Add(Held("Marco Bellini", "person-marco"));
        _live.Add(Held("Lucia Ferro", "person-lucia"));

        var ends = await Ends(Ingestion(), [Fact("Lucia Ferro", "Marco Bellini")]);

        ends.Select(end => end.Reference!.EntityId).Should().BeEquivalentTo(["person-lucia", "person-marco"]);
        await _store.Received(1).ListRefusedNameRecordsAsync(Arg.Any<IReadOnlyCollection<string>>(), Owner, Arg.Any<CancellationToken>());
    }
}
