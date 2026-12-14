using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// ER-EXPLAIN, the review API's last part (after Senzing's "how" and "why not"): how an identity came together, decision by
/// decision with each one's match key, and why two identities are kept apart, read from the decisions of the two. Computed
/// from what the decisions store; nothing is decided by it.
/// </summary>
public sealed class IdentityExplanationTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.UnixEpoch;

    private static IdentityDecision Decision(string id, string observation, IdentityDecisionKind status, int minute,
        string? confirmed = null, string[]? pending = null, string evidence = "{}", IdentityReviewEntry? review = null,
        params string[] diagnostics) => new()
    {
        DecisionId = id, ObservationKey = "k-" + id,
        Observation = new Entity { EntityId = observation, Name = "Esi", Type = "PERSON", Confidence = 1, CreatedAtUtc = T0 },
        Policy = new EntityIdentityPolicy(), Status = status, ConfirmedEntityId = confirmed, PendingEntityIds = pending ?? [],
        EvidenceJson = evidence, LatestReview = review, Diagnostics = diagnostics,
        CreatedAtUtc = T0.AddMinutes(minute), UpdatedAtUtc = T0.AddMinutes(minute),
    };

    /// <summary>The evidence receipt as a decision stores it: the candidates offered, and the reason for each one kept.</summary>
    private static string Offered(string[] candidates, params (string Id, string Reason)[] reasons) =>
        "{\"revalidation\":{\"reasons\":{" + string.Join(",", reasons.Select(r => $"\"{r.Id}\":\"{r.Reason}\"")) + "}}," +
        "\"candidates\":[" + string.Join(",", candidates.Select(c => $"{{\"id\":\"{c}\",\"name\":\"Esi\"}}")) + "]}";

    private static IdentityReviewEntry Review(IdentityReviewAction action, string candidate) => new()
    {
        OperationId = "op", RequestHash = "h", Action = action, CandidateEntityId = candidate, Actor = "owner",
        Reason = "checked", PreviousVersion = 1, Version = 2, PerformedAtUtc = T0,
    };

    [Fact]
    public void How_an_identity_came_together_lists_its_decisions_oldest_first_with_their_match_keys()
    {
        IdentityDecision[] decisions =
        [
            Decision("d3", "o3", IdentityDecisionKind.Confirmed, 3, confirmed: "e", diagnostics: "contextual_confirmed"),
            Decision("d1", "e", IdentityDecisionKind.New, 1),
            Decision("d2", "o2", IdentityDecisionKind.Confirmed, 2, confirmed: "e", diagnostics: "writer_reference_confirmed"),
            Decision("d4", "o4", IdentityDecisionKind.Confirmed, 4, confirmed: "x", diagnostics: "writer_reference_confirmed"),
            Decision("d5", "p", IdentityDecisionKind.Pending, 5, pending: ["e"], diagnostics: "contextual_uncertain"),
        ];

        var how = IdentityExplanation.HowResolved("e", decisions);

        how.EntityId.Should().Be("e");
        how.StartedBy.Should().Be("new: no-candidate");
        how.Steps.Select(s => (s.DecisionId, s.MatchKey)).Should().Equal(
            ("d1", "new: no-candidate"), ("d2", "same by writer-reference"), ("d3", "same by adjudicator"));
        how.ByMatchKey.Should().BeEquivalentTo(new Dictionary<string, int>
        {
            ["new: no-candidate"] = 1, ["same by writer-reference"] = 1, ["same by adjudicator"] = 1,
        });
        how.OpenProposals.Should().Equal("d5");
    }

    [Fact]
    public void An_identity_no_decision_resolves_to_has_no_steps()
    {
        var how = IdentityExplanation.HowResolved("e", [Decision("d4", "o4", IdentityDecisionKind.Confirmed, 4, confirmed: "x")]);
        how.StartedBy.Should().BeNull();
        how.Steps.Should().BeEmpty();
        how.ByMatchKey.Should().BeEmpty();
    }

    [Fact]
    public void Two_identities_are_apart_while_an_open_proposal_holds_them_and_it_says_what_held_it()
    {
        var pending = Decision("d2", "b", IdentityDecisionKind.Pending, 2, pending: ["a"],
            evidence: Offered(["a"], ("a", "namesake_holds_name")), diagnostics: "contextual_uncertain");

        var why = IdentityExplanation.WhySeparate("a", "b", [Decision("d1", "a", IdentityDecisionKind.New, 1), pending]);

        why.Reason.Should().Be("proposed");
        why.DecisionId.Should().Be("d2");
        why.MatchKey.Should().Be("possibly-same: uncertain");
        why.CandidateReason.Should().Be("namesake_holds_name");
    }

    [Fact]
    public void A_proposal_rejected_on_review_keeps_them_apart()
    {
        var rejected = Decision("d2", "b", IdentityDecisionKind.New, 2, evidence: Offered(["a"]),
            review: Review(IdentityReviewAction.Reject, "a"));

        var why = IdentityExplanation.WhySeparate("b", "a", [rejected]);

        why.Reason.Should().Be("rejected-on-review");
        why.DecisionId.Should().Be("d2");
        why.MatchKey.Should().Be("new: rejected-on-review");
    }

    [Fact]
    public void A_second_opinion_that_said_different_keeps_them_apart()
    {
        var different = Decision("d2", "b", IdentityDecisionKind.New, 2, evidence: Offered(["a", "c"]),
            diagnostics: "contextual_different");

        var why = IdentityExplanation.WhySeparate("a", "b", [different]);

        why.Reason.Should().Be("different");
        why.MatchKey.Should().Be("new: different");
    }

    [Fact]
    public void A_candidate_offered_and_not_chosen_says_how_the_decision_went()
    {
        var elsewhere = Decision("d2", "o2", IdentityDecisionKind.Confirmed, 2, confirmed: "b", evidence: Offered(["a", "b"]),
            diagnostics: "writer_reference_confirmed");

        var why = IdentityExplanation.WhySeparate("a", "b", [elsewhere]);

        why.Reason.Should().Be("offered-not-chosen");
        why.DecisionId.Should().Be("d2");
        why.MatchKey.Should().Be("same by writer-reference");
    }

    [Fact]
    public void Two_identities_neither_of_whose_decisions_offered_the_other_were_never_compared()
    {
        IdentityDecision[] decisions =
        [
            Decision("d1", "a", IdentityDecisionKind.New, 1, evidence: Offered(["c"])),
            Decision("d2", "b", IdentityDecisionKind.New, 2, evidence: "not json"),
        ];

        var why = IdentityExplanation.WhySeparate("a", "b", decisions);

        why.Reason.Should().Be("never-offered");
        why.DecisionId.Should().BeNull();
        why.MatchKey.Should().BeNull();
    }

    [Fact]
    public void An_open_proposal_is_named_before_an_earlier_candidate_not_chosen()
    {
        IdentityDecision[] decisions =
        [
            Decision("d1", "b", IdentityDecisionKind.New, 1, evidence: Offered(["a"])),
            Decision("d2", "o2", IdentityDecisionKind.Pending, 2, pending: ["a", "b"], diagnostics: "writer_reference_ambiguous"),
        ];

        IdentityExplanation.WhySeparate("a", "b", decisions).Reason.Should().Be("proposed");
    }

    [Fact]
    public void One_identity_is_not_apart_from_itself_nor_from_an_observation_confirmed_into_it()
    {
        IdentityExplanation.WhySeparate("a", "a", []).Reason.Should().Be("same");
        var joined = Decision("d2", "b", IdentityDecisionKind.Confirmed, 2, confirmed: "a", diagnostics: "contextual_confirmed");
        var why = IdentityExplanation.WhySeparate("a", "b", [joined]);
        why.Reason.Should().Be("same");
        why.MatchKey.Should().Be("same by adjudicator");
    }
}
