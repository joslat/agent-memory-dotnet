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
    // What the live-identities read leaves out by contract: shadows of Confirmed or Pending decisions, and entities merged away.
    private readonly HashSet<string> _notLive = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> _vetoes = new(StringComparer.Ordinal);
    private readonly List<string> _calls = [];

    public CopyJoinPassTests()
    {
        _decisions.SupportsHeldRecordPass.Returns(true);
        _decisions.ListLiveIdentitiesAsync(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var owner = call.ArgAt<string>(0);
                var types = call.ArgAt<IReadOnlyCollection<string>>(1);
                return (IReadOnlyList<LiveIdentity>)_stored
                    .Where(e => e.OwnerId == owner && types.Contains(e.Type) && !_notLive.Contains(e.EntityId))
                    .OrderBy(e => e.CreatedAtUtc).ThenBy(e => e.EntityId, StringComparer.Ordinal)
                    .Select(e => new LiveIdentity(e.EntityId, e.Type, e.Name, e.Aliases, e.CreatedAtUtc,
                        _evidence.TryGetValue(e.EntityId, out var ids) ? ids : [], _vetoes.TryGetValue(e.EntityId, out var vetoed) ? vetoed : []))
                    .ToList();
            });
        _decisions.RecordCopyJoinAsync(Owner, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => { _calls.Add($"record {call.ArgAt<string>(1)}>{call.ArgAt<string>(2)} {call.ArgAt<string>(3)}"); return Task.CompletedTask; });
        _decisions.MoveCopyEvidenceAsync(Owner, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(call => { _calls.Add($"move {call.ArgAt<string>(1)}>{call.ArgAt<string>(2)} [{string.Join(',', call.ArgAt<IReadOnlyCollection<string>>(3))}]"); return Task.CompletedTask; });
        _entities.GetByIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => _stored.FirstOrDefault(e => e.EntityId == call.ArgAt<string>(0)));
        _entities.MergeEntitiesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                _merges.Add((call.ArgAt<string>(0), call.ArgAt<string>(1)));
                _calls.Add($"merge {call.ArgAt<string>(0)}>{call.ArgAt<string>(1)}");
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
        await _decisions.DidNotReceive().ListLiveIdentitiesAsync(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task With_pending_identities_joined_the_pass_reads_the_list_that_keeps_pending_observations()
    {
        // COPY-JOIN-PENDING (REGISTER 30 Dec): a Pending decision keeps a separate identity with a reviewable proposal, so its
        // observation may be a copy or a holder; only a Confirmed decision's observation stays a shadow.
        Stored("ana-lopez", "Ana Lopez"); Stored("ana", "Ana");
        _evidence["ana-lopez"] = ["m1"]; _evidence["ana"] = ["m4"];
        _decisions.ListLiveIdentitiesIncludingPendingAsync(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(call => _decisions.ListLiveIdentitiesAsync(call.ArgAt<string>(0), call.ArgAt<IReadOnlyCollection<string>>(1), call.ArgAt<CancellationToken>(2)));

        var report = await Pass(new CopyJoinPassOptions { Enabled = true, JoinPendingIdentities = true }).RunAsync(Owner);

        await _decisions.Received(1).ListLiveIdentitiesIncludingPendingAsync(Owner, Arg.Is<IReadOnlyCollection<string>>(t => t.Single() == "PERSON"), Arg.Any<CancellationToken>());
        report.Joined.Should().Be(1);
        _merges.Should().Equal(("ana", "ana-lopez"));
    }

    [Fact]
    public async Task Without_the_switch_the_pass_never_reads_pending_observations()
    {
        Stored("ana-lopez", "Ana Lopez"); Stored("ana", "Ana");
        _evidence["ana-lopez"] = ["m1"]; _evidence["ana"] = ["m4"];

        await Pass().RunAsync(Owner);

        await _decisions.DidNotReceive().ListLiveIdentitiesIncludingPendingAsync(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>());
        new CopyJoinPassOptions().JoinPendingIdentities.Should().BeFalse();
    }

    [Fact]
    public async Task The_pass_reads_live_identities_and_never_the_plain_type_read()
    {
        Stored("ana-lopez", "Ana Lopez"); Stored("ana", "Ana");
        _evidence["ana-lopez"] = ["m1"]; _evidence["ana"] = ["m4"];

        await Pass().RunAsync(Owner);

        await _decisions.Received(1).ListLiveIdentitiesAsync(Owner, Arg.Is<IReadOnlyCollection<string>>(t => t.Single() == "PERSON"), Arg.Any<CancellationToken>());
        await _entities.DidNotReceive().GetByTypeWithoutEmbeddingAsync(Arg.Any<string>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_observation_shadow_of_a_confirmed_decision_is_neither_a_copy_nor_a_holder()
    {
        Stored("ana-lopez", "Ana Lopez"); Stored("ana", "Ana");
        Stored("shadow-ana-ruiz", "Ana Ruiz");   // a Confirmed decision's observation: it would make a second holder
        Stored("shadow-ana", "Ana");             // a Confirmed decision's observation: it would be a second copy
        _notLive.UnionWith(["shadow-ana-ruiz", "shadow-ana"]);
        _evidence["ana-lopez"] = ["m1"]; _evidence["ana"] = ["m4"]; _evidence["shadow-ana-ruiz"] = ["m8"]; _evidence["shadow-ana"] = ["m9"];

        var report = await Pass().RunAsync(Owner);

        _merges.Should().Equal(("ana", "ana-lopez"));
        report.Considered.Should().Be(1);
        report.SeveralHolders.Should().Be(0);
        report.Joined.Should().Be(1);
    }

    [Fact]
    public async Task An_entity_merged_away_is_neither_a_copy_nor_a_holder()
    {
        Stored("ana-lopez", "Ana Lopez"); Stored("ana", "Ana");
        Stored("old-ana-ruiz", "Ana Ruiz"); Stored("old-ana", "Ana");
        _notLive.UnionWith(["old-ana-ruiz", "old-ana"]);
        _evidence["ana-lopez"] = ["m1"]; _evidence["ana"] = ["m4"]; _evidence["old-ana-ruiz"] = ["m8"]; _evidence["old-ana"] = ["m9"];

        var report = await Pass().RunAsync(Owner);

        _merges.Should().Equal(("ana", "ana-lopez"));
        report.Considered.Should().Be(1);
        report.SeveralHolders.Should().Be(0);
    }

    [Theory]
    [InlineData("ana", "ana-lopez")]
    [InlineData("ana-lopez", "ana")]
    public async Task A_pair_either_side_lists_as_vetoed_is_not_joined_and_is_counted(string vetoing, string vetoed)
    {
        Stored("ana-lopez", "Ana Lopez"); Stored("ana", "Ana");
        _evidence["ana-lopez"] = ["m1"]; _evidence["ana"] = ["m4"];
        _vetoes[vetoing] = [vetoed];

        var report = await Pass().RunAsync(Owner);

        _merges.Should().BeEmpty();
        report.Vetoed.Should().Be(1);
        report.Joined.Should().Be(0);
        report.Considered.Should().Be(1);
        _calls.Should().BeEmpty("a vetoed pair leaves no record and moves nothing");
    }

    [Fact]
    public async Task A_veto_of_another_entity_does_not_stop_the_join()
    {
        Stored("ana-lopez", "Ana Lopez"); Stored("ana", "Ana");
        _evidence["ana-lopez"] = ["m1"]; _evidence["ana"] = ["m4"];
        _vetoes["ana"] = ["someone-else"];

        var report = await Pass().RunAsync(Owner);

        _merges.Should().Equal(("ana", "ana-lopez"));
        report.Vetoed.Should().Be(0);
    }

    [Fact]
    public async Task A_join_is_recorded_before_its_merge_and_its_evidence_moves_after_it()
    {
        Stored("ana-lopez", "Ana Lopez"); Stored("ana", "Ana");
        _evidence["ana-lopez"] = ["m1"]; _evidence["ana"] = ["m4", "m7"];

        await Pass().RunAsync(Owner);

        _calls.Should().Equal("record ana>ana-lopez joining", "merge ana>ana-lopez", "record ana>ana-lopez joined", "move ana>ana-lopez [m4,m7]");
    }

    [Fact]
    public async Task A_merge_the_store_declines_moves_no_evidence()
    {
        Stored("ana-lopez", "Ana Lopez"); Stored("ana", "Ana");
        _evidence["ana-lopez"] = ["m1"]; _evidence["ana"] = ["m4"];
        _entities.MergeEntitiesAsync("ana", "ana-lopez", Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>()).Returns(false);

        await Pass().RunAsync(Owner);

        _calls.Should().NotContain(call => call.StartsWith("move", StringComparison.Ordinal));
        _calls.Should().Contain("record ana>ana-lopez join refused", "a declined merge must not leave the copy recorded as joined");
        _calls.Should().NotContain("record ana>ana-lopez joined");
    }

    [Fact]
    public void Options_reject_an_empty_type_list()
    {
        var identity = new IdentityResolutionOptions { Enabled = true, CopyJoinPass = new CopyJoinPassOptions { Enabled = true, Types = [] } };

        var act = () => IdentityConfiguration.Capture(identity, true, contextRootedLookup: false);

        act.Should().Throw<Exception>().WithMessage("*CopyJoinPass.Types*");
    }
}
