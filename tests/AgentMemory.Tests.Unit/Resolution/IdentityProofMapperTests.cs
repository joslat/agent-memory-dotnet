using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Resolution;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// B-IDENT-1 (design 53, section 5.1, "Reading today's decisions"): the class and basis of each decision of today's code, read from its
/// match key. One test for each row of the table, and for the outcome of each (what the code did, not what the class implies).
/// </summary>
public sealed class IdentityProofMapperTests
{
    private const string Own = "identity-observation-k";

    private static IdentityDecision Decision(IdentityDecisionKind status, IdentityReviewAction? review = null, string actor = "pablito", params string[] diagnostics) => new()
    {
        DecisionId = "d", ObservationKey = "k",
        Observation = new Entity { EntityId = Own, Name = "Tomás Ruiz", Type = "PERSON", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch },
        Policy = new EntityIdentityPolicy(), Status = status,
        ConfirmedEntityId = status == IdentityDecisionKind.Confirmed ? "t" : null,
        PendingEntityIds = status == IdentityDecisionKind.Pending ? ["t", "u"] : [],
        Diagnostics = diagnostics, CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch,
        LatestReview = review is null ? null : new IdentityReviewEntry
        {
            OperationId = "op", RequestHash = "h", Action = review.Value, Actor = actor, Reason = "r", PreviousVersion = 1, Version = 2,
            PerformedAtUtc = DateTimeOffset.UnixEpoch,
        },
    };

    private static IdentityCandidate Candidate(string id, string name = "Tomás Ruiz", bool offered = false) => new()
    { Entity = new Entity { EntityId = id, Name = name, Type = "PERSON", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch }, Signals = new() { WriterOffered = offered } };

    private static IdentityProofVerdict Map(IdentityDecision decision, ProofSaidForm? said = null, IReadOnlyList<IdentityCandidate>? candidates = null,
        bool kept = false, ExtractedEntityReference? reference = null, string owner = "pablito") =>
        IdentityProofMapper.Map(new IdentityProofInput
        {
            Decision = decision, MatchKey = IdentityMatchKey.For(decision), Said = said, Candidates = candidates ?? [Candidate("t")], KeptAsJudgedDifferent = kept,
            Reference = reference, OwnerId = owner,
        });

    private static readonly ProofSaidForm FullName = new("full_name", true, AgentMemory.Core.Memory.MemoryTripleCanonicalizer.CanonicalValue("Tomás Ruiz"));
    private static readonly ProofSaidForm GivenName = new("given_name", true, "tomas");
    private static readonly ProofSaidForm NotLocated = new("other", false, "tomas ruiz");

    private static IdentityProofVerdict Verdict(string cls, string outcome, string basis, string kind, string name, int rank, string? chosen) =>
        new(cls, outcome, basis, kind, name, rank, chosen);

    // ── same by ... ──

    [Fact] public void Same_by_review_of_the_owner_is_proved_for_the_user() =>
        Map(Decision(IdentityDecisionKind.Confirmed, IdentityReviewAction.Confirm, "pablito")).Should().Be(Verdict("proved", "linked", "user", "user", "pablito", 5, "t"));

    [Fact] public void Same_by_review_of_another_actor_is_proved_for_the_reviewer() =>
        Map(Decision(IdentityDecisionKind.Confirmed, IdentityReviewAction.Confirm, "support-agent")).Should().Be(Verdict("proved", "linked", "reviewer", "reviewer", "support-agent", 4, "t"));

    [Fact] public void Same_by_review_of_a_pass_of_the_system_is_a_model_s_presumed_link_never_a_proof() =>
        Map(Decision(IdentityDecisionKind.Confirmed, IdentityReviewAction.Confirm, "system:held-record-pass")).Should()
            .Be(Verdict("presumed", "linked", "model_reader", "model", "system:held-record-pass", 2, "t"));

    [Fact] public void Same_by_verified_key_is_proved_for_the_host_key_at_rank_six() =>
        Map(Decision(IdentityDecisionKind.Confirmed, null, "", "verified_key_equal")).Should().Be(Verdict("proved", "linked", "host_key", "host_key", "verified_key", 6, "t"));

