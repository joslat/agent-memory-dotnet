using System.Security.Cryptography;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Repositories;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// F04 REOPEN (design fixes/F04, plan B8): a review that moves the link a close relied on undoes the close, when the review asks for it
/// (<see cref="IdentityReviewRequest.ReopenRelyingCloses"/>). Level 1: the switches are off by default, off adds nothing to the review's
/// fingerprint, the option needs closure premises, and the premises a revision moves are chosen on their records.
/// </summary>
public sealed class ReopenOnReviewTests
{
    // ── the switches ──

    [Fact]
    public void Both_switches_are_off_by_default()
    {
        IdentityReviewPayloadTests.Input().ReopenRelyingCloses.Should().BeFalse();
        new ExtractionOptions().ReopenClosesOnReview.Should().BeFalse();
    }

    private static string Hash(IdentityReviewRequest request) =>
        IdentityReviewPayload.Fingerprint(IdentityReviewPayload.Capture(request, "pablito"), "pablito", false);

    [Fact]
    public void Off_the_review_fingerprint_is_the_one_a_review_had_before_the_switch_existed()
    {
        var input = IdentityReviewPayloadTests.Input();
        // The request as it was serialized before F04: the same members in the same order, nothing else.
        var before = Convert.ToHexString(SHA256.HashData(IdentityDecisionPayload.Serialize(new
        {
            ownerId = "pablito", includeShared = false,
            request = new { input.DecisionId, input.OperationId, input.ExpectedVersion, input.Action, input.CandidateEntityId, input.Actor, input.Reason },
        })));

        Hash(input).Should().Be(before, "a review committed before the switch is retried as the same request");
        Hash(input with { ReopenRelyingCloses = false }).Should().Be(before);
    }

    [Fact]
    public void On_the_switch_is_part_of_the_retry_fingerprint()
    {
        var input = IdentityReviewPayloadTests.Input();
        var on = input with { ReopenRelyingCloses = true };

        Hash(on).Should().NotBe(Hash(input), "the same operation key with the switch changed is a different request");
        Hash(on with { }).Should().Be(Hash(on), "an identical retry is the same request");
        IdentityReviewPayload.Capture(on, "pablito").ReopenRelyingCloses.Should().BeTrue("the captured request keeps the switch");
        IdentityReviewPayload.RevisionId(on, "pablito").Should().Be(IdentityReviewPayload.RevisionId(input, "pablito"),
            "the revision key follows the operation key only");
    }

    // ── options validation ──

