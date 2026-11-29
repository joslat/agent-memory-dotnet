using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// IBP-6: a settlement pass asks the identity adjudicator again only about open proposals that gathered a source since they
/// were made, confirms a quoted "same" through the review path and changes nothing else.
/// </summary>
public sealed class IdentityProposalSettlementTests
{
    private const string Owner = "ines";
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;

    private readonly IIdentityAdjudicator _model = Substitute.For<IIdentityAdjudicator>();
    private readonly IIdentityDecisionRepository _store = Substitute.For<IIdentityDecisionRepository>();
    private readonly IIdentityCandidateProvider _candidates = Substitute.For<IIdentityCandidateProvider>();
    private readonly IIdentitySourceProvider _sources = Substitute.For<IIdentitySourceProvider>();
    private readonly List<string> _asked = [];
    private readonly List<IdentityReviewRequest> _reviews = [];
    private readonly List<IdentityDecision> _queue = [];
    private readonly Dictionary<string, string> _texts = new()
    {
        ["turn-2"] = "My brother Marco fixes roofs for a living.",
        ["turn-9"] = "Marco called again about the leak over the kitchen.",
        ["turn-14"] = "Marco, my brother, finished our roof today.",
        ["turn-20"] = "Marco said the kitchen roof needs one more coat.",
    };
    private string _reply = Same("marco-a", "turn-14", "Marco, my brother");
    private readonly Dictionary<string, IdentityCandidate[]> _found = [];

