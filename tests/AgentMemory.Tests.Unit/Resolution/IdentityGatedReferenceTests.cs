using System.Text.Json;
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
/// LINK-SLICE: a gated candidate (<see cref="ExtractedEntityReference.Gated"/>) is a link the writer's rules propose where
/// today's guards refuse one. It is never confirmed on the writer's word: one reader call, shown what the store bound to the
/// entity, decides, and only "same" confirms (reason <c>gated_link</c>). Measured before code: strategy
/// 10-decision-model/04-checkpoint-1.md sections 13 to 16.
/// </summary>
public sealed class IdentityGatedReferenceTests
{
    private const string StoredId = "person-a";
    private const string CurrentText = "Iggy fixed the gate latch again this morning.";
    private const string Same = "{\"verdict\":\"same\",\"why\":\"the neighbour who fixes things\"}";

    private readonly IIdentityAdjudicator _model = Substitute.For<IIdentityAdjudicator>();
    private readonly List<IdentityAdjudicationRequest> _asked = [];
    private string? _reply = Same;

    public IdentityGatedReferenceTests()
    {
        _model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            _asked.Add(call.ArgAt<IdentityAdjudicationRequest>(0));
            return _reply;
        });
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    private static IdentityCandidate Stored(string name = "Iggy", string type = "PERSON", string id = StoredId, string? owner = "bruna") => new()
    {
        Entity = new() { EntityId = id, Name = name, Type = type, OwnerId = owner, Confidence = 1,
            SourceMessageIds = ["prior"], CreatedAtUtc = DateTimeOffset.UnixEpoch },
        KnownFacts = ["Iggy | fixed | the shed door", "Iggy | lives | next door"],
        SourceTexts = ["Our neighbour Iggy fixed the shed door for us."],
    };

    private static ExtractedEntityReference Gated(string id = StoredId) => new() { EntityId = id, Quote = "Iggy", Implied = true, Gated = true };

    private static IIdentityCandidateProvider Provider(params IdentityCandidate[] exact)
    {
        var provider = Substitute.For<IIdentityCandidateProvider>();
        provider.Capabilities.Returns(new IdentityCandidateCapabilities { BoundedReads = true, CalendarValueLookup = true, VerifiedKeyLookup = true });
        provider.FindExactCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<CancellationToken>())
            .Returns(new IdentityCandidateSet { ExactIdentityLookupComplete = true, Candidates = exact });
        provider.FindApproximateCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<float[]?>(), Arg.Any<CancellationToken>())
            .Returns(new IdentityCandidateSet { ExactIdentityLookupComplete = true });
        return provider;
    }

    private Task<IdentityDecisionWrite> Plan(ExtractedEntityReference? reference, bool reader = true, bool allowContextualConfirmation = true,
        IIdentityCandidateProvider? provider = null, string type = "PERSON")
    {
        var store = Substitute.For<IIdentityDecisionRepository>();
        store.IsEnabled.Returns(true); store.SupportsAtomicIngestion.Returns(true);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedEntityAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<float>());
        var ids = Substitute.For<IIdGenerator>(); ids.GenerateId().Returns("temporary");
        var options = new IdentityResolutionOptions { Enabled = true, MaxCandidates = 4, MaxAdjudicationsPerIngestion = 2 };
        options.Policies[type] = new() { AllowContextualConfirmation = allowContextualConfirmation };
        var ingestion = new IdentityIngestion(IdentityConfiguration.Capture(options), new FixedClock(),
            provider ?? Provider(Stored(type: type)), store, embeddings, ids, adjudicator: reader ? _model : null);
        return ingestion.PlanAsync(new() { Name = "Iggy", Type = type, Confidence = 1, Reference = reference },
            new() { Targets = [new() { MessageId = "current", Content = CurrentText, Role = "user", SessionId = "s",
                ConversationId = "c", TimestampUtc = DateTimeOffset.UnixEpoch }] },
            MemoryScope.For("bruna", false), default);
    }

    [Fact]
    public void A_reference_is_not_gated_by_default() =>
        new ExtractedEntityReference { EntityId = "e", Quote = "q" }.Gated.Should().BeFalse();

    [Fact]
    public async Task The_reader_s_same_confirms_a_gated_candidate()
    {
        var plan = await Plan(Gated());

        _asked.Should().ContainSingle().Which.VerdictReply.Should().BeTrue();
        plan.Decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        plan.Decision.ConfirmedEntityId.Should().Be(StoredId);
        plan.Decision.Diagnostics.Should().Contain(["writer_reference_implied", "gated_same"]).And.NotContain("writer_reference_confirmed");
        plan.Decision.ContextualEvidence!.Verdict.Should().Be(IdentityAdjudicationVerdict.Same);
    }

    /// <summary>The same reference ungated is confirmed on the writer's word today; gated, only the reader can confirm it.</summary>
    [Fact]
    public async Task A_gated_candidate_is_never_confirmed_on_the_writer_s_word()
    {
        var ungated = await Plan(new() { EntityId = StoredId, Quote = "Iggy", Implied = true });
        ungated.Decision.Diagnostics.Should().Contain("writer_reference_confirmed");

        var withoutReader = await Plan(Gated(), reader: false);
        withoutReader.Decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        withoutReader.Decision.Diagnostics.Should().Contain("gated_no_reader").And.NotContain("writer_reference_confirmed");
    }

    [Theory]
    [InlineData("{\"verdict\":\"different\",\"why\":\"another Iggy\"}", "gated_different")]
    [InlineData("{\"verdict\":\"unsure\",\"why\":\"nothing to tell\"}", "gated_unsure")]
    [InlineData("I think it is the same person", "gated_reader_invalid")]
    [InlineData(null, "gated_reader_invalid")]
    public async Task Anything_but_same_leaves_the_candidate_unconfirmed(string? reply, string diagnostic)
    {
        _reply = reply;
        var plan = await Plan(Gated());

        plan.Decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed, "the extraction stage then drops it as a refused implied reference");
        plan.Decision.Diagnostics.Should().Contain(diagnostic);
    }

    [Fact]
    public async Task A_same_stays_for_review_where_the_type_policy_does_not_allow_contextual_confirmation()
    {
        var plan = await Plan(Gated(), allowContextualConfirmation: false);

        plan.Decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        plan.Decision.Diagnostics.Should().Contain("gated_same_requires_review");
    }

    /// <summary>
    /// LINK-FACT-ENDS (round 7): the replay's guard, kept live. A fact end whose words are all inside another candidate's
    /// longer name ("Iggy" beside a stored "Iggy Pop") is the namesake shape that failed v4; it is refused before the reader.
    /// </summary>
    [Fact]
    public async Task A_fact_end_inside_another_candidate_s_longer_name_is_refused_before_the_reader()
    {
        var plan = await Plan(Gated() with { FactEnd = true }, provider: Provider(Stored(), Stored(name: "Iggy Pop", id: "person-b")));

        plan.Decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        plan.Decision.Diagnostics.Should().Contain("gated_fact_end_contained");
        _asked.Should().BeEmpty();
    }

    [Fact]
    public async Task A_confirmed_fact_end_is_named_on_its_decision()
    {
        var plan = await Plan(Gated() with { FactEnd = true });

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        plan.Decision.Diagnostics.Should().Contain(["gated_same", "identity_fact_end"]);
    }

    [Fact]
    public async Task A_shared_entity_is_never_joined_on_the_reader_s_same()
    {
        var plan = await Plan(Gated(), provider: Provider(Stored(owner: null)));

        plan.Decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        _asked.Should().BeEmpty();
    }

    [Fact]
    public void The_reader_is_shown_the_entity_s_own_facts_and_its_namesakes_of_a_comparable_kind()
    {
        var held = Stored();
        var namesake = Stored(name: "Iggy Pop", id: "person-b") with { SourceTexts = ["Iggy Pop is playing in Leeds."] };
        var possession = Stored(name: "Iggy's bike", type: "OBJECT", id: "thing-c");
        var street = Stored(name: "Iggy Street", type: "LOCATION", id: "place-d");
        var window = new ExtractionWindow
        {
            Targets = [new() { MessageId = "current", Content = CurrentText, Role = "user", SessionId = "s", ConversationId = "c", TimestampUtc = DateTimeOffset.UnixEpoch }],
            Context = [new() { MessageId = "before", Content = "The gate blew open in the storm.", Role = "user", SessionId = "s", ConversationId = "c", TimestampUtc = DateTimeOffset.UnixEpoch }],
        };

        using var data = JsonDocument.Parse(IdentityIngestion.GatedReadData("Iggy", held, [held, namesake, possession, street], window));
        var root = data.RootElement;

        root.GetProperty("name").GetString().Should().Be("Iggy");
        root.GetProperty("held").GetProperty("facts").EnumerateArray().Select(f => f.GetString()).Should().Equal(held.KnownFacts);
        root.GetProperty("held").GetProperty("firstSaid").GetString().Should().Be("Our neighbour Iggy fixed the shed door for us.");
        root.GetProperty("others").EnumerateArray().Select(o => o.GetProperty("name").GetString()).Should().Equal(["Iggy Pop"],
            "a possession and a place are no namesakes of a person");
        root.GetProperty("earlier").EnumerateArray().Select(t => t.GetString()).Should().Equal(["The gate blew open in the storm."]);
        root.GetProperty("message").GetString().Should().Be(CurrentText);
    }

    [Theory]
    [InlineData("{\"verdict\":\"same\",\"why\":\"x\"}", "same")]
    [InlineData("Sure: {\"verdict\": \"Different\"} done", "different")]
    [InlineData("{\"verdict\":\"maybe\"}", "reader_invalid")]
    [InlineData("{\"decision\":\"same\"}", "reader_invalid")]
    [InlineData("[]", "reader_invalid")]
    public void The_verdict_is_read_from_one_json_object(string reply, string verdict) =>
        IdentityIngestion.ParseVerdict(reply).Should().Be(verdict);
}
