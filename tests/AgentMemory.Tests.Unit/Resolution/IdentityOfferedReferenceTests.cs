using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// ER-REFUSE-TO-ASK: the writer contract turns a writer's reference away when the mention's text does not use the stored
/// name, and the mention reached identity with no link to that entity; the names differ, so the name lookup seldom found it
/// and the mention became a new identity. With <see cref="IdentityResolutionOptions.OfferRefusedWriterReferences"/> on, the
/// stored entity is a candidate held for review and the adjudicator is asked; the reference itself confirms nothing. Off,
/// the mention is planned exactly as one without a reference.
/// </summary>
public sealed class IdentityOfferedReferenceTests
{
    private const string StoredId = "person-a";
    private const string CurrentText = "Iggy fixed the gate latch again this morning.";
    private const string Same = "{\"decision\":\"same\",\"candidateId\":\"person-a\",\"evidence\":[{\"sourceId\":\"current\",\"quote\":\"Iggy fixed the gate latch\"}]}";
    private const string Different = "{\"decision\":\"different\",\"candidateId\":\"person-a\",\"evidence\":[{\"sourceId\":\"current\",\"quote\":\"Iggy fixed the gate latch\"}]}";
    private const string DifferentFromAll = "{\"decision\":\"different\",\"candidateId\":null,\"evidence\":[{\"sourceId\":\"current\",\"quote\":\"Iggy fixed the gate latch\"}]}";

    private readonly IIdentityAdjudicator _model = Substitute.For<IIdentityAdjudicator>();
    private readonly List<IdentityCandidateQuery> _approximate = [];
    private int _modelCalls;
    private string _reply = Same;