    [Fact] public void Same_by_exact_name_with_a_located_full_name_and_one_holder_is_proved() =>
        Map(Decision(IdentityDecisionKind.Confirmed, null, "", "exact_name_sole_candidate"), FullName).Should()
            .Be(Verdict("proved", "linked", "full_name_sole_holder", "rule", "exact_name_sole_candidate", 3, "t"));

    [Fact] public void Same_by_exact_name_with_a_bare_first_name_is_presumed_and_in_session() =>
        Map(Decision(IdentityDecisionKind.Confirmed, null, "", "exact_name_sole_candidate"), GivenName).Should()
            .Be(Verdict("presumed", "linked", "in_session", "rule", "exact_name_sole_candidate", 1, "t"));

    [Fact] public void Same_by_exact_name_with_the_writer_offering_the_holder_is_presumed_for_writer_offer() =>
        Map(Decision(IdentityDecisionKind.Confirmed, null, "", "exact_name_sole_candidate"), GivenName, [Candidate("t", offered: true)]).Basis.Should().Be("writer_offer");

    [Fact] public void Same_by_exact_name_with_a_full_name_that_was_not_located_is_presumed() =>
        Map(Decision(IdentityDecisionKind.Confirmed, null, "", "exact_name_sole_candidate"), NotLocated).ProofClass.Should().Be("presumed");

    [Fact] public void Same_by_exact_name_without_a_said_form_is_presumed() =>
        Map(Decision(IdentityDecisionKind.Confirmed, null, "", "exact_name_sole_candidate")).ProofClass.Should().Be("presumed");

    [Fact] public void Same_by_exact_name_with_two_holders_of_the_full_name_is_presumed() =>
        Map(Decision(IdentityDecisionKind.Confirmed, null, "", "exact_name_sole_candidate"), FullName, [Candidate("t"), Candidate("u")]).ProofClass.Should().Be("presumed");

    [Fact] public void Same_by_exact_name_whose_lookup_was_incomplete_is_presumed() =>
        Map(Decision(IdentityDecisionKind.Confirmed, null, "", "exact_name_sole_candidate", "exact_lookup_incomplete"), FullName).ProofClass.Should().Be("presumed");

    [Fact] public void Same_by_writer_reference_is_presumed_for_writer_offer() =>
        Map(Decision(IdentityDecisionKind.Confirmed, null, "", "writer_reference_confirmed"), GivenName).Should()
            .Be(Verdict("presumed", "linked", "writer_offer", "rule", "writer_reference", 1, "t"));

    [Fact] public void Same_by_writer_reference_is_proved_when_the_full_name_proof_holds() =>
        Map(Decision(IdentityDecisionKind.Confirmed, null, "", "writer_reference_confirmed"), FullName).Should()
            .Be(Verdict("proved", "linked", "full_name_sole_holder", "rule", "writer_reference", 3, "t"));

    [Fact] public void Same_by_writer_reference_stays_presumed_when_the_full_name_has_two_holders() =>
        Map(Decision(IdentityDecisionKind.Confirmed, null, "", "writer_reference_confirmed"), FullName, [Candidate("t"), Candidate("u")]).Should()
            .Be(Verdict("presumed", "linked", "writer_offer", "rule", "writer_reference", 1, "t"));

    [Fact] public void Same_by_writer_reference_implied_is_presumed_for_writer_offer() =>
        Map(Decision(IdentityDecisionKind.Confirmed, null, "", "writer_reference_confirmed", "writer_reference_implied"), FullName).Should()
            .Be(Verdict("presumed", "linked", "writer_offer", "rule", "writer_reference_implied", 1, "t"));

    [Fact] public void Same_by_the_gated_reader_is_a_model_s_presumed_link() =>
        Map(Decision(IdentityDecisionKind.Confirmed, null, "", "gated_same")).Should().Be(Verdict("presumed", "linked", "model_reader", "model", "gated_reader", 2, "t"));

    [Fact] public void Same_by_the_adjudicator_is_a_model_s_presumed_link() =>
        Map(Decision(IdentityDecisionKind.Confirmed, null, "", "contextual_confirmed")).Should().Be(Verdict("presumed", "linked", "model_reader", "model", "adjudicator", 2, "t"));

