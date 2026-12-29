using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// The copy-join pass (MERGE-CEILING, REGISTER 29 Dec): at a session's end, a stored person known only by one word joins the
/// single stored person of the same type whose full name starts with that word, when the two were never said in one message.
/// The join is the entity merge every other path uses; the copy is then retired and the survivor embedded again.
/// </summary>
public sealed class CopyJoinPassTests
{
    private const string Owner = "owner";

    private readonly IIdentityDecisionRepository _decisions = Substitute.For<IIdentityDecisionRepository>();
    private readonly IEntityRepository _entities = Substitute.For<IEntityRepository>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly List<Entity> _stored = [];
    private readonly Dictionary<string, IReadOnlyList<string>> _evidence = new(StringComparer.Ordinal);
    private readonly List<(string Source, string Target)> _merges = [];

    public CopyJoinPassTests()
    {
        _decisions.SupportsHeldRecordPass.Returns(true);
        _entities.GetByTypeWithoutEmbeddingAsync(Arg.Any<string>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => (IReadOnlyList<Entity>)_stored.Where(e => e.Type == call.ArgAt<string>(0)).ToList());
        _entities.GetByIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => _stored.FirstOrDefault(e => e.EntityId == call.ArgAt<string>(0)));
        _decisions.GetEntityEvidenceMessageIdsAsync(Arg.Any<IReadOnlyCollection<string>>(), Owner, Arg.Any<CancellationToken>())
            .Returns(call => (IReadOnlyDictionary<string, IReadOnlyList<string>>)call.ArgAt<IReadOnlyCollection<string>>(0)
                .Where(_evidence.ContainsKey).ToDictionary(id => id, id => _evidence[id], StringComparer.Ordinal));
        _entities.MergeEntitiesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                _merges.Add((call.ArgAt<string>(0), call.ArgAt<string>(1)));
                return true;
            });
        _entities.InvalidateAsync(Arg.Any<string>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>()).Returns(true);
        _embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([0.5f, 0.5f]);
    }

    private void Stored(string id, string name, string type = "PERSON", string owner = Owner, params string[] aliases) =>
        _stored.Add(new Entity
        {
            EntityId = id, Name = name, Type = type, OwnerId = owner, Aliases = aliases, Confidence = 1,
            CreatedAtUtc = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero).AddMinutes(_stored.Count),
        });

    private CopyJoinPass Pass(CopyJoinPassOptions? options = null)
    {
        var identity = new IdentityResolutionOptions { Enabled = true, CopyJoinPass = options ?? new CopyJoinPassOptions { Enabled = true } };
        return new CopyJoinPass(IdentityConfiguration.Capture(identity, true, contextRootedLookup: false), _decisions, _entities, _embeddings);
    }

    [Fact]
    public async Task A_one_word_person_joins_the_single_full_name_that_starts_with_its_word()
    {
        Stored("ana-lopez", "Ana Lopez"); Stored("ana", "Ana"); Stored("marta", "Marta");
        _evidence["ana-lopez"] = ["m1"]; _evidence["ana"] = ["m4", "m7"]; _evidence["marta"] = ["m2"];

        var report = await Pass().RunAsync(Owner);

        _merges.Should().Equal(("ana", "ana-lopez"));
        await _entities.Received(1).InvalidateAsync("ana", Arg.Is<MemoryScope?>(s => s!.OwnerId == Owner && !s.IncludeShared), Arg.Any<CancellationToken>());
        await _entities.Received(1).UpdateEmbeddingAsync("ana-lopez", Arg.Any<float[]>(), Arg.Any<CancellationToken>());
        await _embeddings.Received(1).EmbedAsync("Ana Lopez", Arg.Any<CancellationToken>());
        report.Joined.Should().Be(1);
        report.Considered.Should().Be(2);
        report.NoHolder.Should().Be(1);
        report.Joins.Should().Equal(new CopyJoin("ana", "ana-lopez", "ana"));
    }

    [Fact]
    public async Task Two_full_names_with_the_word_leave_the_copy_alone()
    {
        Stored("ana-lopez", "Ana Lopez"); Stored("ana-ruiz", "Ana Ruiz"); Stored("ana", "Ana");
        _evidence["ana-lopez"] = ["m1"]; _evidence["ana-ruiz"] = ["m2"]; _evidence["ana"] = ["m4"];

        var report = await Pass().RunAsync(Owner);

        _merges.Should().BeEmpty();
        report.SeveralHolders.Should().Be(1);
        report.Joined.Should().Be(0);
    }

    [Fact]
    public async Task Two_identities_said_in_one_message_are_never_joined()
    {
        Stored("ana-lopez", "Ana Lopez"); Stored("ana", "Ana");
        _evidence["ana-lopez"] = ["m1", "m5"]; _evidence["ana"] = ["m5"];

        var report = await Pass().RunAsync(Owner);

        _merges.Should().BeEmpty();
        report.SaidTogether.Should().Be(1);
    }

    [Fact]
    public async Task A_copy_known_by_a_full_name_as_well_is_not_a_one_word_copy()
    {
        Stored("ana-lopez", "Ana Lopez"); Stored("ana", "Ana", aliases: "Ana Garcia");
        _evidence["ana-lopez"] = ["m1"]; _evidence["ana"] = ["m4"];

        var report = await Pass().RunAsync(Owner);

        _merges.Should().BeEmpty();
        report.Considered.Should().Be(0);
    }

    [Fact]
    public async Task Names_match_whatever_their_case_and_spacing()
    {
        Stored("ana-lopez", "  ana   LOPEZ "); Stored("ana", "ANA");
        _evidence["ana-lopez"] = ["m1"]; _evidence["ana"] = ["m4"];

        await Pass().RunAsync(Owner);

        _merges.Should().Equal(("ana", "ana-lopez"));
    }

    [Fact]
    public async Task Only_the_configured_types_are_joined_and_people_by_default()
    {
        Stored("central-park", "Central Park", "LOCATION"); Stored("central", "Central", "LOCATION");
        _evidence["central-park"] = ["m1"]; _evidence["central"] = ["m4"];

        (await Pass().RunAsync(Owner)).Joined.Should().Be(0);
        _merges.Should().BeEmpty();
        new CopyJoinPassOptions().Types.Should().Equal("PERSON");

        (await Pass(new CopyJoinPassOptions { Enabled = true, Types = ["LOCATION"] }).RunAsync(Owner)).Joined.Should().Be(1);
        _merges.Should().Equal(("central", "central-park"));
    }

    [Fact]
    public async Task A_person_of_another_type_or_owner_is_never_a_holder()
    {
        Stored("ana-lopez-co", "Ana Lopez", "ORGANIZATION"); Stored("ana-lopez-other", "Ana Lopez", owner: "someone-else"); Stored("ana", "Ana");
        _evidence["ana-lopez-co"] = ["m1"]; _evidence["ana-lopez-other"] = ["x1"]; _evidence["ana"] = ["m4"];

        var report = await Pass().RunAsync(Owner);

        _merges.Should().BeEmpty();
        report.NoHolder.Should().Be(1);
    }

    [Fact]
    public async Task Two_copies_of_the_word_both_join_and_the_survivor_is_embedded_once()
    {
        Stored("ana-lopez", "Ana Lopez"); Stored("ana-1", "Ana"); Stored("ana-2", "ana");
        _evidence["ana-lopez"] = ["m1"]; _evidence["ana-1"] = ["m4"]; _evidence["ana-2"] = ["m6"];

        var report = await Pass().RunAsync(Owner);

        _merges.Should().Equal(("ana-1", "ana-lopez"), ("ana-2", "ana-lopez"));
        report.Joined.Should().Be(2);
        await _entities.Received(1).UpdateEmbeddingAsync("ana-lopez", Arg.Any<float[]>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_second_copy_said_with_the_first_is_kept_apart_after_the_first_joins()
    {
        Stored("ana-lopez", "Ana Lopez"); Stored("ana-1", "Ana"); Stored("ana-2", "Ana");
        _evidence["ana-lopez"] = ["m1"]; _evidence["ana-1"] = ["m4"]; _evidence["ana-2"] = ["m4", "m6"];

        var report = await Pass().RunAsync(Owner);

        _merges.Should().Equal(("ana-1", "ana-lopez"));
        report.SaidTogether.Should().Be(1);
    }

    [Fact]
    public async Task A_merge_the_store_declines_is_counted_and_nothing_else_moves()
    {
        Stored("ana-lopez", "Ana Lopez"); Stored("ana", "Ana");
        _evidence["ana-lopez"] = ["m1"]; _evidence["ana"] = ["m4"];
        _entities.MergeEntitiesAsync("ana", "ana-lopez", Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>()).Returns(false);

        var report = await Pass().RunAsync(Owner);

        report.Refused.Should().Be(1);
        report.Joined.Should().Be(0);
        await _entities.DidNotReceive().InvalidateAsync(Arg.Any<string>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
        await _entities.DidNotReceive().UpdateEmbeddingAsync(Arg.Any<string>(), Arg.Any<float[]>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_backend_without_evidence_reads_joins_nothing_and_reads_nothing()
    {
        _decisions.SupportsHeldRecordPass.Returns(false);
        Stored("ana-lopez", "Ana Lopez"); Stored("ana", "Ana");

        var report = await Pass().RunAsync(Owner);

        report.Should().BeEquivalentTo(new CopyJoinPassReport());
        await _entities.DidNotReceive().GetByTypeWithoutEmbeddingAsync(Arg.Any<string>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Options_reject_an_empty_type_list()
    {
        var identity = new IdentityResolutionOptions { Enabled = true, CopyJoinPass = new CopyJoinPassOptions { Enabled = true, Types = [] } };

        var act = () => IdentityConfiguration.Capture(identity, true, contextRootedLookup: false);

        act.Should().Throw<Exception>().WithMessage("*CopyJoinPass.Types*");
    }
}