    public IdentityOfferedReferenceTests()
    {
        _model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _modelCalls++;
            return _reply;
        });
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    private static IdentityCandidate Stored(string name = "Ignatius Halvard", string type = "PERSON", string id = StoredId, bool offered = true) => new()
    {
        Entity = new() { EntityId = id, Name = name, Type = type, OwnerId = "bruna", Confidence = 1,
            SourceMessageIds = ["prior"], CreatedAtUtc = DateTimeOffset.UnixEpoch },
        Signals = new() { WriterOffered = offered },
    };

    private static ExtractedEntityReference Offered(string id = StoredId) => new() { EntityId = id, Quote = "Iggy", Offered = true };

    /// <summary>
    /// A backend that returns <paramref name="stored"/> for a query that offers an entity (the offered id resolved to its
    /// current identity), or for every query when it misbehaves.
    /// </summary>
    private IIdentityCandidateProvider Provider(IdentityCandidate stored, bool capability = true, bool returnsUnasked = false,
        IdentityCandidate[]? exact = null)
    {
        var provider = Substitute.For<IIdentityCandidateProvider>();
        provider.Capabilities.Returns(new IdentityCandidateCapabilities { BoundedReads = true, CalendarValueLookup = true,
            VerifiedKeyLookup = true, WriterOfferedLookup = capability });
        provider.FindExactCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<CancellationToken>())
            .Returns(new IdentityCandidateSet { ExactIdentityLookupComplete = true, Candidates = exact ?? [] });
        provider.FindApproximateCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<float[]?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var query = call.ArgAt<IdentityCandidateQuery>(0); _approximate.Add(query);
            return query.OfferedEntityIds.Count > 0 || returnsUnasked
                ? new IdentityCandidateSet { ExactIdentityLookupComplete = true, Candidates = [stored] }
                : new IdentityCandidateSet { ExactIdentityLookupComplete = true };
        });
        return provider;
    }

    private Task<IdentityDecisionWrite> Plan(ExtractedEntityReference? reference, bool option = true, string name = "Iggy",
        string type = "PERSON", bool allowContextualConfirmation = true, int adjudications = 2, IIdentityCandidateProvider? provider = null,
        IIdentityDecisionRepository? store = null)
    {
        store ??= Substitute.For<IIdentityDecisionRepository>();
        store.IsEnabled.Returns(true); store.SupportsAtomicIngestion.Returns(true);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedEntityAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<float>());
        var ids = Substitute.For<IIdGenerator>(); ids.GenerateId().Returns("temporary");
        var options = new IdentityResolutionOptions { Enabled = true, MaxCandidates = 4, MaxAdjudicationsPerIngestion = adjudications,
            OfferRefusedWriterReferences = option };
        options.Policies[type] = new() { AllowContextualConfirmation = allowContextualConfirmation };
        var ingestion = new IdentityIngestion(IdentityConfiguration.Capture(options), new FixedClock(),
            provider ?? Provider(Stored(type: type)), store, embeddings, ids, adjudicator: adjudications > 0 ? _model : null);
        return ingestion.PlanAsync(new() { Name = name, Type = type, Confidence = 1, Reference = reference },
            new() { Targets = [new() { MessageId = "current", Content = CurrentText, Role = "user", SessionId = "s",
                ConversationId = "c", TimestampUtc = DateTimeOffset.UnixEpoch }] },
            MemoryScope.For("bruna", false), default);
    }

    [Fact]
    public void The_option_is_off_by_default()
    {
        new IdentityResolutionOptions().OfferRefusedWriterReferences.Should().BeFalse("ER-REFUSE-TO-ASK is opt-in");
        new ExtractedEntityReference { EntityId = "e", Quote = "q" }.Offered.Should().BeFalse();
    }

    [Fact]
    public async Task With_the_option_on_the_offered_entity_is_held_for_review_and_the_adjudicator_decides()
    {
        var plan = await Plan(Offered());

        _approximate.Should().ContainSingle().Which.OfferedEntityIds.Should().Equal(StoredId);
        _modelCalls.Should().Be(1);
        plan.Decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        plan.Decision.ConfirmedEntityId.Should().Be(StoredId);
        plan.Decision.Diagnostics.Should().Contain(["writer_offered_candidate", "writer_reference_offered", "contextual_confirmed",
                "writer_offered_joined"])
            .And.NotContain("writer_reference_confirmed");
        plan.Decision.ContextualEvidence!.Verdict.Should().Be(IdentityAdjudicationVerdict.Same);
    }

    /// <summary>
    /// The harm check of 30 Nov: a join into the offered entity can carry another review reason (the turn's context nominated it
    /// too), so the reason code alone undercounts what the offer joined. The decision says so itself.
    /// </summary>
    [Fact]
    public async Task A_join_into_another_candidate_is_not_marked_as_the_offer_s()
    {
        _reply = "{\"decision\":\"same\",\"candidateId\":\"person-b\",\"evidence\":[{\"sourceId\":\"current\",\"quote\":\"Iggy fixed the gate latch\"}]}";
        var other = Stored(name: "Iggy", id: "person-b", offered: false);
        var plan = await Plan(Offered(), provider: Provider(Stored(), exact: [other]));

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        plan.Decision.ConfirmedEntityId.Should().Be("person-b");
        plan.Decision.Diagnostics.Should().Contain("writer_offered_candidate").And.NotContain("writer_offered_joined");
    }

    private static ExtractedEntityReference ImpliedOffered(string id = StoredId) =>
        new() { EntityId = id, Quote = "Iggy", Implied = true, Offered = true };

    /// <summary>
    /// ER-BIND-ONE-WORD: a fact end naming a stored person by one word not said in the turns the writer saw comes as an
    /// implied reference that is only offered. It is the one implied reference the adjudicator sees, and it joins only on
    /// the adjudicator's quoted "same"; anything else leaves it unconfirmed, and the extraction stage then drops it.
    /// </summary>
    [Fact]
    public async Task An_implied_reference_only_offered_is_put_to_the_adjudicator_and_joins_on_its_quoted_same()
    {
        var plan = await Plan(ImpliedOffered());

        _modelCalls.Should().Be(1);
        plan.Decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        plan.Decision.ConfirmedEntityId.Should().Be(StoredId);
        plan.Decision.Diagnostics.Should().Contain(["writer_reference_implied", "writer_reference_implied_offered", "writer_offered_joined"]);
    }

    [Theory]
    [InlineData(Different)]
    [InlineData("{\"decision\":\"uncertain\",\"candidateId\":null,\"evidence\":[]}")]
    public async Task An_implied_reference_only_offered_stays_unconfirmed_without_a_same(string reply)
    {
        _reply = reply;

        var plan = await Plan(ImpliedOffered());

        _modelCalls.Should().Be(1);
        plan.Decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
    }

    /// <summary>ER-FULL-NAME: an implied reference from a full name said in the turn is counted under its own code.</summary>
    [Fact]
    public async Task An_implied_full_name_reference_says_so_on_the_decision_and_never_reaches_the_adjudicator()
    {
        var plan = await Plan(new() { EntityId = StoredId, Quote = "Iggy", Implied = true, FullName = true });

        _modelCalls.Should().Be(0);
        plan.Decision.Diagnostics.Should().Contain(["writer_reference_implied", "writer_reference_full_name"]);
    }

    [Fact]
    public async Task An_implied_reference_not_offered_still_never_reaches_the_adjudicator()
    {
        var plan = await Plan(new() { EntityId = StoredId, Quote = "Iggy", Implied = true });

        _modelCalls.Should().Be(0);
        plan.Decision.Diagnostics.Should().Contain("writer_reference_implied").And.NotContain("writer_reference_implied_offered");
    }

    [Fact]
    public async Task With_the_option_off_an_implied_reference_only_offered_is_never_adjudicated_nor_confirmed()
    {
        var plan = await Plan(ImpliedOffered(), option: false, provider: Provider(Stored(), returnsUnasked: true));

        _modelCalls.Should().Be(0);
        plan.Decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
    }

    [Fact]
    public async Task The_offered_reference_alone_never_confirms()
    {
        var plan = await Plan(Offered(), adjudications: 0);

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Pending, "with no adjudicator the offered entity stays a proposal for review");
        plan.Decision.PendingEntityIds.Should().Equal(StoredId);
        plan.Decision.ConfirmedEntityId.Should().BeNull();
        plan.Decision.Diagnostics.Should().Contain("writer_reference_offered").And.NotContain("writer_reference_confirmed");
    }

    [Fact]
    public async Task An_offered_reference_never_confirms_where_a_writer_reference_would()
    {
        // The stored entity is found by its exact name, as a writer's checked reference needs; offered, it is still only reviewed.
        _reply = "{\"decision\":\"uncertain\",\"candidateId\":null,\"evidence\":[]}";
        var exact = Stored(name: "Iggy", offered: false);
        var referred = await Plan(new() { EntityId = StoredId, Quote = "Iggy" }, provider: Provider(exact, exact: [exact]));
        referred.Decision.Diagnostics.Should().Contain("writer_reference_confirmed");

        var offered = await Plan(Offered(), provider: Provider(exact, exact: [exact]));
        offered.Decision.Status.Should().Be(IdentityDecisionKind.Pending);
        offered.Decision.Diagnostics.Should().Contain(["writer_reference_offered", "contextual_uncertain"]).And.NotContain("writer_reference_confirmed");
    }

    [Fact]
    public async Task A_same_stays_for_review_where_the_type_policy_does_not_allow_contextual_confirmation()
    {
        var plan = await Plan(Offered(), allowContextualConfirmation: false);

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Pending);
        plan.Decision.PendingEntityIds.Should().Equal(StoredId);
        plan.Decision.Diagnostics.Should().Contain("contextual_same_requires_review");
    }

    [Theory]
    [InlineData(Different, "contextual_different")]
    [InlineData(DifferentFromAll, "contextual_different_from_all")]
    public async Task A_quoted_different_withdraws_the_offered_candidate(string reply, string diagnostic)
    {
        _reply = reply;
        var plan = await Plan(Offered());

        plan.Decision.Status.Should().Be(IdentityDecisionKind.New, "an entity nominated only by the writer's offer leaves no proposal once judged different");
        plan.Decision.PendingEntityIds.Should().BeEmpty();
        plan.Decision.Diagnostics.Should().Contain(diagnostic);
    }

    [Fact]
    public async Task Cannot_link_still_rejects_an_offered_candidate()
    {
        var plan = await Plan(Offered(), name: "Invoice batch 6", type: "OBJECT", provider: Provider(Stored(name: "Invoice batch 1", type: "OBJECT")));

        plan.Decision.Status.Should().Be(IdentityDecisionKind.New);
        plan.Decision.Diagnostics.Should().Contain(["writer_offered_candidate", "writer_offered_cannot_link"]);
        _modelCalls.Should().Be(0);
    }

    [Fact]
    public void The_policy_holds_an_offered_candidate_for_review_only()
    {
        var mention = new ExtractedEntity { Name = "Iggy", Type = "PERSON", Confidence = 1 };
        var context = new EntityIdentityResolutionContext { SourceMessageIds = ["current"] };
        var reviewed = IdentityPolicy.Evaluate(mention, [Stored()], context, new() { AllowContextualConfirmation = true }, MemoryScope.For("bruna", false));
        reviewed.Decision.Should().Be(IdentityDecisionKind.Pending);
        reviewed.CanAdjudicate.Should().BeTrue();
        reviewed.Reasons[StoredId].Should().Be(IdentityPolicy.WriterOfferedReview);
        IdentityPolicy.Evaluate(mention, [Stored(offered: false)], context, new() { AllowContextualConfirmation = true }, MemoryScope.For("bruna", false))
            .Decision.Should().Be(IdentityDecisionKind.New);
        var cannot = IdentityPolicy.Evaluate(new ExtractedEntity { Name = "Invoice batch 6", Type = "OBJECT", Confidence = 1 },
            [Stored(name: "Invoice batch 1", type: "OBJECT")], context, new(), MemoryScope.For("bruna", false));
        cannot.Decision.Should().Be(IdentityDecisionKind.New);
        cannot.RejectedEntityIds.Should().Equal(StoredId);
        cannot.Reasons[StoredId].Should().Be("cannot_link_numbers");
    }

    [Fact]
    public async Task With_the_option_off_an_offered_reference_plans_exactly_as_no_reference()
    {
        var withoutReference = await Plan(null, option: false);
        _approximate.Clear();
        var offered = await Plan(Offered(), option: false);

        _approximate.Should().ContainSingle().Which.OfferedEntityIds.Should().BeEmpty();
        _modelCalls.Should().Be(0);
        offered.Decision.Status.Should().Be(IdentityDecisionKind.New);
        JsonSerializer.Serialize(offered).Should().Be(JsonSerializer.Serialize(withoutReference));
    }

    [Fact]
    public async Task With_the_option_off_a_writer_offered_signal_the_planner_did_not_ask_for_is_ignored()
    {
        var plan = await Plan(Offered(), option: false, provider: Provider(Stored(), returnsUnasked: true));

        plan.Decision.Status.Should().Be(IdentityDecisionKind.New, "only a query that offered an entity may nominate it");
        _modelCalls.Should().Be(0);
    }

    [Fact]
    public async Task With_the_option_on_a_mention_without_an_offered_reference_sends_no_offered_id()
    {
        await Plan(new() { EntityId = StoredId, Quote = "Iggy" });
        await Plan(null);
        _approximate.Should().OnlyContain(query => query.OfferedEntityIds.Count == 0);
    }

    [Fact]
    public async Task An_offered_reference_is_not_resolved_through_the_decision_store()
    {
        // The backend resolved the offered observation to its current identity, so the reference names no candidate: a
        // writer's reference would be resolved through the observation's decision here; an offered one needs no read.
        var store = Substitute.For<IIdentityDecisionRepository>();
        var plan = await Plan(Offered("identity-observation-k"), store: store, adjudications: 0);
        plan.Decision.PendingEntityIds.Should().Equal(StoredId);
        await store.DidNotReceiveWithAnyArgs().GetAsync(default!, default, default);
    }

    [Fact]
    public async Task The_option_without_the_backend_capability_fails_configuration()
    {
        await FluentActions.Awaiting(() => Plan(Offered(), provider: Provider(Stored(), capability: false)))
            .Should().ThrowAsync<OptionsValidationException>();
        await FluentActions.Awaiting(() => Plan(Offered(), option: false, provider: Provider(Stored(), capability: false)))
            .Should().NotThrowAsync("off, nothing is asked of the backend");
    }
}
