using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.Extraction;

/// <summary>
/// The held-record pass (design 41): at a session's end, each unresolved-mention record of the session is decided by a
/// pluggable decider (the reader is one), and a pick is linked through the HELD-FOLLOW path (a pending decision, then a
/// review that confirms it). These tests drive the orchestration with a scripted decider and the reader decider apart.
/// </summary>
public sealed class HeldRecordPassTests
{
    private const string Owner = "owner";
    private const string Session = "owner-s3";

    // Nine messages in three sessions of three: s1 on 1 Jan, s2 on 8 Jan, s3 on 15 Jan, two minutes apart.
    private static readonly string[] Texts =
    [
        "Ana is my sister from Lyon.", "Ana lives near the river.", "She works at the school.",
        "I met Marta at the market.", "Ana, my colleague, joined the team.", "She sits next to me.",
        "Today I had coffee.", "Ana called me this morning.", "We talked for an hour.",
    ];

    private readonly IIdentityDecisionRepository _decisions = Substitute.For<IIdentityDecisionRepository>();
    private readonly IEntityRepository _entities = Substitute.For<IEntityRepository>();
    private readonly IFactRepository _facts = Substitute.For<IFactRepository>();
    private readonly IHeldRecordDecider _decider = Substitute.For<IHeldRecordDecider>();
    private readonly List<HeldRecordCase> _cases = [];
    private readonly List<IdentityDecisionWrite> _saved = [];
    private readonly List<IdentityReviewRequest> _reviews = [];