    public IdentityProposalSettlementTests()
    {
        _model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            _asked.Add(call.Arg<IdentityAdjudicationRequest>().DataJson);
            return _reply;
        });
        _store.IsEnabled.Returns(true);
        _store.ListPendingAsync(Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
            (IReadOnlyList<IdentityDecision>)[.. _queue.Where(d => call.ArgAt<string?>(2) is not { } after || string.CompareOrdinal(d.DecisionId, after) > 0)
                .OrderBy(d => d.DecisionId, StringComparer.Ordinal).Take(call.ArgAt<int>(1))]);
        _store.ReviewAsync(Arg.Any<IdentityReviewRequest>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var request = call.Arg<IdentityReviewRequest>();
            _reviews.Add(request);
            var decision = _queue.Single(d => d.DecisionId == request.DecisionId);
            var next = decision with { Status = IdentityDecisionKind.Confirmed, ConfirmedEntityId = request.CandidateEntityId, PendingEntityIds = [] };
            return new IdentityReviewResult { CurrentDecision = next, AppliedRevision = next, AlreadyApplied = false };
        });
        _candidates.Capabilities.Returns(new IdentityCandidateCapabilities { BoundedReads = true, CalendarValueLookup = true, VerifiedKeyLookup = true });
        _candidates.FindExactCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<CancellationToken>()).Returns(call =>
            new IdentityCandidateSet { ExactIdentityLookupComplete = true,
                Candidates = _found.TryGetValue(call.Arg<IdentityCandidateQuery>().Name, out var found) ? found : [] });
        _candidates.FindApproximateCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<float[]?>(), Arg.Any<CancellationToken>())
            .Returns(new IdentityCandidateSet { ExactIdentityLookupComplete = true });
        _sources.GetSourcesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => (IReadOnlyList<IdentitySourceFragment>)[.. call.ArgAt<IReadOnlyList<string>>(0)
                .Where(id => _texts.ContainsKey(id) && call.ArgAt<string?>(1) == Owner)
                .Select(id => new IdentitySourceFragment { SourceId = id, Text = _texts[id], OriginIds = [id] })]);
    }

    private static string Same(string candidate, string source, string quote) =>
        JsonSerializer.Serialize(new { decision = "same", candidateId = candidate, evidence = new[] { new { sourceId = source, quote } } });

    private static IdentityCandidate Candidate(string id, string name, string type, string[] own, string[] bound) => new()
    {
        Entity = new() { EntityId = id, Name = name, Type = type, OwnerId = Owner, SourceMessageIds = own, CreatedAtUtc = At, Confidence = 1 },
        BoundSourceIds = bound
    };

    /// <summary>An open decision: the turn's mention of <paramref name="name"/>, proposing <paramref name="proposed"/>.</summary>
    private IdentityDecision Open(string key, string name = "Marco", string type = "PERSON", string turn = "turn-9",
        string[]? proposed = null, IdentityReviewEntry? review = null)
    {
        var decision = new IdentityDecision
        {
            DecisionId = "identity-decision-" + key, ObservationKey = key,
            Observation = new() { EntityId = "identity-observation-" + key, Name = name, Type = type, OwnerId = Owner,
                SourceMessageIds = [turn], CreatedAtUtc = At, Confidence = 1 },
            Context = new() { SourceMessageIds = [turn], Sources = [
                new() { SourceId = turn, Text = _texts.GetValueOrDefault(turn, "A turn."), OriginIds = [turn] },
                new() { SourceId = "turn-2", Text = _texts["turn-2"], OriginIds = ["turn-2"] }] },
            Policy = new(), Status = IdentityDecisionKind.Pending, PendingEntityIds = proposed ?? ["marco-a"],
            LatestReview = review, CreatedAtUtc = At, UpdatedAtUtc = At
        };
        _queue.Add(decision);
        return decision;
    }

    private IdentityProposalSettlement Settler(bool withAdjudicator = true, bool placesConfirm = false)
    {
        var options = new IdentityResolutionOptions { Enabled = true, MaxCandidates = 4, MaxAdjudicationsPerIngestion = 2 };
        options.Policies["PERSON"] = new() { AllowContextualConfirmation = true };
        options.Policies["LOCATION"] = new() { AllowContextualConfirmation = placesConfirm };
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedEntityAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<float>());
        var ids = Substitute.For<IIdGenerator>(); ids.GenerateId().Returns("temporary");
        return new(IdentityConfiguration.Capture(options), TimeProvider.System, _candidates, _store, embeddings, ids,
            withAdjudicator ? _model : null, _sources);
    }

    private void Marco(string[]? candidateBound = null, string[]? ownBound = null, string observation = "identity-observation-d1")
    {
        _found["Marco"] =
        [
            Candidate("marco-a", "Marco", "PERSON", ["turn-2"], candidateBound ?? ["turn-14"]),
            Candidate(observation, "Marco", "PERSON", ["turn-9"], ownBound ?? ["turn-20"]),
        ];
    }

    [Fact]
    public async Task A_quoted_same_on_evidence_gathered_since_confirms_through_the_review_path()
    {
        Open("d1"); Marco();
        var report = await Settler().SettleAsync(new() { OwnerId = Owner });

        report.Items.Should().ContainSingle().Which.Should().Be(new IdentitySettlementItem
            { DecisionId = "identity-decision-d1", Outcome = IdentitySettlementOutcome.Confirmed, CandidateEntityId = "marco-a" });
        report.Calls.Should().Be(1);
        var review = _reviews.Should().ContainSingle().Which;
        review.Action.Should().Be(IdentityReviewAction.Confirm);
        review.CandidateEntityId.Should().Be("marco-a");
        review.Actor.Should().Be("agent-memory:settle");
        review.ExpectedVersion.Should().Be(1);
        review.Reason.Should().Contain("Marco, my brother");
        // What was said since, of both: the candidate's bound turn and the observation's own later turn.
        using var sent = JsonDocument.Parse(_asked.Should().ContainSingle().Which);
        sent.RootElement.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("SourceId").GetString())
            .Should().Contain(["turn-14", "turn-20"]);
    }

    [Fact]
    public async Task The_observation_s_own_identity_is_never_its_candidate()
    {
        Open("d1");
        _found["Marco"] = [Candidate("identity-observation-d1", "Marco", "PERSON", ["turn-9"], ["turn-20"])];
        var report = await Settler().SettleAsync(new() { OwnerId = Owner });
        report.Items.Single().Outcome.Should().Be(IdentitySettlementOutcome.NotAdjudicable);
        _asked.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{\"decision\":\"uncertain\",\"candidateId\":null,\"evidence\":[]}", IdentitySettlementOutcome.Uncertain)]
    [InlineData("{\"decision\":\"different\",\"candidateId\":\"marco-a\",\"evidence\":[{\"sourceId\":\"turn-14\",\"quote\":\"Marco, my brother\"}]}", IdentitySettlementOutcome.Different)]
    [InlineData("{\"decision\":\"same\",\"candidateId\":\"marco-a\",\"evidence\":[{\"sourceId\":\"turn-14\",\"quote\":\"a quote nobody wrote\"}]}", IdentitySettlementOutcome.Unanswered)]
    [InlineData("not json", IdentitySettlementOutcome.Unanswered)]
    public async Task Any_reply_but_a_quoted_same_changes_nothing(string reply, IdentitySettlementOutcome expected)
    {
        Open("d1"); Marco(); _reply = reply;
        var report = await Settler().SettleAsync(new() { OwnerId = Owner });
        report.Items.Single().Outcome.Should().Be(expected);
        report.Calls.Should().Be(1);
        _reviews.Should().BeEmpty();
    }

    [Fact]
    public async Task A_decision_a_review_touched_is_left_to_its_reviewer()
    {
        Open("d1", review: new() { OperationId = "op", RequestHash = "h", Action = IdentityReviewAction.Reject,
            CandidateEntityId = "marco-b", Actor = "host:paula", Reason = "not the same Marco", PreviousVersion = 1, Version = 2,
            PerformedAtUtc = At });
        Marco();
        var report = await Settler().SettleAsync(new() { OwnerId = Owner });
        report.Items.Single().Outcome.Should().Be(IdentitySettlementOutcome.Reviewed);
        _asked.Should().BeEmpty();
        _reviews.Should().BeEmpty();
    }

    [Fact]
    public async Task Without_a_source_the_decision_was_not_offered_no_call_is_made()
    {
        // The candidate's only source is the turn already offered, and the observation gathered nothing since.
        Open("d1"); Marco(candidateBound: [], ownBound: []);
        var report = await Settler().SettleAsync(new() { OwnerId = Owner });
        report.Items.Single().Outcome.Should().Be(IdentitySettlementOutcome.NoNewEvidence);
        _asked.Should().BeEmpty();
    }

    [Fact]
    public async Task The_call_budget_holds_and_the_next_pass_continues_the_queue()
    {
        Open("d1"); Open("d2"); Open("d3");
        _found["Marco"] =
        [
            Candidate("marco-a", "Marco", "PERSON", ["turn-2"], ["turn-14"]),
        ];
        var settler = Settler();
        var first = await settler.SettleAsync(new() { OwnerId = Owner, MaxAdjudications = 2 });
        first.Calls.Should().Be(2);
        first.BudgetSpent.Should().BeTrue();
        first.Items.Select(i => i.DecisionId).Should().Equal("identity-decision-d1", "identity-decision-d2");
        first.NextDecisionId.Should().Be("identity-decision-d2");

        var second = await settler.SettleAsync(new() { OwnerId = Owner, MaxAdjudications = 2, AfterDecisionId = first.NextDecisionId });
        second.Items.Select(i => i.DecisionId).Should().Equal("identity-decision-d3");
        second.BudgetSpent.Should().BeFalse();
        second.NextDecisionId.Should().BeNull("the queue's end was reached");
    }

    [Fact]
    public async Task A_place_s_quoted_same_stays_for_review_unless_places_and_things_may_be_confirmed()
    {
        _texts["turn-30"] = "We walked to the Mirador again.";
        _texts["turn-31"] = "The Mirador above the bay was windy.";
        Open("p1", name: "Mirador", type: "LOCATION", turn: "turn-30", proposed: ["mirador-a"]);
        _found["Mirador"] = [Candidate("mirador-a", "Mirador", "LOCATION", ["turn-2"], ["turn-31"])];
        _reply = Same("mirador-a", "turn-31", "The Mirador above the bay");

        var held = await Settler().SettleAsync(new() { OwnerId = Owner });
        held.Items.Single().Outcome.Should().Be(IdentitySettlementOutcome.ReviewRequired);
        _reviews.Should().BeEmpty();

        var allowed = await Settler(placesConfirm: true).SettleAsync(new() { OwnerId = Owner });
        allowed.Items.Single().Outcome.Should().Be(IdentitySettlementOutcome.Confirmed);
    }

    [Fact]
    public async Task A_refused_review_is_counted_and_the_pass_goes_on()
    {
        Open("d1"); Open("d2");
        _found["Marco"] = [Candidate("marco-a", "Marco", "PERSON", ["turn-2"], ["turn-14"])];
        _store.ReviewAsync(Arg.Is<IdentityReviewRequest>(r => r.DecisionId == "identity-decision-d1"), Arg.Any<string?>(),
            Arg.Any<bool>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("later confirmations"));
        var report = await Settler().SettleAsync(new() { OwnerId = Owner });
        report.Items.Select(i => i.Outcome).Should().Equal(IdentitySettlementOutcome.Refused, IdentitySettlementOutcome.Confirmed);
    }

    [Fact]
    public async Task Without_an_adjudicator_the_pass_says_why_and_reads_nothing()
    {
        Open("d1"); Marco();
        var report = await Settler(withAdjudicator: false).SettleAsync(new() { OwnerId = Owner });
        report.Unavailable.Should().Be("no_adjudicator");
        report.Items.Should().BeEmpty();
        await _store.DidNotReceiveWithAnyArgs().ListPendingAsync(default, default, default, default);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(65, 10)]
    [InlineData(4, 0)]
    [InlineData(4, 4097)]
    public async Task The_pass_s_bounds_are_checked(int calls, int decisions)
    {
        var act = () => Settler().SettleAsync(new() { OwnerId = Owner, MaxAdjudications = calls, MaxDecisions = decisions });
        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }
}
