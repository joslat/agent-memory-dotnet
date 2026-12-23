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
/// NAME-WORD-REVIEW (iteration 418): a stored person or organisation whose name holds every word of the mention's name, or
/// whose every word the mention's name holds ("Ana" and "Ana Lopez"), is held for review instead of being dropped for a
/// low spelling score. On the v17s store 74 of 75 split identities shared a name word with the earlier copy and none had
/// the same name, while the spelling gate (0.85) drops a short form of a full name. Review only: the contextual
/// adjudicator still decides, and vetoes still apply. Opt-in per type (<see cref="EntityIdentityPolicy.ReviewNameWordContainment"/>),
/// set for people and organisations by <see cref="IdentityResolutionOptions.ReviewNameWordContainment"/>.
/// </summary>
public sealed class IdentityNameWordReviewTests
{
    private const string StoredId = "person-a";
    private const string CurrentText = "Had lunch with Ana today, she is moving to Porto.";
    private const string Uncertain = "{\"decision\":\"uncertain\",\"candidateId\":null,\"evidence\":[]}";

    private readonly IIdentityAdjudicator _model = Substitute.For<IIdentityAdjudicator>();
    private string _reply = Uncertain;
    private int _modelCalls;

    public IdentityNameWordReviewTests()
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

    private static IdentityCandidate Stored(string name, string type = "PERSON", string id = StoredId) => new()
    {
        Entity = new() { EntityId = id, Name = name, Type = type, OwnerId = "bruna", Confidence = 1,
            SourceMessageIds = ["prior"], CreatedAtUtc = DateTimeOffset.UnixEpoch },
        EvidenceComplete = true,
        Signals = new() { FuzzySimilarity = 0.4, SemanticSimilarity = 0.3 },
    };

