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
    private readonly Queue<string?> _replies = new();

    public IdentityGatedReferenceTests()
    {
        _model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            _asked.Add(call.ArgAt<IdentityAdjudicationRequest>(0));
            return _replies.Count > 0 ? _replies.Dequeue() : _reply;
        });
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    private static IdentityCandidate Stored(string name = "Iggy", string type = "PERSON", string id = StoredId, string? owner = "bruna",
        int minutes = 0) => new()
    {
        Entity = new() { EntityId = id, Name = name, Type = type, OwnerId = owner, Confidence = 1,
            SourceMessageIds = ["prior"], CreatedAtUtc = DateTimeOffset.UnixEpoch.AddMinutes(minutes) },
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
        IIdentityCandidateProvider? provider = null, string type = "PERSON", bool place = false, bool readerOnly = false,
        string name = "Iggy", string text = CurrentText, IReadOnlyList<string>? record = null)
    {
        var store = Substitute.For<IIdentityDecisionRepository>();
        store.IsEnabled.Returns(true); store.SupportsAtomicIngestion.Returns(true);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedEntityAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<float>());
        var ids = Substitute.For<IIdGenerator>(); ids.GenerateId().Returns("temporary");
        var options = new IdentityResolutionOptions { Enabled = true, MaxCandidates = 4, MaxAdjudicationsPerIngestion = 2, PlaceSharedNames = place };
        options.Policies[type] = new() { AllowContextualConfirmation = allowContextualConfirmation };
        var ingestion = new IdentityIngestion(IdentityConfiguration.Capture(options), new FixedClock(),
            provider ?? Provider(Stored(type: type)), store, embeddings, ids, adjudicator: reader ? _model : null);
        return ingestion.PlanAsync(new() { Name = name, Type = type, Confidence = 1, Reference = reference },
            new() { Targets = [new() { MessageId = "current", Content = text, Role = "user", SessionId = "s",
                ConversationId = "c", TimestampUtc = DateTimeOffset.UnixEpoch }] },
            MemoryScope.For("bruna", false), default, readerOnly: readerOnly, recordCandidates: record);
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

    // SHARED-NAME-PLACE: the held Iggy (first said a minute after the other) and a namesake neighbour of the same name.
    private static IdentityCandidate Namesake(string? owner = "bruna") =>
        Stored(id: "person-b", owner: owner) with { SourceTexts = ["Iggy from my climbing club broke his wrist."], KnownFacts = ["Iggy | climbs | at the club"] };

    private static IIdentityCandidateProvider TwoIggys(string? namesakeOwner = "bruna") =>
        Provider(Stored(minutes: 1), Namesake(namesakeOwner));

    [Fact]
    public void Placement_is_off_by_default() => new IdentityResolutionOptions().PlaceSharedNames.Should().BeFalse();

    [Fact]
    public async Task Off_the_reader_judges_the_held_candidate_alone_even_beside_a_namesake()
    {
        var plan = await Plan(Gated(), provider: TwoIggys());

        _asked.Should().ContainSingle().Which.SystemInstructions.Should().Be(IdentityIngestion.GatedReadInstructions);
        plan.Decision.ConfirmedEntityId.Should().Be(StoredId);
        plan.Decision.Diagnostics.Should().NotContain("gated_place_other");
    }

    [Fact]
    public async Task On_without_a_namesake_the_reader_judges_the_held_candidate_as_before()
    {
        var plan = await Plan(Gated(), place: true);

        _asked.Should().ContainSingle().Which.SystemInstructions.Should().Be(IdentityIngestion.GatedReadInstructions);
        plan.Decision.ConfirmedEntityId.Should().Be(StoredId);
    }

    [Fact]
    public async Task On_a_sure_pick_of_the_held_candidate_confirms_it()
    {
        _reply = "{\"pick\":\"2\",\"confidence\":\"sure\"}";
        var plan = await Plan(Gated(), provider: TwoIggys(), place: true);

        _asked.Should().ContainSingle().Which.SystemInstructions.Should().Be(IdentityIngestion.PlaceReadInstructions);
        plan.Decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        plan.Decision.ConfirmedEntityId.Should().Be(StoredId, "candidates are listed oldest first: the namesake is 1, the held Iggy 2");
        plan.Decision.Diagnostics.Should().Contain("gated_same").And.NotContain("gated_place_other");
    }

    [Fact]
    public async Task On_a_sure_pick_of_the_namesake_moves_the_link_to_it()
    {
        _reply = "{\"pick\":\"1\",\"confidence\":\"sure\"}";
        var plan = await Plan(Gated(), provider: TwoIggys(), place: true);

        plan.Decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        plan.Decision.ConfirmedEntityId.Should().Be("person-b");
        plan.Decision.Diagnostics.Should().Contain(["gated_same", "gated_place_other"]);
        plan.Decision.ContextualEvidence!.CandidateId.Should().Be("person-b");
    }

    [Theory]
    [InlineData("{\"pick\":\"1\",\"confidence\":\"unsure\"}", "gated_place_unsure")]
    [InlineData("{\"pick\":\"cannot tell\",\"confidence\":\"sure\"}", "gated_place_cannot_tell")]
    [InlineData("{\"pick\":\"3\",\"confidence\":\"sure\"}", "gated_place_reader_invalid")]
    [InlineData("{\"verdict\":\"same\"}", "gated_place_reader_invalid")]
    [InlineData(null, "gated_place_reader_invalid")]
    public async Task On_anything_but_a_sure_pick_leaves_the_name_unconfirmed(string? reply, string diagnostic)
    {
        _reply = reply;
        var plan = await Plan(Gated(), provider: TwoIggys(), place: true);

        plan.Decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        plan.Decision.Diagnostics.Should().Contain(diagnostic);
    }

    [Fact]
    public async Task On_a_pick_of_shared_knowledge_is_never_joined()
    {
        _reply = "{\"pick\":\"1\",\"confidence\":\"sure\"}";
        var plan = await Plan(Gated(), provider: TwoIggys(namesakeOwner: null), place: true);

        plan.Decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        plan.Decision.ConfirmedEntityId.Should().NotBe("person-b");
    }

    [Fact]
    public void The_placement_reader_sees_every_namesake_alike_oldest_first_by_its_first_message_only()
    {
        var held = Stored(minutes: 1);
        var namesake = Namesake();
        var possession = Stored(name: "Iggy's bike", type: "OBJECT", id: "thing-c");
        var window = new ExtractionWindow
        {
            Targets = [new() { MessageId = "current", Content = CurrentText, Role = "user", SessionId = "s", ConversationId = "c", TimestampUtc = DateTimeOffset.UnixEpoch }],
            Context = [new() { MessageId = "before", Content = "The gate blew open in the storm.", Role = "user", SessionId = "s", ConversationId = "c", TimestampUtc = DateTimeOffset.UnixEpoch }],
        };

        var shared = IdentityIngestion.SharedNameCandidates("Iggy", held, [held, namesake, possession]);
        shared.Select(candidate => candidate.Entity.EntityId).Should().Equal(["person-b", StoredId]);
        using var data = JsonDocument.Parse(IdentityIngestion.PlaceReadData("Iggy", shared, window));
        var root = data.RootElement;

        root.GetProperty("name").GetString().Should().Be("Iggy");
        var candidates = root.GetProperty("candidates").EnumerateArray().ToArray();
        candidates.Select(c => c.GetProperty("id").GetString()).Should().Equal(["1", "2"]);
        candidates.Select(c => c.GetProperty("firstSaid").GetString()).Should().Equal(
            ["Iggy from my climbing club broke his wrist.", "Our neighbour Iggy fixed the shed door for us."]);
        candidates.Select(c => c.TryGetProperty("facts", out var facts)).Should().OnlyContain(has => !has, "no candidate is shown by what was filed under it");
        root.TryGetProperty("held", out _).Should().BeFalse("no candidate is marked as the held one");
        root.GetProperty("earlier").EnumerateArray().Select(t => t.GetString()).Should().Equal(["The gate blew open in the storm."]);
        root.GetProperty("message").GetString().Should().Be(CurrentText);
    }

    [Theory]
    [InlineData("{\"pick\":\"2\",\"confidence\":\"sure\"}", 2, 1, "sure")]
    [InlineData("ok {\"pick\": 1, \"confidence\": \"Sure\"}", 2, 0, "sure")]
    [InlineData("{\"pick\":\"2\"}", 2, null, "unsure")]
    [InlineData("{\"pick\":\"Cannot tell\",\"confidence\":\"unsure\"}", 2, null, "cannot_tell")]
    [InlineData("{\"pick\":\"None\",\"confidence\":\"sure\"}", 2, null, "none")]
    [InlineData("{\"pick\":\"0\",\"confidence\":\"sure\"}", 2, null, "reader_invalid")]
    [InlineData("{\"pick\":\"-1\",\"confidence\":\"sure\"}", 2, null, "reader_invalid")]
    [InlineData("[]", 2, null, "reader_invalid")]
    public void The_placement_is_read_from_one_json_object(string reply, int count, int? index, string outcome) =>
        IdentityIngestion.ParsePlacement(reply, count).Should().Be((index, outcome));

    // PLACE-2: a scanned "Ana" beside a stored "Ana Lopez" and "Ana Silva": the planner holds neither for review (New).
    private const string AnaText = "Ana brought the cake to the party.";
    private static IIdentityCandidateProvider TwoAnas() => Provider(
        Stored(name: "Ana Lopez", id: "person-l", minutes: 1) with { SourceTexts = ["My cousin Ana Lopez moved to Porto."] },
        Stored(name: "Ana Silva", id: "person-s", minutes: 2) with { SourceTexts = ["Ana Silva runs the bakery on our street."] });
    private static ExtractedEntityReference ScannedAna() => new() { EntityId = "person-l", Quote = "Ana", Implied = true, Gated = true };

    private Task<IdentityDecisionWrite> PlanAna(bool place = true, bool readerOnly = true, IIdentityCandidateProvider? provider = null,
        IReadOnlyList<string>? record = null) =>
        Plan(ScannedAna(), provider: provider ?? TwoAnas(), place: place, readerOnly: readerOnly, name: "Ana", text: AnaText, record: record);

    private static IIdentityCandidateProvider OneAna() =>
        Provider(Stored(name: "Ana Lopez", id: "person-l") with { SourceTexts = ["My cousin Ana Lopez moved to Porto."] });

    [Fact]
    public async Task Off_a_scanned_name_the_planner_leaves_new_is_never_read()
    {
        var plan = await PlanAna(place: false);

        _asked.Should().BeEmpty();
        plan.Decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        plan.Decision.Diagnostics.Should().Contain("gated_not_candidate");
    }

    [Fact]
    public async Task On_a_scanned_name_the_planner_leaves_new_is_placed_among_its_namesakes()
    {
        _reply = "{\"pick\":\"2\",\"confidence\":\"sure\"}";
        var plan = await PlanAna();

        _asked.Should().ContainSingle().Which.SystemInstructions.Should().Be(IdentityIngestion.PlaceReadInstructions);
        plan.Decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        plan.Decision.ConfirmedEntityId.Should().Be("person-s");
        plan.Decision.Diagnostics.Should().Contain(["gated_same", "gated_place_other"]);
    }

    [Fact]
    public async Task On_a_sure_pick_of_the_record_s_own_candidate_is_named_as_opened()
    {
        _reply = "{\"pick\":\"1\",\"confidence\":\"sure\"}";
        var plan = await PlanAna();

        plan.Decision.ConfirmedEntityId.Should().Be("person-l");
        plan.Decision.Diagnostics.Should().Contain(["gated_same", "gated_place_opened"]);
    }

    [Theory]
    [InlineData("{\"pick\":\"none\",\"confidence\":\"sure\"}", "gated_place_none")]
    [InlineData("{\"pick\":\"cannot tell\",\"confidence\":\"unsure\"}", "gated_place_cannot_tell")]
    public async Task On_an_opened_name_without_a_sure_pick_stays_unlinked_and_the_held_reader_is_not_asked(string reply, string diagnostic)
    {
        _reply = reply;
        var plan = await PlanAna();

        _asked.Should().ContainSingle();
        plan.Decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        plan.Decision.Diagnostics.Should().Contain(diagnostic);
    }

    [Fact]
    public async Task On_a_writer_s_gated_reference_is_not_opened_when_the_planner_leaves_it_new()
    {
        var plan = await PlanAna(readerOnly: false);

        _asked.Should().BeEmpty();
        plan.Decision.Diagnostics.Should().Contain(code => code.StartsWith("gated_not_candidate", StringComparison.Ordinal));
    }

    // PLACE-3: an opened record with one comparable candidate left is placed too, by the same reader and instructions.
    [Fact]
    public async Task On_an_opened_name_with_one_candidate_is_placed_and_a_sure_pick_links_it()
    {
        _reply = "{\"pick\":\"1\",\"confidence\":\"sure\"}";
        var plan = await PlanAna(provider: OneAna(), record: ["person-l"]);

        var asked = _asked.Should().ContainSingle().Which;
        asked.SystemInstructions.Should().Be(IdentityIngestion.PlaceReadInstructions);
        asked.DataJson.Should().Contain("Ana Lopez").And.NotContain("Ana Silva");
        plan.Decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        plan.Decision.ConfirmedEntityId.Should().Be("person-l");
        plan.Decision.Diagnostics.Should().Contain(["gated_same", "gated_place_opened"]);
    }

    [Theory]
    [InlineData("{\"pick\":\"none\",\"confidence\":\"sure\"}", "gated_place_none")]
    [InlineData("{\"pick\":\"1\",\"confidence\":\"unsure\"}", "gated_place_unsure")]
    [InlineData("{\"pick\":\"cannot tell\",\"confidence\":\"unsure\"}", "gated_place_cannot_tell")]
    public async Task On_an_opened_name_with_one_candidate_and_no_sure_pick_stays_unlinked(string reply, string diagnostic)
    {
        _reply = reply;
        var plan = await PlanAna(provider: OneAna(), record: ["person-l"]);

        _asked.Should().ContainSingle();
        plan.Decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        plan.Decision.Diagnostics.Should().Contain(diagnostic);
    }

    [Fact]
    public async Task On_an_opened_name_whose_record_names_a_candidate_the_list_lacks_is_never_read()
    {
        var plan = await PlanAna(provider: OneAna(), record: ["person-l", "person-s"]);

        _asked.Should().BeEmpty();
        plan.Decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        plan.Decision.Diagnostics.Should().Contain("gated_place_incomplete");
    }

    [Fact]
    public async Task On_an_opened_name_whose_record_candidates_are_all_listed_is_placed()
    {
        _reply = "{\"pick\":\"2\",\"confidence\":\"sure\"}";
        var plan = await PlanAna(record: ["person-l", "person-s"]);

        _asked.Should().ContainSingle();
        plan.Decision.ConfirmedEntityId.Should().Be("person-s");
    }

    [Fact]
    public async Task On_a_held_candidate_with_no_namesake_is_still_read_by_the_held_reader()
    {
        var plan = await Plan(Gated(), place: true);

        _asked.Should().ContainSingle().Which.SystemInstructions.Should().Be(IdentityIngestion.GatedReadInstructions);
        plan.Decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
    }

    [Fact]
    public async Task On_a_placement_that_cannot_tell_asks_the_held_candidate_reader_as_before()
    {
        _replies.Enqueue("{\"pick\":\"cannot tell\",\"confidence\":\"unsure\"}");
        _replies.Enqueue(Same);
        var plan = await Plan(Gated(), provider: TwoIggys(), place: true);

        _asked.Select(request => request.SystemInstructions).Should().Equal(
            [IdentityIngestion.PlaceReadInstructions, IdentityIngestion.GatedReadInstructions]);
        plan.Decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        plan.Decision.ConfirmedEntityId.Should().Be(StoredId);
        plan.Decision.Diagnostics.Should().Contain(["gated_same", "gated_place_held"]);
    }

    [Fact]
    public async Task On_a_placement_that_says_none_does_not_ask_the_held_candidate_reader()
    {
        _reply = "{\"pick\":\"none\",\"confidence\":\"sure\"}";
        var plan = await Plan(Gated(), provider: TwoIggys(), place: true);

        _asked.Should().ContainSingle();
        plan.Decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        plan.Decision.Diagnostics.Should().Contain("gated_place_none");
    }

    [Fact]
    public void A_rejected_namesake_is_not_listed_for_placement()
    {
        var held = Stored(minutes: 1);
        IdentityIngestion.SharedNameCandidates("Iggy", held, [held, Namesake()], ["person-b"])
            .Select(candidate => candidate.Entity.EntityId).Should().Equal([StoredId]);
    }
}
