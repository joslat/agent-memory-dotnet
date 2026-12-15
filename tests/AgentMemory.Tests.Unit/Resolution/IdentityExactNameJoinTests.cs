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
/// ER-JOIN-EXACT: a thing whose only candidate, once every lookup is in, has its type and its exact name (a proper name,
/// with a capitalised word) is that candidate. Replayed before code on every stored run of four conversations: things 140
/// right joins and 0 wrong, events 16 and 0; places 126 and 2, so places stay out. On the paid v6 pair events made a wrong
/// join and were dropped, as registered. Opt-in per type (<see cref="EntityIdentityPolicy.JoinSoleExactNameCandidate"/>),
/// set for things by <see cref="IdentityResolutionOptions.JoinExactNameThings"/>. No model call. The rule is the policy's
/// own, so the decision write's revalidation, which re-runs the policy, keeps the join.
/// </summary>
public sealed class IdentityExactNameJoinTests
{
    private const string StoredId = "thing-a";
    private const string CurrentText = "We drove the Silver Comet down to the coast again.";
    private const string Uncertain = "{\"decision\":\"uncertain\",\"candidateId\":null,\"evidence\":[]}";

    private readonly IIdentityAdjudicator _model = Substitute.For<IIdentityAdjudicator>();
    private int _modelCalls;
    private int _approximateCalls;

