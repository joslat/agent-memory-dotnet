using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core;
using AgentMemory.Core.Resolution;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// The new-person review (NEW-PERSON-REVIEW, REGISTER 29 Dec): at a session's end, each person first evidenced in the session is
/// put to the reader with that session's messages and the owner's earlier people (most recently mentioned first, with facts said
/// before the session); a "same" answer joins the new entity to the earlier person through the entity merge, unless a veto or a
/// shared message says they are two. Every answer is recorded on the new entity before any merge.
/// </summary>
public sealed class NewPersonReviewPassTests
{
    private const string Owner = "owner";

    private readonly IIdentityDecisionRepository _decisions = Substitute.For<IIdentityDecisionRepository>();
    private readonly IEntityRepository _entities = Substitute.For<IEntityRepository>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly IIdentityAdjudicator _reader = Substitute.For<IIdentityAdjudicator>();
    private readonly List<LiveIdentity> _identities = [];
    private readonly Dictionary<string, IdentityReviewView> _views = new(StringComparer.Ordinal);
    private readonly List<string> _calls = [];
    private readonly List<IdentityAdjudicationRequest> _requests = [];
    private string? _reply = """{"same": "P1", "sure": true}""";

    public NewPersonReviewPassTests()
    {
        _decisions.SupportsHeldRecordPass.Returns(true);
        var at = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
        _decisions.ListOwnerMessagesAsync(Owner, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<OwnerMessageText>)
        [
            new("m1", "s1", "Anna is my sister.", at),
            new("m2", "s1", "Bob and Anna went to Lyon.", at.AddMinutes(1)),
            new("m3", "s2", "Annie called me today.", at.AddDays(1)),
            new("m4", "s2", "She is moving soon.", at.AddDays(1).AddMinutes(1)),
        ]);
        Person("anna", "Anna", 0, "m1", "m2");
        Person("bob", "Bob", 1, "m2");
        Person("annie", "Annie", 2, "m3");
        _views["anna"] = new("anna", null, [new("f1", "Anna is sister of user", ["m1"]), new("f2", "Anna moves to Paris", ["m3"])]);
        _decisions.ListLiveIdentitiesWithEvidenceAsync(Owner, Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(_ => (IReadOnlyList<LiveIdentity>)_identities.ToList());
        _decisions.ReadIdentityReviewViewsAsync(Arg.Any<IReadOnlyCollection<string>>(), Owner, Arg.Any<CancellationToken>())
            .Returns(call => (IReadOnlyDictionary<string, IdentityReviewView>)call.ArgAt<IReadOnlyCollection<string>>(0)
                .Where(_views.ContainsKey).ToDictionary(id => id, id => _views[id]));
        _decisions.RecordNewPersonReviewAsync(Owner, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<IReadOnlyDictionary<string, string>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                _calls.Add($"record {call.ArgAt<string>(1)} {call.ArgAt<string>(2)} pick={call.ArgAt<string?>(4)} shown={string.Join(',',
                    call.ArgAt<IReadOnlyDictionary<string, string>>(5).OrderBy(p => p.Value, StringComparer.Ordinal).Select(p => p.Value + ":" + p.Key))}");
                return Task.CompletedTask;
            });
        _decisions.MoveCopyEvidenceAsync(Owner, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(call => { _calls.Add($"move {call.ArgAt<string>(1)}>{call.ArgAt<string>(2)} [{string.Join(',', call.ArgAt<IReadOnlyCollection<string>>(3))}]"); return Task.CompletedTask; });
        _entities.MergeEntitiesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => { _calls.Add($"merge {call.ArgAt<string>(0)}>{call.ArgAt<string>(1)}"); return true; });
        _entities.InvalidateAsync(Arg.Any<string>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => { _calls.Add($"retire {call.ArgAt<string>(0)}"); return true; });
        _entities.GetByIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => new Entity { EntityId = call.ArgAt<string>(0), Name = "Anna", Type = "PERSON", OwnerId = Owner, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
        _embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([0.5f, 0.5f]);
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => { _requests.Add(call.ArgAt<IdentityAdjudicationRequest>(0)); return Task.FromResult(_reply); });
    }

    private void Person(string id, string name, int order, params string[] evidence) =>
        _identities.Add(new LiveIdentity(id, "PERSON", name, [], new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(order), evidence, []));

    private NewPersonReviewPass Pass(Action<NewPersonReviewOptions>? configure = null)
    {
        var identity = new IdentityResolutionOptions { Enabled = true };
        identity.NewPersonReview.Enabled = true;
        configure?.Invoke(identity.NewPersonReview);
        return new NewPersonReviewPass(IdentityConfiguration.Capture(identity, true, contextRootedLookup: false), _decisions, _entities, _embeddings,
            _reader, TimeProvider.System);
    }

    [Fact]
    public async Task With_pending_people_included_the_review_reads_the_list_that_keeps_pending_observations()
    {
        // NPR-PENDING-END (REGISTER 30 Dec): a Pending decision keeps a separate identity with a reviewable proposal; the review
        // left it out as a shadow, so a person known only through a held mention was never shown nor reviewed.
        _decisions.ListLiveIdentitiesWithEvidenceIncludingPendingAsync(Owner, Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(_ => (IReadOnlyList<LiveIdentity>)_identities.ToList());

        var report = await Pass(o => o.IncludePendingIdentities = true).RunAsync(Owner, "s2");

        await _decisions.Received(1).ListLiveIdentitiesWithEvidenceIncludingPendingAsync(Owner,
            Arg.Is<IReadOnlyCollection<string>>(t => t.Single() == "PERSON"), Arg.Any<CancellationToken>());
        await _decisions.DidNotReceive().ListLiveIdentitiesWithEvidenceAsync(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>());
        report.Joined.Should().Be(1);
    }

    [Fact]
    public async Task Without_pending_people_included_the_review_never_reads_pending_observations()
    {
        await Pass().RunAsync(Owner, "s2");

        await _decisions.DidNotReceive().ListLiveIdentitiesWithEvidenceIncludingPendingAsync(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(),
            Arg.Any<CancellationToken>());
        await _decisions.Received(1).ListLiveIdentitiesWithEvidenceAsync(Owner, Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_recognised_new_person_joins_the_earlier_one_and_the_record_comes_first()
    {
        var report = await Pass().RunAsync(Owner, "s2");

        report.Should().BeEquivalentTo(new NewPersonReviewReport
        {
            NewInSession = 1, Asked = 1, Joined = 1, Joins = [new CopyJoin("annie", "anna", "new-person-review")],
        });
        _calls.Should().Equal(
            "record annie joining pick=anna shown=P1:anna,P2:bob",
            "merge annie>anna",
            "record annie joined pick=anna shown=P1:anna,P2:bob",
            "retire annie",
            "move annie>anna [m3]");
        await _entities.Received(1).UpdateEmbeddingAsync("anna", Arg.Any<float[]>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_reader_sees_the_session_and_the_earlier_people_most_recent_first_with_facts_said_before_the_session()
    {
        await Pass().RunAsync(Owner, "s2");

        _requests.Should().ContainSingle();
        _requests[0].SystemInstructions.Should().Be(NewPersonReviewPass.SystemInstructions);
        _requests[0].VerdictReply.Should().BeTrue();
        using var data = JsonDocument.Parse(_requests[0].DataJson);
        data.RootElement.GetProperty("new person").GetString().Should().Be("Annie");
        data.RootElement.GetProperty("conversation").EnumerateArray().Select(m => m.GetString()).Should()
            .Equal("Annie called me today.", "She is moving soon.");
        var people = data.RootElement.GetProperty("stored people").EnumerateArray().ToArray();
        people.Select(p => p.GetProperty("id").GetString()).Should().Equal("P1", "P2");
        people[0].GetProperty("names").EnumerateArray().Select(n => n.GetString()).Should().Equal("Anna");
        // f2 was said in the session itself: not shown.
        people[0].GetProperty("facts").EnumerateArray().Select(f => f.GetString()).Should().Equal("Anna is sister of user");
        people[1].GetProperty("facts").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task A_new_answer_is_recorded_and_nothing_moves()
    {
        _reply = """{"same": null, "sure": true}""";

        var report = await Pass().RunAsync(Owner, "s2");

        report.AnsweredNew.Should().Be(1);
        report.Joined.Should().Be(0);
        _calls.Should().Equal("record annie new pick= shown=P1:anna,P2:bob");
        await _entities.DidNotReceiveWithAnyArgs().MergeEntitiesAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task A_recorded_veto_keeps_the_two_apart()
    {
        _identities[2] = _identities[2] with { VetoedEntityIds = ["anna"] };

        var report = await Pass().RunAsync(Owner, "s2");

        report.Vetoed.Should().Be(1);
        _calls.Should().Equal("record annie vetoed pick=anna shown=P1:anna,P2:bob");
    }

    [Fact]
    public async Task Two_said_in_one_message_are_kept_apart()
    {
        _identities[2] = _identities[2] with { EvidenceMessageIds = ["m3", "m2"] };
        _identities[1] = _identities[1] with { EvidenceMessageIds = ["m1"] };

        // annie's first evidence is now m2 (session 1): she is not new in session 2 and nothing is asked.
        var report = await Pass().RunAsync(Owner, "s2");
        report.NewInSession.Should().Be(0);

        _identities[2] = _identities[2] with { EvidenceMessageIds = ["m3"] };
        _identities[0] = _identities[0] with { EvidenceMessageIds = ["m1", "m3"] };
        report = await Pass().RunAsync(Owner, "s2");

        report.SaidTogether.Should().Be(1);
        _calls.Should().Equal("record annie said together pick=anna shown=P1:anna,P2:bob");
    }

    [Fact]
    public async Task Sure_picks_only_leaves_an_unsure_same_alone()
    {
        _reply = """{"same": "P1", "sure": false}""";

        (await Pass().RunAsync(Owner, "s2")).Joined.Should().Be(1);
        _calls.Clear();
        var report = await Pass(o => o.SurePicksOnly = true).RunAsync(Owner, "s2");

        report.Unsure.Should().Be(1);
        report.Joined.Should().Be(0);
        _calls.Should().Equal("record annie unsure pick=anna shown=P1:anna,P2:bob");
    }

    [Fact]
    public async Task A_person_an_earlier_run_reviewed_is_not_asked_again()
    {
        _views["annie"] = new("annie", "new-person-review", []);

        var report = await Pass().RunAsync(Owner, "s2");

        report.SkippedExisting.Should().Be(1);
        _requests.Should().BeEmpty();
        _calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{"same": "P9", "sure": true}""", "off the list")]
    [InlineData("not json", "reader failed")]
    [InlineData(null, "reader failed")]
    public async Task An_answer_naming_no_person_shown_or_none_at_all_joins_nothing(string? reply, string recorded)
    {
        _reply = reply;

        var report = await Pass().RunAsync(Owner, "s2");

        report.ReaderFailed.Should().Be(1);
        _calls.Should().Equal($"record annie {recorded} pick= shown=P1:anna,P2:bob");
    }

    [Fact]
    public async Task A_reader_that_throws_is_a_failed_answer_and_the_pass_goes_on()
    {
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("down"));

        var report = await Pass().RunAsync(Owner, "s2");

        report.ReaderFailed.Should().Be(1);
        report.Joined.Should().Be(0);
    }

    [Fact]
    public async Task A_join_that_fails_is_a_refusal_and_the_pass_goes_on()
    {
        _entities.MergeEntitiesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("store"));

        var report = await Pass().RunAsync(Owner, "s2");

        report.Refused.Should().Be(1);
        report.Joins.Should().BeEmpty();
    }

    [Fact]
    public async Task The_first_session_has_no_earlier_people_and_nothing_is_asked()
    {
        var report = await Pass().RunAsync(Owner, "s1");

        report.Should().BeEquivalentTo(new NewPersonReviewReport { NewInSession = 2, NoEarlierPeople = 2 });
        _requests.Should().BeEmpty();
    }

    [Fact]
    public async Task At_most_max_people_are_shown_the_most_recent_first()
    {
        await Pass(o => o.MaxPeople = 1).RunAsync(Owner, "s2");

        using var data = JsonDocument.Parse(_requests.Single().DataJson);
        data.RootElement.GetProperty("stored people").EnumerateArray().Select(p => p.GetProperty("names")[0].GetString()).Should().Equal("Anna");
    }

    [Theory]
    [InlineData("""{"same": "p2", "sure": "true"}""", "P2", true)]
    [InlineData("""x {"same": "null", "sure": false} y""", null, false)]
    [InlineData("""{"same": "  ", "sure": true}""", null, true)]
    [InlineData("""{"sure": true}""", null, true)]
    public void The_reply_parse_reads_same_and_sure(string reply, string? same, bool sure) =>
        NewPersonReviewPass.ParseAnswer(reply).Should().Be((same, sure));

    [Fact]
    public void Off_by_default_nothing_resolves_the_review()
    {
        using var provider = Build(enabled: false);
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetService<INewPersonReviewPass>().Should().BeNull();
        new IdentityResolutionOptions().NewPersonReview.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Enabled_with_identity_active_the_review_resolves()
    {
        using var provider = Build(enabled: true);
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetService<INewPersonReviewPass>().Should().BeOfType<NewPersonReviewPass>();
    }

    [Fact]
    public async Task The_session_end_runs_held_then_review_then_copy_join()
    {
        var order = new List<string>();
        var held = Substitute.For<IHeldRecordPass>();
        held.RunAsync(Owner, "s2", Arg.Any<CancellationToken>()).Returns(_ => { order.Add("held"); return new HeldRecordPassReport(); });
        var review = Substitute.For<INewPersonReviewPass>();
        review.RunAsync(Owner, "s2", Arg.Any<CancellationToken>()).Returns(_ => { order.Add("review"); return new NewPersonReviewReport { Joined = 1 }; });
        var join = Substitute.For<ICopyJoinPass>();
        join.RunAsync(Owner, Arg.Any<CancellationToken>()).Returns(_ => { order.Add("copy"); return new CopyJoinPassReport(); });

        var ended = await new IdentitySessionEnd(held, join, review).RunAsync(Owner, "s2");

        order.Should().Equal("held", "review", "copy");
        ended.NewPersonReview!.Joined.Should().Be(1);
        (await new IdentitySessionEnd(held, join).RunAsync(Owner, "s2")).NewPersonReview.Should().BeNull();
    }

    private static ServiceProvider Build(bool enabled)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAgentMemoryCore(_ => { });
        services.Configure<IdentityResolutionOptions>(o => { o.Enabled = true; o.NewPersonReview.Enabled = enabled; });
        services.AddSingleton(Substitute.For<IMemoryWriter>());
        services.AddSingleton(Substitute.For<IIdentityDecisionRepository>());
        services.AddSingleton(Substitute.For<IIdentityCandidateProvider>());
        services.AddSingleton(Substitute.For<IEntityRepository>());
        services.AddSingleton(Substitute.For<IFactRepository>());
        services.AddSingleton(Substitute.For<IEmbeddingOrchestrator>());
        services.AddSingleton(Substitute.For<IIdentityAdjudicator>());
        return services.BuildServiceProvider();
    }
}