    public HeldRecordPassTests()
    {
        _decisions.SupportsHeldRecordPass.Returns(true);
        _decisions.ListOwnerMessagesAsync(Owner, Arg.Any<CancellationToken>()).Returns(Messages());
        _decisions.GetAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns((IdentityDecision?)null);
        _decisions.SaveAsync(Arg.Any<IdentityDecisionWrite>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var write = call.ArgAt<IdentityDecisionWrite>(0);
            _saved.Add(write);
            return write.Decision with { Version = 1 };
        });
        _decisions.ReviewAsync(Arg.Any<IdentityReviewRequest>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var request = call.ArgAt<IdentityReviewRequest>(0);
            _reviews.Add(request);
            var decision = _saved.Last().Decision with
            {
                Status = IdentityDecisionKind.Confirmed, ConfirmedEntityId = request.CandidateEntityId, PendingEntityIds = [], Version = 2,
            };
            return new IdentityReviewResult { CurrentDecision = decision, AppliedRevision = decision, AlreadyApplied = false };
        });
        _decider.DecideAsync(Arg.Any<HeldRecordCase>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            _cases.Add(call.ArgAt<HeldRecordCase>(0));
            return new HeldRecordDecision(null, HeldRecordOutcomes.None, null, "scripted");
        });
        Entity("ana-a", "Ana"); Entity("ana-b", "Ana");
        Evidence(("ana-a", ["m2", "m3"]), ("ana-b", ["m5"]));
    }

    private static IReadOnlyList<OwnerMessageText> Messages()
    {
        var list = new List<OwnerMessageText>();
        for (var i = 0; i < Texts.Length; i++)
        {
            var session = i / 3 + 1;
            var day = new DateTimeOffset(2026, 1, 1 + 7 * (session - 1), 10, 0, 0, TimeSpan.Zero);
            list.Add(new OwnerMessageText($"m{i + 1}", $"owner-s{session}", Texts[i], day.AddMinutes(2 * (i % 3))));
        }
        return list;
    }

    private void Entity(string id, string name, string? owner = Owner, string type = "PERSON") =>
        _entities.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(new Entity
        { EntityId = id, Name = name, Type = type, OwnerId = owner, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });

    private void Evidence(params (string Id, string[] Messages)[] rows) =>
        _decisions.GetEntityEvidenceMessageIdsAsync(Arg.Any<IReadOnlyCollection<string>>(), Owner, Arg.Any<CancellationToken>())
            .Returns(call => (IReadOnlyDictionary<string, IReadOnlyList<string>>)rows
                .Where(row => call.ArgAt<IReadOnlyCollection<string>>(0).Contains(row.Id))
                .ToDictionary(row => row.Id, row => (IReadOnlyList<string>)row.Messages));

    private static UnresolvedMention Record(string id = "rec-1", string message = "m8", string said = "Ana", string[]? candidates = null,
        string[]? facts = null, string? type = "PERSON", string owner = Owner) => new()
    {
        Id = id, OwnerId = owner, Said = said, SaidCanonical = said.ToLowerInvariant(), SaidType = type, Origin = "scan",
        SourceMessageIds = [message], CandidateIds = candidates ?? ["ana-a", "ana-b"], FactIds = facts ?? [], CreatedAtUtc = DateTimeOffset.UnixEpoch,
    };

    private void Records(params UnresolvedMention[] records) =>
        _decisions.ListSessionUnresolvedMentionsAsync(Owner, Session, Arg.Any<CancellationToken>()).Returns(records);

    private HeldRecordPass Pass(Action<HeldRecordPassOptions>? options = null, IHeldRecordDecider? decider = null)
    {
        var held = new HeldRecordPassOptions { Enabled = true };
        options?.Invoke(held);
        return new HeldRecordPass(IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true, HeldRecordPass = held }),
            _decisions, _entities, _facts, decider ?? _decider, TimeProvider.System);
    }

    private static HeldRecordDecision Pick(string id) => new(id, HeldRecordOutcomes.Pick, 1.0, "the neighbour");

    private void Decide(params HeldRecordDecision[] answers)
    {
        var queue = new Queue<HeldRecordDecision>(answers);
        _decider.DecideAsync(Arg.Any<HeldRecordCase>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            _cases.Add(call.ArgAt<HeldRecordCase>(0));
            return queue.Count > 1 ? queue.Dequeue() : queue.Peek();
        });
    }

    // ── What the decider is given ─────────────────────────────────────────────

    [Fact]
    public async Task The_decider_gets_the_record_its_numbered_messages_and_each_candidates_mentions_before_it()
    {
        Evidence(("ana-a", ["m2", "m3", "m5", "m7", "m9"]), ("ana-b", ["m5"]));
        Records(Record());

        var report = await Pass().RunAsync(Owner, Session);

        var given = _cases.Should().ContainSingle().Subject;
        given.MessageNumber.Should().Be(8);
        given.SessionNumber.Should().Be(3);
        given.SessionDate.Should().Be("2026-01-15");
        given.AskIndex.Should().Be(1);
        given.Messages.Should().HaveCount(9);
        given.Messages[7].Should().Be(new HeldRecordMessage(8, "m8", 3, "2026-01-15", Texts[7]));
        given.Candidates.Should().BeEquivalentTo(
        [
            new HeldRecordCandidate("ana-a", "Ana", "PERSON", FirstMention: 2, LastMentionBefore: 7, MentionCountBefore: 4, MentionedEarlierInSession: true),
            new HeldRecordCandidate("ana-b", "Ana", "PERSON", FirstMention: 5, LastMentionBefore: 5, MentionCountBefore: 1, MentionedEarlierInSession: false),
        ], o => o.WithStrictOrdering());
        report.Asked.Should().Be(1);
    }

    [Fact]
    public async Task Candidates_are_kept_in_order_only_when_first_mentioned_earlier_and_not_already_taken_by_number()
    {
        // ana-late is first mentioned at the record's own message, ana-twin shares ana-a's first message, ana-gone has no evidence,
        // ana-foreign belongs to another owner: only ana-a and ana-b stay.
        Entity("ana-late", "Ana"); Entity("ana-twin", "Ana"); Entity("ana-gone", "Ana"); Entity("ana-foreign", "Ana", owner: "someone-else");
        Evidence(("ana-a", ["m2"]), ("ana-late", ["m8"]), ("ana-twin", ["m2", "m6"]), ("ana-b", ["m5"]), ("ana-foreign", ["m1"]));
        Records(Record(candidates: ["ana-late", "ana-a", "ana-twin", "ana-gone", "ana-foreign", "ana-b"]));

        await Pass().RunAsync(Owner, Session);

        _cases.Single().Candidates.Select(c => c.EntityId).Should().Equal("ana-a", "ana-b");
    }

    [Fact]
    public async Task A_record_with_no_candidate_left_is_counted_and_not_decided()
    {
        Evidence(("ana-a", ["m8"]), ("ana-b", ["m9"]));
        Records(Record());

        var report = await Pass().RunAsync(Owner, Session);

        report.NoCandidate.Should().Be(1);
        report.Asked.Should().Be(0);
        await _decider.DidNotReceiveWithAnyArgs().DecideAsync(default!, default);
    }

    [Fact]
    public async Task A_record_whose_message_is_not_among_the_owners_messages_is_counted_as_having_no_candidate()
    {
        Records(Record(message: "unknown-message"));

        var report = await Pass().RunAsync(Owner, Session);

        report.NoCandidate.Should().Be(1);
        await _decider.DidNotReceiveWithAnyArgs().DecideAsync(default!, default);
    }

    [Theory]
    [InlineData(1, 2, true)]
    [InlineData(2, 1, false)]
    [InlineData(2, 2, true)]
    public async Task Min_candidates_counts_after_the_filter(int minimum, int candidates, bool decided)
    {
        Records(Record(candidates: candidates == 2 ? ["ana-a", "ana-b"] : ["ana-a"]));

        var report = await Pass(o => o.MinCandidates = minimum).RunAsync(Owner, Session);

        report.Asked.Should().Be(decided ? 1 : 0);
        report.BelowMinCandidates.Should().Be(decided ? 0 : 1);
    }

    [Fact]
    public async Task Ask_ids_count_the_asked_records_in_order_within_one_run()
    {
        Records(Record("rec-1", "m8"), Record("rec-0", "m9", candidates: ["ana-gone"]), Record("rec-2", "m9"));

        var report = await Pass().RunAsync(Owner, Session);

        _cases.Select(c => (c.Record.Id, c.AskIndex)).Should().Equal(("rec-1", 1), ("rec-2", 2));
        report.Asked.Should().Be(2);
        report.NoCandidate.Should().Be(1);
    }

    [Fact]
    public async Task At_most_the_configured_records_of_a_session_are_read()
    {
        Records(Record("rec-1"), Record("rec-2"), Record("rec-3"));

        var report = await Pass(o => o.MaxRecordsPerSession = 2).RunAsync(Owner, Session);

        _cases.Select(c => c.Record.Id).Should().Equal("rec-1", "rec-2");
        report.Asked.Should().Be(2);
    }

    [Fact]
    public async Task Another_owners_record_is_never_decided()
    {
        Records(Record("rec-foreign", owner: "someone-else"), Record("rec-1"));

        await Pass().RunAsync(Owner, Session);

        _cases.Select(c => c.Record.Id).Should().Equal("rec-1");
    }

    // ── Linking ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_pick_is_saved_as_a_pending_decision_with_the_records_facts_bound_and_then_confirmed_by_review()
    {
        _facts.GetByIdAsync("fact-subject", Arg.Any<CancellationToken>()).Returns(Fact("fact-subject", "Ana", "called", "me", ["m8"]));
        _facts.GetByIdAsync("fact-object", Arg.Any<CancellationToken>()).Returns(Fact("fact-object", "Bruno", "met", "Ana", ["m8"]));
        _facts.GetByIdAsync("fact-both", Arg.Any<CancellationToken>()).Returns(Fact("fact-both", "Ana", "is", "ana", ["m8"]));
        _facts.GetByIdAsync("fact-elsewhere", Arg.Any<CancellationToken>()).Returns(Fact("fact-elsewhere", "Ana", "lives", "here", ["m2"]));
        _facts.GetByIdAsync("fact-unrelated", Arg.Any<CancellationToken>()).Returns(Fact("fact-unrelated", "Bruno", "likes", "tea", ["m8"]));
        Records(Record(facts: ["fact-subject", "fact-object", "fact-both", "fact-elsewhere", "fact-unrelated", "fact-missing"]));
        Decide(Pick("ana-b"));

        var report = await Pass().RunAsync(Owner, Session);

        report.Linked.Should().Be(1);
        var write = _saved.Should().ContainSingle().Subject;
        write.Decision.Status.Should().Be(IdentityDecisionKind.Pending);
        write.Decision.PendingEntityIds.Should().Equal("ana-b");
        write.Decision.ObservationKey.Should().Be("held-record-pass:rec-1");
        write.Decision.Observation.Name.Should().Be("Ana");
        write.Decision.Observation.Type.Should().Be("PERSON");
        write.Decision.Observation.OwnerId.Should().Be(Owner);
        write.Decision.Observation.SourceMessageIds.Should().Equal("m8");
        write.Decision.Context.SourceMessageIds.Should().Equal("m8");
        write.Decision.Context.Sources.Should().ContainSingle().Which.Should().Match<IdentitySourceFragment>(s => s.SourceId == "m8" && s.Text == Texts[7]);
        write.ExpectedCandidates.Select(c => c.Entity.EntityId).Should().Equal("ana-b");
        write.Bindings.Select(b => (b.FactId, b.Role)).Should().BeEquivalentTo(
        [
            ("fact-subject", IdentityFactRole.Subject), ("fact-object", IdentityFactRole.Object),
            ("fact-both", IdentityFactRole.Subject), ("fact-both", IdentityFactRole.Object),
        ]);

        var review = _reviews.Should().ContainSingle().Subject;
        review.Action.Should().Be(IdentityReviewAction.Confirm);
        review.CandidateEntityId.Should().Be("ana-b");
        review.DecisionId.Should().Be(write.Decision.DecisionId);
        review.ExpectedVersion.Should().Be(1);
        review.Actor.Should().Be("system:held-record-pass");
        review.Reason.Should().Contain("rec-1").And.Contain("the neighbour");
        review.OperationId.Should().Be("held-record-pass-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("rec-1|ana-b"))).ToLowerInvariant()[..32]);
    }

    // F04 REOPEN: the confirming review asks for relying closes to be reopened exactly when ExtractionOptions.ReopenClosesOnReview is on.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_confirming_review_asks_to_reopen_relying_closes_only_with_the_option(bool reopen)
    {
        Records(Record());
        Decide(Pick("ana-a"));
        var pass = new HeldRecordPass(IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true, HeldRecordPass = new() { Enabled = true } }),
            _decisions, _entities, _facts, _decider, TimeProvider.System, reopenClosesOnReview: reopen);

        (await pass.RunAsync(Owner, Session)).Linked.Should().Be(1);

        _reviews.Should().ContainSingle().Which.ReopenRelyingCloses.Should().Be(reopen);
    }

    [Fact]
    public async Task By_default_the_confirming_review_does_not_ask_to_reopen()
    {
        Records(Record());
        Decide(Pick("ana-a"));

        await Pass().RunAsync(Owner, Session);

        _reviews.Should().ContainSingle().Which.ReopenRelyingCloses.Should().BeFalse();
    }

    private static Fact Fact(string id, string subject, string predicate, string obj, string[] sources) => new()
    { FactId = id, OwnerId = Owner, Subject = subject, Predicate = predicate, Object = obj, Confidence = 1, SourceMessageIds = sources, CreatedAtUtc = DateTimeOffset.UnixEpoch };

    [Fact]
    public async Task The_observation_type_falls_back_to_the_first_candidates_type()
    {
        Entity("ana-a", "Ana", type: "ORGANIZATION");
        Records(Record(type: null));
        Decide(Pick("ana-a"));

        await Pass().RunAsync(Owner, Session);

        _saved.Single().Decision.Observation.Type.Should().Be("ORGANIZATION");
    }

    [Theory]
    [InlineData(HeldRecordOutcomes.None)]
    [InlineData(HeldRecordOutcomes.CannotTell)]
    [InlineData(HeldRecordOutcomes.Unsure)]
    [InlineData(HeldRecordOutcomes.OffList)]
    [InlineData(HeldRecordOutcomes.ReaderFailed)]
    public async Task Anything_but_a_pick_leaves_the_record_held_and_writes_nothing(string outcome)
    {
        Records(Record());
        Decide(new HeldRecordDecision(null, outcome, null, "x"));

        var report = await Pass().RunAsync(Owner, Session);

        report.Linked.Should().Be(0);
        (report.None + report.CannotTell + report.Unsure + report.OffList + report.ReaderFailed).Should().Be(1);
        report.Asked.Should().Be(1);
        await _decisions.DidNotReceiveWithAnyArgs().SaveAsync(default!, default, default);
        await _decisions.DidNotReceiveWithAnyArgs().ReviewAsync(default!, default, default, default);
    }

    [Fact]
    public async Task An_unsure_answer_that_names_a_listed_candidate_still_leaves_the_record_held_and_writes_nothing()
    {
        Records(Record());
        Decide(new HeldRecordDecision("ana-a", HeldRecordOutcomes.Unsure, 0.5, "leaning"));

        var report = await Pass().RunAsync(Owner, Session);

        report.Linked.Should().Be(0);
        report.Unsure.Should().Be(1);
        await _decisions.DidNotReceiveWithAnyArgs().SaveAsync(default!, default, default);
        await _decisions.DidNotReceiveWithAnyArgs().ReviewAsync(default!, default, default, default);
    }

    [Fact]
    public async Task Each_outcome_has_its_own_count()
    {
        Records(Record("r1"), Record("r2"), Record("r3"), Record("r4"), Record("r5"));
        Decide(new(null, HeldRecordOutcomes.None, null, ""), new(null, HeldRecordOutcomes.CannotTell, null, ""),
            new(null, HeldRecordOutcomes.Unsure, null, ""), new(null, HeldRecordOutcomes.OffList, null, ""),
            new(null, HeldRecordOutcomes.ReaderFailed, null, ""));

        var report = await Pass().RunAsync(Owner, Session);

        report.Should().Be(new HeldRecordPassReport { Asked = 5, None = 1, CannotTell = 1, Unsure = 1, OffList = 1, ReaderFailed = 1 });
    }

    [Fact]
    public async Task A_pick_that_is_not_a_listed_candidate_is_off_list_and_writes_nothing()
    {
        Records(Record());
        Decide(Pick("some-other-entity"));

        var report = await Pass().RunAsync(Owner, Session);

        report.OffList.Should().Be(1);
        await _decisions.DidNotReceiveWithAnyArgs().SaveAsync(default!, default, default);
    }

    [Fact]
    public async Task A_veto_from_review_is_counted_as_refused_and_the_next_record_is_still_decided()
    {
        Records(Record("r1"), Record("r2", "m9"));
        Decide(Pick("ana-a"));
        var calls = 0;
        _decisions.ReviewAsync(Arg.Any<IdentityReviewRequest>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            if (++calls == 1) throw new InvalidOperationException("The candidate is vetoed by the identity policy.");
            var decision = _saved.Last().Decision with { Status = IdentityDecisionKind.Confirmed, ConfirmedEntityId = "ana-a", Version = 2 };
            return new IdentityReviewResult { CurrentDecision = decision, AppliedRevision = decision, AlreadyApplied = false };
        });

        var report = await Pass().RunAsync(Owner, Session);

        report.Refused.Should().Be(1);
        report.Linked.Should().Be(1);
        report.Asked.Should().Be(2);
    }

    [Fact]
    public async Task A_record_already_decided_by_an_earlier_run_is_skipped_without_asking()
    {
        Records(Record());
        _decisions.GetAsync("held-record-pass-decision-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("rec-1"))).ToLowerInvariant()[..32],
            Owner, Arg.Any<CancellationToken>()).Returns(new IdentityDecision
        {
            DecisionId = "d", ObservationKey = "held-record-pass:rec-1", Policy = new(), Status = IdentityDecisionKind.Confirmed,
            Observation = new() { EntityId = "o", Name = "Ana", Type = "PERSON", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch },
            CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch,
        });

        var report = await Pass().RunAsync(Owner, Session);

        report.SkippedExisting.Should().Be(1);
        report.Asked.Should().Be(0);
        await _decider.DidNotReceiveWithAnyArgs().DecideAsync(default!, default);
        await _decisions.DidNotReceiveWithAnyArgs().SaveAsync(default!, default, default);
    }

    [Fact]
    public async Task A_session_with_no_records_reads_nothing_else()
    {
        Records();

        var report = await Pass().RunAsync(Owner, Session);

        report.Should().Be(new HeldRecordPassReport());
        await _decisions.DidNotReceiveWithAnyArgs().ListOwnerMessagesAsync(default!, default);
        await _decisions.DidNotReceiveWithAnyArgs().GetEntityEvidenceMessageIdsAsync(default!, default!, default);
    }

    [Fact]
    public async Task A_backend_without_the_capability_gives_an_empty_report_and_is_asked_nothing_more()
    {
        var plain = Substitute.For<IIdentityDecisionRepository>();
        plain.SupportsHeldRecordPass.Returns(false);
        var pass = new HeldRecordPass(IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true }), plain, _entities, _facts,
            _decider, TimeProvider.System);

        (await pass.RunAsync(Owner, Session)).Should().Be(new HeldRecordPassReport());
        await plain.DidNotReceiveWithAnyArgs().ListSessionUnresolvedMentionsAsync(default!, default!, default);
    }

    [Fact]
    public async Task Cancellation_from_the_decider_propagates()
    {
        Records(Record());
        _decider.DecideAsync(Arg.Any<HeldRecordCase>(), Arg.Any<CancellationToken>()).Returns<Task<HeldRecordDecision>>(_ => throw new OperationCanceledException());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await FluentActions.Awaiting(() => Pass().RunAsync(Owner, Session, cancelled.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task The_pass_asks_whichever_decider_it_is_given()
    {
        Records(Record());
        var other = Substitute.For<IHeldRecordDecider>();
        other.DecideAsync(Arg.Any<HeldRecordCase>(), Arg.Any<CancellationToken>())
            .Returns(new HeldRecordDecision("ana-a", HeldRecordOutcomes.Pick, 0.9, "most probable: the latest Ana"));

        var report = await Pass(decider: other).RunAsync(Owner, Session);

        await other.ReceivedWithAnyArgs(1).DecideAsync(default!, default);
        await _decider.DidNotReceiveWithAnyArgs().DecideAsync(default!, default);
        report.Linked.Should().Be(1);
        _reviews.Single().Reason.Should().Contain("most probable: the latest Ana");
    }

    // ── The whole decision record (design 44, phase 1) ────────────────────────

    private HeldRecordPass WholePass(bool whole = true, Action<HeldRecordPassOptions>? options = null)
    {
        var held = new HeldRecordPassOptions { Enabled = true };
        options?.Invoke(held);
        return new HeldRecordPass(IdentityConfiguration.Capture(new IdentityResolutionOptions
        { Enabled = true, HeldRecordPass = held, WholeRecord = new() { Enabled = whole } }), _decisions, _entities, _facts, _decider, TimeProvider.System);
    }

    private sealed record Answer(string RecordId, string Answer_, string? Reason, string? Pick, IReadOnlyDictionary<string, string> Labels);

    private List<Answer> Answers()
    {
        var answers = new List<Answer>();
        _decisions.RecordHeldRecordAnswerAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<IReadOnlyDictionary<string, string>>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.ArgAt<string>(0).Should().Be(Owner);
            answers.Add(new(call.ArgAt<string>(1), call.ArgAt<string>(2), call.ArgAt<string?>(3), call.ArgAt<string?>(4),
                call.ArgAt<IReadOnlyDictionary<string, string>>(5)));
            return Task.CompletedTask;
        });
        return answers;
    }

    [Theory]
    [InlineData(HeldRecordOutcomes.None, "none")]
    [InlineData(HeldRecordOutcomes.CannotTell, "cannot tell")]
    [InlineData(HeldRecordOutcomes.Unsure, "unsure")]
    [InlineData(HeldRecordOutcomes.OffList, "off list")]
    [InlineData(HeldRecordOutcomes.ReaderFailed, "reader failed")]
    public async Task With_the_whole_record_on_each_unlinked_outcome_writes_its_answer_and_labels_every_shown_candidate_not_picked(string outcome, string answer)
    {
        var answers = Answers();
        Records(Record());
        Decide(new HeldRecordDecision(null, outcome, null, "why"));

        await WholePass().RunAsync(Owner, Session);

        var written = answers.Should().ContainSingle().Subject;
        written.RecordId.Should().Be("rec-1");
        written.Answer_.Should().Be(answer);
        written.Reason.Should().Be("why");
        written.Pick.Should().BeNull();
        written.Labels.Should().BeEquivalentTo(new Dictionary<string, string> { ["ana-a"] = "not picked", ["ana-b"] = "not picked" });
    }

    [Fact]
    public async Task With_the_whole_record_on_an_unsure_answer_keeps_the_readers_leaning_pick_labelled_unsure_and_links_nothing()
    {
        var answers = Answers();
        Records(Record());
        Decide(new HeldRecordDecision("ana-a", HeldRecordOutcomes.Unsure, 0.5, "leaning"));

        var report = await WholePass().RunAsync(Owner, Session);

        report.Linked.Should().Be(0);
        await _decisions.DidNotReceiveWithAnyArgs().SaveAsync(default!, default, default);
        var written = answers.Should().ContainSingle().Subject;
        written.Answer_.Should().Be("unsure");
        written.Pick.Should().Be("ana-a");
        written.Labels.Should().BeEquivalentTo(new Dictionary<string, string> { ["ana-a"] = "picked: unsure", ["ana-b"] = "not picked" });
    }

    [Fact]
    public async Task With_the_whole_record_on_an_unsure_answer_naming_no_listed_candidate_keeps_no_pick()
    {
        var answers = Answers();
        Records(Record());
        Decide(new HeldRecordDecision("some-other-entity", HeldRecordOutcomes.Unsure, 0.5, "leaning"));

        await WholePass().RunAsync(Owner, Session);

        var written = answers.Should().ContainSingle().Subject;
        written.Pick.Should().BeNull();
        written.Labels.Should().BeEquivalentTo(new Dictionary<string, string> { ["ana-a"] = "not picked", ["ana-b"] = "not picked" });
    }

    [Fact]
    public async Task With_the_whole_record_on_a_pick_that_is_not_listed_is_an_off_list_answer_without_a_pick()
    {
        var answers = Answers();
        Records(Record());
        Decide(Pick("some-other-entity"));

        await WholePass().RunAsync(Owner, Session);

        var written = answers.Should().ContainSingle().Subject;
        written.Answer_.Should().Be("off list");
        written.Pick.Should().BeNull();
        written.Labels.Values.Should().OnlyContain(label => label == "not picked");
    }

    [Theory]
    [InlineData(1.0, "picked: sure")]
    [InlineData(0.5, "picked: unsure")]
    [InlineData(null, "picked: sure")]
    public async Task With_the_whole_record_on_a_link_writes_linked_the_pick_and_its_certainty_from_the_deciders_confidence(double? confidence, string label)
    {
        var answers = Answers();
        Records(Record());
        Decide(new HeldRecordDecision("ana-b", HeldRecordOutcomes.Pick, confidence, "the neighbour"));

        await WholePass(options: o => o.SurePicksOnly = false).RunAsync(Owner, Session);

        var written = answers.Should().ContainSingle().Subject;
        written.Answer_.Should().Be("linked");
        written.Pick.Should().Be("ana-b");
        written.Reason.Should().Be("the neighbour");
        written.Labels.Should().BeEquivalentTo(new Dictionary<string, string> { ["ana-a"] = "not picked", ["ana-b"] = label });
    }

    [Fact]
    public async Task With_the_whole_record_on_a_refused_review_writes_refused_and_keeps_the_pick_label()
    {
        var answers = Answers();
        Records(Record());
        Decide(Pick("ana-a"));
        _decisions.ReviewAsync(Arg.Any<IdentityReviewRequest>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns<Task<IdentityReviewResult>>(_ => throw new InvalidOperationException("vetoed"));

        await WholePass().RunAsync(Owner, Session);

        var written = answers.Should().ContainSingle().Subject;
        written.Answer_.Should().Be("refused");
        written.Pick.Should().Be("ana-a");
        written.Labels["ana-a"].Should().Be("picked: sure");
    }

    [Fact]
    public async Task With_the_whole_record_on_only_the_candidates_the_filter_kept_are_shown()
    {
        // ana-late is first mentioned at the record's own message: filtered out, so it is not shown (its edge keeps shown = false).
        Entity("ana-late", "Ana");
        Evidence(("ana-a", ["m2"]), ("ana-late", ["m8"]), ("ana-b", ["m5"]));
        var answers = Answers();
        Records(Record(candidates: ["ana-late", "ana-a", "ana-b"]));

        await WholePass().RunAsync(Owner, Session);

        answers.Single().Labels.Keys.Should().BeEquivalentTo("ana-a", "ana-b");
    }

    [Fact]
    public async Task With_the_whole_record_on_a_record_below_the_minimum_is_answered_none_with_nothing_shown()
    {
        var answers = Answers();
        Records(Record(candidates: ["ana-a"]));

        await WholePass(options: o => o.MinCandidates = 2).RunAsync(Owner, Session);

        var written = answers.Should().ContainSingle().Subject;
        written.Answer_.Should().Be("none");
        written.Reason.Should().Contain("below min candidates");
        written.Labels.Should().BeEmpty();
        await _decider.DidNotReceiveWithAnyArgs().DecideAsync(default!, default);
    }

    [Fact]
    public async Task With_the_whole_record_on_a_record_with_no_candidate_or_already_decided_is_not_answered()
    {
        var answers = Answers();
        Evidence(("ana-a", ["m8"]), ("ana-b", ["m9"]));
        Records(Record());

        await WholePass().RunAsync(Owner, Session);

        answers.Should().BeEmpty();
    }

    [Fact]
    public async Task With_the_whole_record_off_nothing_is_written_for_any_outcome()
    {
        Records(Record("r1"), Record("r2", "m9"), Record("r3", candidates: ["ana-a"]));
        Decide(Pick("ana-a"), new(null, HeldRecordOutcomes.None, null, ""));

        await WholePass(whole: false, options: o => o.MinCandidates = 2).RunAsync(Owner, Session);
        await Pass().RunAsync(Owner, Session);

        await _decisions.DidNotReceiveWithAnyArgs().RecordHeldRecordAnswerAsync(default!, default!, default!, default, default, default!, default);
    }

    [Fact]
    public async Task A_failure_to_write_the_answer_does_not_stop_the_pass()
    {
        Records(Record("r1"), Record("r2", "m9"));
        _decisions.RecordHeldRecordAnswerAsync(default!, default!, default!, default, default, default!, default).ReturnsForAnyArgs<Task>(_ => throw new InvalidOperationException("db"));

        var report = await WholePass().RunAsync(Owner, Session);

        report.Asked.Should().Be(2);
        report.None.Should().Be(2);
    }

    // ── W3: a refused review leaves nothing behind ────────────────────────────

    private static string HeldDecisionId(string recordId) => "held-record-pass-decision-" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(recordId))).ToLowerInvariant()[..32];

    /// <summary>A store that remembers the saved decision until it is withdrawn, as the graph does.</summary>
    private void StoreKeepsSavedUnlessWithdrawn(Func<int, Exception?> refuseReview, List<string> withdrawn)
    {
        var present = new HashSet<string>();
        var reviews = 0;
        _decisions.SaveAsync(Arg.Any<IdentityDecisionWrite>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var write = call.ArgAt<IdentityDecisionWrite>(0);
            _saved.Add(write); present.Add(write.Decision.DecisionId);
            return write.Decision with { Version = 1 };
        });
        _decisions.GetAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
            present.Contains(call.ArgAt<string>(0)) ? _saved.Last().Decision : null);
        _decisions.ReviewAsync(Arg.Any<IdentityReviewRequest>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            if (refuseReview(++reviews) is { } refusal) throw refusal;
            var decision = _saved.Last().Decision with { Status = IdentityDecisionKind.Confirmed, ConfirmedEntityId = "ana-a", Version = 2 };
            return new IdentityReviewResult { CurrentDecision = decision, AppliedRevision = decision, AlreadyApplied = false };
        });
        _decisions.WithdrawPendingDecisionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            withdrawn.Add(call.ArgAt<string>(0) + "|" + call.ArgAt<string>(1) + "|" + call.ArgAt<string>(2));
            return Task.FromResult(present.Remove(call.ArgAt<string>(0)));
        });
    }

    [Theory]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(ArgumentException))]
    public async Task A_refused_review_withdraws_the_pending_decision_and_its_observation_and_the_record_is_asked_again_next_run(Type refusal)
    {
        var withdrawn = new List<string>();
        StoreKeepsSavedUnlessWithdrawn(count => count == 1 ? (Exception)Activator.CreateInstance(refusal, "vetoed")! : null, withdrawn);
        Records(Record());
        Decide(Pick("ana-a"));

        var first = await Pass().RunAsync(Owner, Session);
        first.Should().Be(new HeldRecordPassReport { Asked = 1, Refused = 1 });
        var observation = _saved.Single().Decision.Observation.EntityId;
        withdrawn.Should().Equal(HeldDecisionId("rec-1") + "|" + observation + "|" + Owner);

        var second = await Pass().RunAsync(Owner, Session);

        second.Should().Be(new HeldRecordPassReport { Asked = 1, Linked = 1 }, "the record was held and asked again");
        _saved.Should().HaveCount(2);
    }

    [Fact]
    public async Task Without_the_refusal_nothing_is_withdrawn()
    {
        var withdrawn = new List<string>();
        StoreKeepsSavedUnlessWithdrawn(_ => null, withdrawn);
        Records(Record());
        Decide(Pick("ana-a"));

        var report = await Pass().RunAsync(Owner, Session);

        report.Linked.Should().Be(1);
        withdrawn.Should().BeEmpty();
    }

    [Fact]
    public async Task An_unexpected_exception_from_the_link_is_counted_as_refused_and_the_pass_goes_on_with_the_next_record()
    {
        var withdrawn = new List<string>();
        StoreKeepsSavedUnlessWithdrawn(_ => null, withdrawn);
        var saves = 0;
        _decisions.SaveAsync(Arg.Any<IdentityDecisionWrite>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            if (++saves == 1) throw new TimeoutException("the store timed out");
            var write = call.ArgAt<IdentityDecisionWrite>(0);
            _saved.Add(write);
            return write.Decision with { Version = 1 };
        });
        Records(Record("r1"), Record("r2", "m9"));
        Decide(Pick("ana-a"));

        var report = await Pass().RunAsync(Owner, Session);

        report.Should().Be(new HeldRecordPassReport { Asked = 2, Refused = 1, Linked = 1 });
    }

    [Fact]
    public async Task An_unexpected_exception_from_reading_the_pick_is_counted_as_refused()
    {
        Records(Record("r1"));
        Decide(Pick("ana-a"));
        // The candidate read comes first (it must succeed); the second read of the same entity, in the link, throws.
        var reads = 0;
        _entities.GetByIdAsync("ana-a", Arg.Any<CancellationToken>()).Returns(call =>
            ++reads == 1 ? Task.FromResult<Entity?>(new Entity { EntityId = "ana-a", Name = "Ana", Type = "PERSON", OwnerId = Owner, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch })
                         : throw new TimeoutException());

        var report = await Pass().RunAsync(Owner, Session);

        report.Refused.Should().Be(1);
        report.Linked.Should().Be(0);
    }

    [Fact]
    public async Task A_failed_withdraw_is_still_a_refusal_and_does_not_stop_the_pass()
    {
        Records(Record("r1"));
        Decide(Pick("ana-a"));
        _decisions.ReviewAsync(Arg.Any<IdentityReviewRequest>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns<Task<IdentityReviewResult>>(_ => throw new InvalidOperationException("vetoed"));
        _decisions.WithdrawPendingDecisionAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<bool>>(_ => throw new NotSupportedException());

        var report = await Pass().RunAsync(Owner, Session);

        report.Refused.Should().Be(1);
    }

    [Fact]
    public async Task Cancellation_during_the_link_still_propagates_and_withdraws_nothing()
    {
        Records(Record("r1"));
        Decide(Pick("ana-a"));
        using var cancelled = new CancellationTokenSource();
        _decisions.ReviewAsync(Arg.Any<IdentityReviewRequest>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns<Task<IdentityReviewResult>>(_ => { cancelled.Cancel(); throw new OperationCanceledException(cancelled.Token); });

        await FluentActions.Awaiting(() => Pass().RunAsync(Owner, Session, cancelled.Token)).Should().ThrowAsync<OperationCanceledException>();
        await _decisions.DidNotReceiveWithAnyArgs().WithdrawPendingDecisionAsync(default!, default!, default!, default);
    }

    // ── The reader decider ────────────────────────────────────────────────────

    private static readonly string Golden = """
        You are given parts of a person's conversation history with their assistant: one whole session, and short excerpts around the first mention of each candidate, every message numbered. Some names are shared by two or more different people or things. A name is used in one message; decide which of the listed candidates it refers to. Each candidate is named only by the number of the message where it is first mentioned. Use everything the conversation says (who they are to the person, places, roles, people around them, what happens before and after). If it is none of the candidates (someone or something else), answer "none". If the conversation does not let a careful reader decide, answer "cannot tell". Reply as JSON: {"answers": [{"id": "<item id>", "pick": "<candidate message number>" or "none" or "cannot tell", "confidence": "sure" or "unsure"}]}.
        """;

    [Fact]
    public void The_reader_system_text_is_the_measured_tools_verbatim()
    {
        ReaderHeldRecordDecider.SystemInstructions.Should().Be(Golden);
        ReaderHeldRecordDecider.SystemInstructions.Length.Should().Be(856, "the Python tool's SYSTEM string is 856 characters");
    }

    private static IReadOnlyList<HeldRecordMessage> Numbered()
    {
        var list = new List<HeldRecordMessage>();
        for (var i = 0; i < Texts.Length; i++)
        {
            var session = i / 3 + 1;
            list.Add(new HeldRecordMessage(i + 1, $"m{i + 1}", session, $"2026-01-{1 + 7 * (session - 1):00}", Texts[i]));
        }
        return list;
    }

    [Fact]
    public void The_view_has_an_excerpt_per_candidate_then_the_whole_session_numbered_as_the_tool_prints_it()
    {
        var view = ReaderHeldRecordDecider.BuildConversation(Numbered(), sessionNumber: 3, candidateFirstMentions: [2, 5]);

        view.Should().Be(string.Join("\n",
            "Excerpt around message 2 (session 1, 2026-01-01):",
            "[1] " + Texts[0], "[2] " + Texts[1], "[3] " + Texts[2], "[4] " + Texts[3],
            "Excerpt around message 5 (session 2, 2026-01-08):",
            "[3] " + Texts[2], "[4] " + Texts[3], "[5] " + Texts[4], "[6] " + Texts[5], "[7] " + Texts[6],
            "Session 3 (2026-01-15), whole:",
            "[7] " + Texts[6], "[8] " + Texts[7], "[9] " + Texts[8]));
    }

    [Fact]
    public void An_excerpt_is_clamped_at_both_ends_of_the_history()
    {
        var view = ReaderHeldRecordDecider.BuildConversation(Numbered(), sessionNumber: 1, candidateFirstMentions: [1, 9]);

        var lines = view.Split('\n');
        lines[0].Should().Be("Excerpt around message 1 (session 1, 2026-01-01):");
        lines.Skip(1).Take(3).Should().Equal("[1] " + Texts[0], "[2] " + Texts[1], "[3] " + Texts[2]);
        var second = Array.IndexOf(lines, "Excerpt around message 9 (session 3, 2026-01-15):");
        second.Should().Be(4);
        lines.Skip(second + 1).Take(3).Should().Equal("[7] " + Texts[6], "[8] " + Texts[7], "[9] " + Texts[8]);
    }

    private static HeldRecordCase CaseFor(int ask = 1, UnresolvedMention? record = null) => new(
        record ?? Record(), MessageNumber: 8, SessionNumber: 3, SessionDate: "2026-01-15",
        [
            new HeldRecordCandidate("ana-a", "Ana", "PERSON", 2, 3, 2, false),
            new HeldRecordCandidate("ana-b", "Ana", "PERSON", 5, 5, 1, false),
        ], Numbered(), ask);

    private sealed class ScriptedReader : IIdentityAdjudicator
    {
        public List<IdentityAdjudicationRequest> Asked { get; } = [];
        public Func<IdentityAdjudicationRequest, CancellationToken, Task<string?>> Reply { get; set; } = (_, _) => Task.FromResult<string?>("{}");
        public Task<string?> GetDecisionAsync(IdentityAdjudicationRequest request, CancellationToken cancellationToken = default)
        { Asked.Add(request); return Reply(request, cancellationToken); }
    }

    private static ReaderHeldRecordDecider Reader(IIdentityAdjudicator adjudicator, Action<HeldRecordPassOptions>? options = null)
    {
        var held = new HeldRecordPassOptions { Enabled = true };
        options?.Invoke(held);
        return new ReaderHeldRecordDecider(adjudicator, IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true, HeldRecordPass = held }),
            TimeProvider.System);
    }

    [Fact]
    public async Task The_reader_request_is_one_json_object_with_the_view_and_one_item_in_a_plain_json_reply_of_4000_tokens()
    {
        var reader = new ScriptedReader { Reply = (_, _) => Task.FromResult<string?>("""{"answers":[{"id":"R4","pick":"5","confidence":"sure"}]}""") };

        var decision = await Reader(reader).DecideAsync(CaseFor(ask: 4), CancellationToken.None);

        var request = reader.Asked.Should().ContainSingle().Subject;
        request.SystemInstructions.Should().Be(Golden);
        request.MaxOutputTokens.Should().Be(4000);
        request.VerdictReply.Should().BeTrue("a plain JSON reply, as measured");
        request.ReasoningEffort.Should().BeNull();
        using var json = JsonDocument.Parse(request.DataJson);
        json.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal("conversation", "items");
        json.RootElement.GetProperty("conversation").GetString().Should()
            .Be(ReaderHeldRecordDecider.BuildConversation(Numbered(), 3, [2, 5]));
        var item = json.RootElement.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        item.EnumerateObject().Select(p => p.Name).Should().Equal("id", "message", "name", "candidates");
        item.GetProperty("id").GetString().Should().Be("R4");
        item.GetProperty("message").GetInt32().Should().Be(8);
        item.GetProperty("name").GetString().Should().Be("Ana");
        item.GetProperty("candidates").EnumerateArray().Select(c => c.GetString()).Should().Equal("2", "5");
        decision.PickEntityId.Should().Be("ana-b");
        decision.Outcome.Should().Be(HeldRecordOutcomes.Pick);
        decision.Confidence.Should().Be(1.0);
    }

    [Fact]
    public async Task Text_is_not_escaped_into_ascii()
    {
        var reader = new ScriptedReader();

        await Reader(reader).DecideAsync(CaseFor(record: Record(said: "Zoë")), CancellationToken.None);

        reader.Asked.Single().DataJson.Should().Contain("Zoë");
    }

    [Fact]
    public async Task The_reasoning_effort_option_goes_into_the_request()
    {
        var reader = new ScriptedReader();

        await Reader(reader, o => o.ReasoningEffort = "low").DecideAsync(CaseFor(), CancellationToken.None);

        reader.Asked.Single().ReasoningEffort.Should().Be(Microsoft.Extensions.AI.ReasoningEffort.Low);
    }

    [Fact]
    public async Task The_review_reason_names_the_model_says_sure_and_carries_a_short_hash_of_the_request()
    {
        var reader = new ScriptedReader { Reply = (_, _) => Task.FromResult<string?>("""{"answers":[{"id":"R1","pick":"2","confidence":"sure"}]}""") };

        var decision = await Reader(reader, o => o.ReaderModelId = "zai-org/GLM-5.3-Flash").DecideAsync(CaseFor(), CancellationToken.None);

        var request = reader.Asked.Single();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.SystemInstructions + "\n" + request.DataJson))).ToLowerInvariant()[..12];
        decision.Reason.Should().Contain("zai-org/GLM-5.3-Flash").And.Contain("sure").And.Contain(hash);
    }

    [Theory]
    [InlineData("""{"answers":[{"id":"R1","pick":"2","confidence":"sure"}]}""", "ana-a", HeldRecordOutcomes.Pick)]
    [InlineData("""{"answers":[{"id":"R1","pick":"[5]","confidence":"Sure "}]}""", "ana-b", HeldRecordOutcomes.Pick)]
    [InlineData("""{"answers":[{"id":"R1","pick":5,"confidence":"sure"}]}""", "ana-b", HeldRecordOutcomes.Pick)]
    [InlineData("""Here you go: {"answers":[{"id":"zzz","pick":" 2 ","confidence":"sure"}]} thanks""", "ana-a", HeldRecordOutcomes.Pick)]
    [InlineData("""{"answers":[{"id":"R1","pick":"2","confidence":"unsure"},{"id":"R1","pick":"5","confidence":"sure"}]}""", "ana-b", HeldRecordOutcomes.Pick)]
    [InlineData("""{"answers":[{"id":"R1","pick":"5","confidence":"sure"},{"id":"R1","pick":"none","confidence":"sure"}]}""", null, HeldRecordOutcomes.None)]
    [InlineData("""{"answers":[{"id":"R1","pick":"None","confidence":"sure"}]}""", null, HeldRecordOutcomes.None)]
    [InlineData("""{"answers":[{"id":"R1","pick":"cannot tell","confidence":"unsure"}]}""", null, HeldRecordOutcomes.CannotTell)]
    [InlineData("""{"answers":[{"id":"R1","pick":"Cannot Tell","confidence":"sure"}]}""", null, HeldRecordOutcomes.CannotTell)]
    [InlineData("""{"answers":[{"id":"R1","pick":"9","confidence":"sure"}]}""", null, HeldRecordOutcomes.OffList)]
    [InlineData("""{"answers":[{"id":"R1","pick":"3","confidence":"sure"}]}""", null, HeldRecordOutcomes.OffList)]
    [InlineData("""{"answers":[{"id":"R1","pick":"2","confidence":"unsure"}]}""", "ana-a", HeldRecordOutcomes.Unsure)]
    [InlineData("""{"answers":[{"id":"R1","pick":"2"}]}""", "ana-a", HeldRecordOutcomes.Unsure)]
    [InlineData("not json at all", null, HeldRecordOutcomes.ReaderFailed)]
    [InlineData("{ truncated", null, HeldRecordOutcomes.ReaderFailed)]
    [InlineData("""{"answers":[]}""", null, HeldRecordOutcomes.ReaderFailed)]
    [InlineData("""{"other":1}""", null, HeldRecordOutcomes.ReaderFailed)]
    [InlineData("[1,2]", null, HeldRecordOutcomes.ReaderFailed)]
    [InlineData("", null, HeldRecordOutcomes.ReaderFailed)]
    public async Task The_reply_is_parsed_as_the_tool_parses_it(string reply, string? pick, string outcome)
    {
        var reader = new ScriptedReader { Reply = (_, _) => Task.FromResult<string?>(reply) };

        var decision = await Reader(reader).DecideAsync(CaseFor(), CancellationToken.None);

        decision.Outcome.Should().Be(outcome);
        decision.PickEntityId.Should().Be(pick);
    }

    [Fact]
    public async Task An_unsure_pick_links_when_sure_picks_only_is_off()
    {
        var reader = new ScriptedReader { Reply = (_, _) => Task.FromResult<string?>("""{"answers":[{"id":"R1","pick":"2","confidence":"unsure"}]}""") };

        var decision = await Reader(reader, o => o.SurePicksOnly = false).DecideAsync(CaseFor(), CancellationToken.None);

        decision.Outcome.Should().Be(HeldRecordOutcomes.Pick);
        decision.PickEntityId.Should().Be("ana-a");
        decision.Reason.Should().Contain("unsure");
    }

    [Fact]
    public async Task A_reader_that_times_out_gives_reader_failed()
    {
        var reader = new ScriptedReader { Reply = (_, _) => new TaskCompletionSource<string?>().Task };

        var decision = await Reader(reader, o => o.AdjudicationTimeout = TimeSpan.FromMilliseconds(50)).DecideAsync(CaseFor(), CancellationToken.None);

        decision.Outcome.Should().Be(HeldRecordOutcomes.ReaderFailed);
        decision.PickEntityId.Should().BeNull();
    }

    [Fact]
    public async Task A_reader_that_throws_gives_reader_failed()
    {
        var reader = new ScriptedReader { Reply = (_, _) => throw new InvalidOperationException("provider down") };

        (await Reader(reader).DecideAsync(CaseFor(), CancellationToken.None)).Outcome.Should().Be(HeldRecordOutcomes.ReaderFailed);
    }

    [Fact]
    public async Task Cancelling_the_run_is_not_a_reader_failure()
    {
        var reader = new ScriptedReader { Reply = (_, token) => Task.FromCanceled<string?>(token) };
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await FluentActions.Awaiting(() => Reader(reader).DecideAsync(CaseFor(), cancelled.Token)).Should().ThrowAsync<OperationCanceledException>();
    }
}