    public IdentityExactNameJoinTests()
    {
        _model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _modelCalls++;
            return Uncertain;
        });
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    private static IdentityCandidate Stored(string name = "Silver Comet", string type = "OBJECT", string id = StoredId,
        bool complete = true, double? fuzzy = null) => new()
    {
        Entity = new() { EntityId = id, Name = name, Type = type, OwnerId = "bruna", Confidence = 1,
            SourceMessageIds = ["prior"], CreatedAtUtc = DateTimeOffset.UnixEpoch },
        EvidenceComplete = complete,
        Signals = new() { FuzzySimilarity = fuzzy },
    };

    private IIdentityCandidateProvider Provider(IdentityCandidate[] exact, IdentityCandidate[]? approximate = null)
    {
        var provider = Substitute.For<IIdentityCandidateProvider>();
        provider.Capabilities.Returns(new IdentityCandidateCapabilities { BoundedReads = true, CalendarValueLookup = true,
            VerifiedKeyLookup = true });
        provider.FindExactCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<CancellationToken>())
            .Returns(new IdentityCandidateSet { ExactIdentityLookupComplete = true, Candidates = exact });
        provider.FindApproximateCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<float[]?>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _approximateCalls++;
            return new IdentityCandidateSet { ExactIdentityLookupComplete = true, Candidates = approximate ?? [] };
        });
        return provider;
    }

    private Task<IdentityDecisionWrite> Plan(IIdentityCandidateProvider provider, string name = "Silver Comet", string type = "OBJECT",
        bool join = true, EntityIdentityPolicy? policy = null, string text = CurrentText)
    {
        var store = Substitute.For<IIdentityDecisionRepository>();
        store.IsEnabled.Returns(true); store.SupportsAtomicIngestion.Returns(true);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedEntityAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<float>());
        var ids = Substitute.For<IIdGenerator>(); ids.GenerateId().Returns("temporary");
        var options = new IdentityResolutionOptions { Enabled = true, MaxCandidates = 4, MaxAdjudicationsPerIngestion = 2 };
        options.Policies[type] = policy ?? new() { JoinSoleExactNameCandidate = join };
        var ingestion = new IdentityIngestion(IdentityConfiguration.Capture(options), new FixedClock(),
            provider, store, embeddings, ids, adjudicator: _model);
        return ingestion.PlanAsync(new() { Name = name, Type = type, Confidence = 1 },
            new() { Targets = [new() { MessageId = "current", Content = text, Role = "user", SessionId = "s",
                ConversationId = "c", TimestampUtc = DateTimeOffset.UnixEpoch }] },
            MemoryScope.For("bruna", false), default);
    }

    [Theory]
    [InlineData("Another Erin Reed joined the choir.", IdentityDecisionKind.Pending)]
    [InlineData("Erin Reed joined another choir.", IdentityDecisionKind.Confirmed)]
    public async Task A_custom_exact_name_policy_still_respects_a_distinct_person(string text, IdentityDecisionKind expected)
    {
        var plan = await Plan(Provider([Stored("Erin Reed", "PERSON")]), "Erin Reed", "PERSON", text: text);
        plan.Decision.Status.Should().Be(expected);
        _modelCalls.Should().Be(0);
    }

    [Fact]
    public void The_rule_is_off_by_default()
    {
        new IdentityResolutionOptions().JoinExactNameThings.Should().BeFalse("ER-JOIN-EXACT is opt-in");
        new EntityIdentityPolicy().JoinSoleExactNameCandidate.Should().BeFalse();
    }

    [Fact]
    public void The_option_sets_the_rule_for_things_only()
    {
        var options = new IdentityResolutionOptions { JoinExactNameThings = true }.ApplyConversationalPolicies();

        options.Policies["OBJECT"].JoinSoleExactNameCandidate.Should().BeTrue();
        options.Policies["EVENT"].JoinSoleExactNameCandidate.Should().BeFalse("events made a wrong join on the paid v6 pair and were dropped");
        options.Policies["EVENT"].AllowContextualConfirmation.Should().BeTrue("the conversational settings of EVENT are kept");
        options.Policies["OBJECT"].AllowContextualConfirmation.Should().BeFalse("joining by exact name opens no contextual confirmation");
        foreach (var type in new[] { "PERSON", "ORGANIZATION" })
            options.Policies[type].JoinSoleExactNameCandidate.Should().BeFalse();
        options.Policies.ContainsKey("LOCATION").Should().BeFalse("places stay out: their replay holds 2 wrong joins in 128");
        new IdentityResolutionOptions().ApplyConversationalPolicies().Policies.Values
            .Should().OnlyContain(policy => !policy.JoinSoleExactNameCandidate);
    }

    [Fact]
    public void Automatic_mode_uses_the_option_for_types_left_unset()
    {
        var on = IdentityConfiguration.Capture(new IdentityResolutionOptions { JoinExactNameThings = true }, true, true);
        var off = IdentityConfiguration.Capture(new IdentityResolutionOptions(), true, true);

        on.PolicyFor("OBJECT").JoinSoleExactNameCandidate.Should().BeTrue();
        on.PolicyFor("EVENT").JoinSoleExactNameCandidate.Should().BeFalse();
        on.PolicyFor("LOCATION").JoinSoleExactNameCandidate.Should().BeFalse();
        off.PolicyFor("OBJECT").JoinSoleExactNameCandidate.Should().BeFalse();
        off.PolicyFor("EVENT").JoinSoleExactNameCandidate.Should().BeFalse();
    }

    [Fact]
    public async Task A_thing_whose_only_candidate_has_its_exact_name_and_type_joins_it_without_a_model_call()
    {
        var plan = await Plan(Provider([Stored()]));

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        plan.Decision.ConfirmedEntityId.Should().Be(StoredId);
        plan.Decision.ContextualEvidence.Should().BeNull();
        plan.Decision.Diagnostics.Should().Contain(IdentityPolicy.ExactNameSoleCandidate);
        _modelCalls.Should().Be(0);
        _approximateCalls.Should().Be(1, "the rule waits until the approximate lookup has had its chance to add a rival");
    }

    [Fact]
    public async Task Another_type_a_host_opts_in_joins_the_same_way_and_case_or_spacing_do_not_matter()
    {
        var plan = await Plan(Provider([Stored(name: "Harbour  Lights Festival", type: "EVENT")]), name: "harbour lights Festival", type: "EVENT");

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        plan.Decision.ConfirmedEntityId.Should().Be(StoredId);
        _modelCalls.Should().Be(0);
    }

    [Fact]
    public async Task Without_the_rule_the_same_mention_is_held_for_review_and_the_adjudicator_is_asked()
    {
        var plan = await Plan(Provider([Stored()]), join: false);

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Pending);
        plan.Decision.PendingEntityIds.Should().Equal(StoredId);
        plan.Decision.Diagnostics.Should().NotContain(IdentityPolicy.ExactNameSoleCandidate);
        _modelCalls.Should().Be(1);
    }

    [Fact]
    public async Task Two_candidates_of_the_exact_name_are_never_joined_by_it()
    {
        var plan = await Plan(Provider([Stored(), Stored(id: "thing-b")]));

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Pending);
        plan.Decision.PendingEntityIds.Should().BeEquivalentTo([StoredId, "thing-b"]);
        _modelCalls.Should().Be(1);
    }

    [Fact]
    public async Task A_rival_the_approximate_lookup_adds_for_review_stops_the_join()
    {
        // The exact lookup alone would satisfy the rule; the first evaluation must not confirm before the second lookup.
        var plan = await Plan(Provider([Stored()], approximate: [Stored(name: "Silver Comets", id: "thing-b", fuzzy: 0.95)]));

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Pending);
        plan.Decision.PendingEntityIds.Should().BeEquivalentTo([StoredId, "thing-b"]);
        _modelCalls.Should().Be(1);
    }

    [Theory]
    [InlineData("silver comet")]        // no capitalised word: a common noun phrase, not a name
    [InlineData("The kettle")]          // its only capitalised word is a small word
    public async Task A_name_without_a_proper_word_is_not_joined_by_it(string name)
    {
        var plan = await Plan(Provider([Stored(name: name)]), name: name);

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Pending);
        _modelCalls.Should().Be(1);
    }

    [Fact]
    public async Task A_candidate_of_a_compatible_but_different_type_is_not_joined_by_it()
    {
        var policy = new EntityIdentityPolicy { JoinSoleExactNameCandidate = true, CompatibleTypes = ["PRODUCT"] };
        var plan = await Plan(Provider([Stored(type: "PRODUCT")]), policy: policy);

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Pending);
        _modelCalls.Should().Be(1);
    }

    [Fact]
    public async Task A_candidate_with_incomplete_evidence_is_not_joined_by_it()
    {
        var plan = await Plan(Provider([Stored(complete: false)]));

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Pending);
        plan.Decision.ConfirmedEntityId.Should().BeNull();
    }

    [Fact]
    public async Task A_candidate_found_only_by_a_similar_name_is_not_joined_by_it()
    {
        var plan = await Plan(Provider([], approximate: [Stored(name: "Silver Comets", fuzzy: 0.95)]));

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Pending);
        _modelCalls.Should().Be(1);
    }

    [Fact]
    public void The_policy_joins_only_when_told_the_candidate_list_is_final()
    {
        // The decision write's revalidation calls the policy with every candidate it has: the default is final.
        var policy = new EntityIdentityPolicy { JoinSoleExactNameCandidate = true };
        var mention = new ExtractedEntity { Name = "Silver Comet", Type = "OBJECT", Confidence = 1 };
        var context = new EntityIdentityResolutionContext { SourceMessageIds = ["current"] };
        var scope = MemoryScope.For("bruna", false);

        var final = IdentityPolicy.Evaluate(mention, [Stored()], context, policy, scope);
        var partial = IdentityPolicy.Evaluate(mention, [Stored()], context, policy, scope, candidatesFinal: false);

        final.Decision.Should().Be(IdentityDecisionKind.Confirmed);
        final.ConfirmedEntityId.Should().Be(StoredId);
        final.Reasons[StoredId].Should().Be(IdentityPolicy.ExactNameSoleCandidate);
        partial.Decision.Should().Be(IdentityDecisionKind.Pending);
        partial.Reasons[StoredId].Should().Be("candidate_for_review");
    }
}