    [Fact] public void Same_by_in_batch_is_presumed_for_in_window() =>
        Map(Decision(IdentityDecisionKind.Confirmed, null, "", "identity_confirmed_in_batch")).Should()
            .Be(Verdict("presumed", "linked", "in_window", "rule", "identity_confirmed_in_batch", 1, "t"));

    [Fact] public void Same_by_rule_is_presumed_for_in_window() =>
        Map(Decision(IdentityDecisionKind.Confirmed)).Should().Be(Verdict("presumed", "linked", "in_window", "rule", "identity_policy", 1, "t"));

    [Fact]
    public void Same_by_rule_with_a_verified_key_equal_to_the_holders_is_proved_for_the_host_key()
    {
        var key = new VerifiedIdentityKey { Namespace = "ns", Authority = "a", SourceId = "s", Values = new Dictionary<string, string> { ["id"] = "1" } };
        var holder = Candidate("t") with { VerifiedKeys = [key] };
        var decision = Decision(IdentityDecisionKind.Confirmed) with { Context = new() { VerifiedKeys = [key with { SourceId = "other" }] } };

        Map(decision, candidates: [holder]).Should().Be(Verdict("proved", "linked", "host_key", "host_key", "verified_key", 6, "t"));
        Map(decision, candidates: [Candidate("t")]).ProofClass.Should().Be("presumed");
    }

    // ── possibly-same ──

    [Theory]
    [InlineData("contextual_uncertain")]
    [InlineData("writer_reference_ambiguous")]
    [InlineData("contextual_same_requires_review")]
    [InlineData("contextual_timeout")]
    public void A_pending_mention_is_open_for_margin_low_and_minted_because_the_code_gives_it_an_identity_of_its_own(string held) =>
        Map(Decision(IdentityDecisionKind.Pending, null, "", held)).Should().Be(Verdict("open", "minted", "margin_low", "rule", "identity_policy", 1, Own));

    [Fact] public void A_pending_mention_after_a_review_is_open_and_names_the_deciding_actor() =>
        Map(Decision(IdentityDecisionKind.Pending, IdentityReviewAction.Reject, "pablito")).Should().Be(Verdict("open", "minted", "margin_low", "user", "pablito", 5, Own));

    [Fact] public void A_mention_kept_as_judged_a_different_person_is_presumed_minted_for_reader_none() =>
        Map(Decision(IdentityDecisionKind.Pending, null, "", "gated_different"), kept: true).Should()
            .Be(Verdict("presumed", "minted", "reader_none", "model", "gated_reader", 2, Own));

    // ── new ──

    [Fact] public void New_without_a_candidate_is_presumed_minted_for_no_holder() =>
        Map(Decision(IdentityDecisionKind.New)).Should().Be(Verdict("presumed", "minted", "no_holder", "rule", "no_candidate", 1, Own));

    [Fact] public void New_where_the_message_introduces_a_namesake_is_presumed_minted_for_that() =>
        Map(Decision(IdentityDecisionKind.New, null, "", "writer_reference_ambiguous")).Basis.Should().Be("introduces_namesake");

    [Theory]
    [InlineData("contextual_different")]
    [InlineData("contextual_different_from_all")]
    public void New_where_the_reader_said_none_of_them_is_presumed_minted_for_reader_none(string said) =>
        Map(Decision(IdentityDecisionKind.New, null, "", said)).Should().Be(Verdict("presumed", "minted", "reader_none", "model", "adjudicator", 2, Own));

    [Theory]
    [InlineData(IdentityReviewAction.Reject)]
    [InlineData(IdentityReviewAction.Revoke)]
    public void New_by_a_review_is_proved_minted_by_its_actor(IdentityReviewAction action) =>
        Map(Decision(IdentityDecisionKind.New, action, "pablito")).Should().Be(Verdict("proved", "minted", "user", "user", "pablito", 5, Own));

    [Fact] public void The_same_input_gives_the_same_verdict() =>
        Map(Decision(IdentityDecisionKind.Confirmed, null, "", "exact_name_sole_candidate"), FullName)
            .Should().Be(Map(Decision(IdentityDecisionKind.Confirmed, null, "", "exact_name_sole_candidate"), FullName));