    private static MemoryOptions Validate(bool premises, bool reopen)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAgentMemoryCore(o => { o.Extraction.ClosurePremises = premises; o.Extraction.ReopenClosesOnReview = reopen; });
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<MemoryOptions>>().Value;
    }

    [Fact]
    public void ReopenClosesOnReview_without_ClosurePremises_fails_options_validation()
    {
        var act = () => Validate(premises: false, reopen: true);

        act.Should().Throw<OptionsValidationException>().Which.Message.Should().Contain("ReopenClosesOnReview").And.Contain("ClosurePremises");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void ReopenClosesOnReview_with_ClosurePremises_or_off_passes_options_validation(bool premises, bool reopen) =>
        Validate(premises, reopen).Extraction.ReopenClosesOnReview.Should().Be(reopen);

    // ── which premises a revision moves ──

    private static IdentityDecision Decision(long version, string? target) => IdentityDecisionPayloadTests.Input().Decision with
    {
        Version = version, Status = target is null ? IdentityDecisionKind.New : IdentityDecisionKind.Confirmed, ConfirmedEntityId = target,
    };

    private static string Record(string? target) => IdentityDecisionPayload.Encode(Decision(1, target));

    private static Neo4jIdentityDecisionRepository.RelyingPremise Premise(string id, string kind = "reopenable", string state = "standing",
        bool live = true, long? revision = 1, string? record = null, string? side = "closed") => new(id, kind, state, live, revision, record, side);

    private static IReadOnlyList<string> Moved(IdentityDecision previous, IdentityDecision next, params Neo4jIdentityDecisionRepository.RelyingPremise[] premises) =>
        Neo4jIdentityDecisionRepository.PremisesToReopen(premises, previous, next);

    [Fact]
    public void A_revoke_moves_a_standing_reopenable_premise_of_a_live_fact_that_relied_on_the_confirmed_target()
    {
        var moved = Moved(Decision(1, "anna-a"), Decision(2, null), Premise("p", record: Record("anna-a")));

        moved.Should().Equal("p");
    }

    [Fact]
    public void A_premise_whose_two_sides_both_relied_on_the_reviewed_decision_does_not_move()
    {
        // Both facts move with the decision, so they stay on one identity and the close's premise still holds (design 53, I3:
        // a moved premise is one whose two sides now go to different identities).
        var moved = Moved(Decision(1, "anna-a"), Decision(2, null),
            Premise("both", record: Record("anna-a"), side: "closed"), Premise("both", record: Record("anna-a"), side: "closing"),
            Premise("one", record: Record("anna-a"), side: "closing"));

        moved.Should().Equal("one");
    }

    [Fact]
    public void A_confirm_to_another_target_moves_the_premise()
    {
        var moved = Moved(Decision(1, "anna-a"), Decision(2, "anna-b"), Premise("p", record: Record("anna-a")));

        moved.Should().Equal("p");
    }

    [Fact]
    public void A_revision_that_gives_the_decision_the_target_the_close_relied_on_moves_nothing()
    {
        // The close relied on revision 1 (anna-a); revision 2 revoked it without reopening; revision 3 confirms anna-a again.
        Moved(Decision(2, null), Decision(3, "anna-a"), Premise("p", record: Record("anna-a"))).Should().BeEmpty();
    }

    [Fact]
    public void The_target_is_read_at_the_relied_on_revision_not_before_the_review()
    {
        // Before this review the decision pointed at anna-b, but the close relied on revision 1, when it had no target: a revoke
        // leaves the link as the close found it, and a confirm of anna-b moves it.
        Moved(Decision(2, "anna-b"), Decision(3, null), Premise("p", record: Record(null))).Should().BeEmpty();
        Moved(Decision(2, "anna-b"), Decision(3, "anna-b"), Premise("p", record: Record(null))).Should().Equal("p");
    }

    [Fact]
    public void Without_the_relied_on_revision_s_record_the_target_before_the_review_stands_in()
    {
        Moved(Decision(1, "anna-a"), Decision(2, null), Premise("p", record: null)).Should().Equal("p");
        Moved(Decision(1, "anna-a"), Decision(2, "anna-a"), Premise("p", revision: null, record: null)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("hard")]
    [InlineData("held")]
    [InlineData("contested")]
    [InlineData("refused")]
    public void Only_a_reopenable_premise_moves(string kind) =>
        Moved(Decision(1, "anna-a"), Decision(2, null), Premise("p", kind: kind, record: Record("anna-a"))).Should().BeEmpty();

    [Theory]
    [InlineData("reopened")]
    [InlineData("confirmed")]
    public void Only_a_standing_premise_moves(string state) =>
        Moved(Decision(1, "anna-a"), Decision(2, null), Premise("p", state: state, record: Record("anna-a"))).Should().BeEmpty();

    [Fact]
    public void A_premise_whose_closed_fact_was_already_closed_before_the_close_does_not_move() =>
        Moved(Decision(1, "anna-a"), Decision(2, null), Premise("p", live: false, record: Record("anna-a"))).Should().BeEmpty();

    [Fact]
    public void A_premise_that_relied_on_the_decision_on_both_sides_is_one_premise_and_ids_come_in_order()
    {
        var anna = Record("anna-a");

        var moved = Moved(Decision(1, "anna-a"), Decision(2, null),
            Premise("p2", record: anna), Premise("p1", record: anna), Premise("p1", record: anna), Premise("p3", kind: "hard", record: anna));

        moved.Should().Equal("p1", "p2");
    }
}