    private static IIdentityCandidateProvider Provider(params IdentityCandidate[] approximate)
    {
        var provider = Substitute.For<IIdentityCandidateProvider>();
        provider.Capabilities.Returns(new IdentityCandidateCapabilities { BoundedReads = true, CalendarValueLookup = true,
            VerifiedKeyLookup = true });
        provider.FindExactCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<CancellationToken>())
            .Returns(new IdentityCandidateSet { ExactIdentityLookupComplete = true, Candidates = [] });
        provider.FindApproximateCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<float[]?>(), Arg.Any<CancellationToken>())
            .Returns(new IdentityCandidateSet { ExactIdentityLookupComplete = true, Candidates = approximate });
        return provider;
    }

    private Task<IdentityDecisionWrite> Plan(IIdentityCandidateProvider provider, string name, bool review, string type = "PERSON",
        bool contextual = true)
    {
        var store = Substitute.For<IIdentityDecisionRepository>();
        store.IsEnabled.Returns(true); store.SupportsAtomicIngestion.Returns(true);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedEntityAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<float>());
        var ids = Substitute.For<IIdGenerator>(); ids.GenerateId().Returns("temporary");
        var options = new IdentityResolutionOptions { Enabled = true, MaxCandidates = 4, MaxAdjudicationsPerIngestion = 2 };
        options.Policies[type] = new() { ReviewNameWordContainment = review, AllowContextualConfirmation = contextual };
        var ingestion = new IdentityIngestion(IdentityConfiguration.Capture(options), new FixedClock(),
            provider, store, embeddings, ids, adjudicator: _model);
        return ingestion.PlanAsync(new() { Name = name, Type = type, Confidence = 1 },
            new() { Targets = [new() { MessageId = "current", Content = CurrentText, Role = "user", SessionId = "s",
                ConversationId = "c", TimestampUtc = DateTimeOffset.UnixEpoch }] },
            MemoryScope.For("bruna", false), default);
    }

    [Fact]
    public void The_rule_is_off_by_default()
    {
        new IdentityResolutionOptions().ReviewNameWordContainment.Should().BeFalse("NAME-WORD-REVIEW is opt-in");
        new EntityIdentityPolicy().ReviewNameWordContainment.Should().BeFalse();
        new IdentityResolutionOptions().ApplyConversationalPolicies().Policies.Values
            .Should().OnlyContain(policy => !policy.ReviewNameWordContainment);
    }

    [Fact]
    public void The_option_sets_the_rule_for_people_and_organisations_only()
    {
        var options = new IdentityResolutionOptions { ReviewNameWordContainment = true }.ApplyConversationalPolicies();

        options.Policies["PERSON"].ReviewNameWordContainment.Should().BeTrue();
        options.Policies["ORGANIZATION"].ReviewNameWordContainment.Should().BeTrue();
        options.Policies["EVENT"].ReviewNameWordContainment.Should().BeFalse("an event's short name names many events");
        options.Policies["PERSON"].AllowContextualConfirmation.Should().BeTrue("the conversational settings are kept");
    }

    [Fact]
    public void Automatic_mode_uses_the_option_for_types_left_unset()
    {
        var on = IdentityConfiguration.Capture(new IdentityResolutionOptions { ReviewNameWordContainment = true }, true, true);
        var off = IdentityConfiguration.Capture(new IdentityResolutionOptions(), true, true);

        on.PolicyFor("PERSON").ReviewNameWordContainment.Should().BeTrue();
        on.PolicyFor("EVENT").ReviewNameWordContainment.Should().BeFalse();
        off.PolicyFor("PERSON").ReviewNameWordContainment.Should().BeFalse();
    }

    [Theory]
    [InlineData("Ana", "Ana Lopez")]
    [InlineData("Ana Lopez", "Ana")]
    [InlineData("Dr Lee", "Dr Lee Chen")]
    public async Task A_name_held_whole_by_the_other_is_held_for_review(string mention, string stored)
    {
        var plan = await Plan(Provider(Stored(stored)), mention, review: true);

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Pending);
        plan.Decision.PendingEntityIds.Should().Equal(StoredId);
        _modelCalls.Should().Be(1, "the contextual adjudicator decides a held candidate");
    }

    [Fact]
    public async Task Off_the_same_candidate_is_dropped_and_the_mention_is_new()
    {
        var plan = await Plan(Provider(Stored("Ana Lopez")), "Ana", review: false);

        plan.Decision.Status.Should().Be(IdentityDecisionKind.New);
        plan.Decision.PendingEntityIds.Should().BeEmpty();
        _modelCalls.Should().Be(0);
    }

    [Theory]
    [InlineData("Ana Ruiz", "Ana Lopez")]
    [InlineData("Al", "Al Green")]
    [InlineData("Ana", "Anabel Cruz")]
    public async Task Names_that_do_not_hold_each_other_by_a_word_of_three_letters_stay_out(string mention, string stored)
    {
        var plan = await Plan(Provider(Stored(stored)), mention, review: true);

        plan.Decision.Status.Should().Be(IdentityDecisionKind.New);
        _modelCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_candidate_of_another_type_stays_out()
    {
        var plan = await Plan(Provider(Stored("Ana Lopez Studio", "ORGANIZATION")), "Ana", review: true);

        plan.Decision.Status.Should().Be(IdentityDecisionKind.New);
        _modelCalls.Should().Be(0);
    }

    [Fact]
    public async Task The_adjudicator_saying_same_joins_the_held_candidate()
    {
        _reply = "{\"decision\":\"same\",\"candidateId\":\"" + StoredId +
            "\",\"evidence\":[{\"sourceId\":\"current\",\"quote\":\"Had lunch with Ana today\"}]}";

        var plan = await Plan(Provider(Stored("Ana Lopez")), "Ana", review: true);

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        plan.Decision.ConfirmedEntityId.Should().Be(StoredId);
    }

    [Fact]
    public async Task Without_contextual_confirmation_a_same_verdict_leaves_the_held_candidate_waiting()
    {
        _reply = "{\"decision\":\"same\",\"candidateId\":\"" + StoredId +
            "\",\"evidence\":[{\"sourceId\":\"current\",\"quote\":\"Had lunch with Ana today\"}]}";

        var plan = await Plan(Provider(Stored("Ana Lopez")), "Ana", review: true, contextual: false);

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Pending, "review never confirms on its own");
        plan.Decision.PendingEntityIds.Should().Equal(StoredId);
    }
}