    // ── the candidates ──

    private static IReadOnlyList<IdentityHypothesisWrite> Hypotheses(IdentityDecision decision, IReadOnlyList<IdentityCandidate> candidates, ExtractedEntityReference? reference = null)
    {
        var input = new IdentityProofInput { Decision = decision, MatchKey = IdentityMatchKey.For(decision), Candidates = candidates, Reference = reference };
        return IdentityProofHypotheses.Build(input, IdentityProofMapper.Map(input));
    }

    [Fact]
    public void A_linked_decision_chooses_the_linked_candidate_and_has_exactly_one_new_hypothesis()
    {
        var hypotheses = Hypotheses(Decision(IdentityDecisionKind.Confirmed), [Candidate("u"), Candidate("t")]);

        hypotheses.Select(h => (h.Kind, h.CandidateEntityId, h.Rank, h.Chosen)).Should().Equal(
            ("existing", "u", 1, false), ("existing", "t", 2, true), ("new", null, 3, false));
    }

    [Fact]
    public void An_open_decision_chooses_nobody()
    {
        var hypotheses = Hypotheses(Decision(IdentityDecisionKind.Pending), [Candidate("t"), Candidate("u")]);

        hypotheses.Should().HaveCount(3).And.OnlyContain(h => !h.Chosen);
    }

    [Fact]
    public void A_presumed_mint_chooses_the_new_hypothesis()
    {
        var hypotheses = Hypotheses(Decision(IdentityDecisionKind.New), [Candidate("t")]);

        hypotheses.Should().ContainSingle(h => h.Chosen).Which.Kind.Should().Be("new");
    }

    [Fact]
    public void A_candidate_listed_twice_is_one_hypothesis_and_a_decision_without_candidates_has_only_the_new_one()
    {
        Hypotheses(Decision(IdentityDecisionKind.Confirmed), [Candidate("t"), Candidate("t")]).Should().HaveCount(2);
        Hypotheses(Decision(IdentityDecisionKind.New), []).Should().ContainSingle().Which.Kind.Should().Be("new");
    }

    [Fact]
    public void Only_the_features_that_exist_on_the_signals_are_filled()
    {
        var candidate = new IdentityCandidate
        {
            Entity = Candidate("t").Entity, Signals = new() { FuzzySimilarity = 0.9, SemanticSimilarity = 0.7, ContextSimilarity = 0.5, ContextRooted = true, WriterOffered = true },
        };

        var features = Hypotheses(Decision(IdentityDecisionKind.Pending), [candidate])[0].Features;

        features.Should().BeEquivalentTo(new Dictionary<string, object?> { ["f_fuzzy"] = 0.9, ["f_semantic"] = 0.7, ["f_writer_offered"] = "offered" });
    }

    [Fact]
    public void The_writers_reference_to_a_candidate_is_its_offer()
    {
        var implied = new ExtractedEntityReference { EntityId = "t", Quote = "Tomás", Implied = true };
        var stated = new ExtractedEntityReference { EntityId = "t", Quote = "Tomás" };

        Hypotheses(Decision(IdentityDecisionKind.Confirmed), [Candidate("t")], implied)[0].Features["f_writer_offered"].Should().Be("implied");
        Hypotheses(Decision(IdentityDecisionKind.Confirmed), [Candidate("t")], stated)[0].Features["f_writer_offered"].Should().Be("offered");
        Hypotheses(Decision(IdentityDecisionKind.Confirmed), [Candidate("t")])[0].Features["f_writer_offered"].Should().Be("none");
    }

    [Theory]
    [InlineData("pablito", 5)]                 // the owner as actor: the user
    [InlineData("system:held-record-pass", 2)] // a pass of the library: a model
    [InlineData("host:support-desk", 4)]       // any other actor the host authorized: a reviewer
    [InlineData(null, 4)]
    public void A_review_s_rank_follows_its_actor(string? actor, int rank) =>
        IdentityProofMapper.ReviewRank(actor, "pablito").Should().Be(rank);

    [Fact]
    public void Refusing_a_lower_rank_is_off_by_default() =>
        new IdentityProofOptions().RefuseLowerRank.Should().BeFalse();
}
