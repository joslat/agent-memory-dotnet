using System.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services;
using AgentMemory.Extraction.Llm;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.Extraction;

/// <summary>
/// R9-RECORD option 1 (<see cref="LlmExtractionOptions.MemoryWriterUnresolvedMentions"/>): the writer's free scan, the rule
/// that makes a mention a record (strategy designs/entity/12-round9/04-record-design.md sections 2, 4 and 8), and that the
/// option changes no request and no decision. No model, no store.
/// </summary>
public sealed class UnresolvedMentionTests
{
    private const string Owner = "bruna";
    private static readonly MemoryScope Owned = MemoryScope.For(Owner, false);
    private static readonly DateTimeOffset SaidAt = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static Entity Stored(string id, string name, string type = "PERSON", params string[] aliases) => new()
    {
        EntityId = id, Name = name, Type = type, OwnerId = Owner, Confidence = 1, SourceMessageIds = ["prior"],
        CreatedAtUtc = DateTimeOffset.UnixEpoch, Aliases = aliases,
    };

    private static readonly Entity AnaRuiz = Stored("ana", "Ana Ruiz");
    private static readonly Entity AnaOrtega = Stored("ortega", "Ana Ortega");

    private static Message Turn(string text, string id = "current") => new()
    {
        MessageId = id, ConversationId = "c", SessionId = "s", Role = "user", Content = text, TimestampUtc = SaidAt,
    };

    private static MemoryWriterOps.Stored Shown(Entity entity, int n = 1) =>
        new(entity.EntityId, 'E', $"{entity.Name} ({entity.Type})") { Label = "E" + n, Entity = entity };

    // ---- The writer's free scan (section 2) ----

    [Fact]
    public void The_option_is_off_by_default() =>
        new LlmExtractionOptions().MemoryWriterUnresolvedMentions.Should().BeFalse("R9-RECORD is opt-in");

    [Fact]
    public void The_scan_lists_the_last_message_s_capitalised_runs_where_it_says_them()
    {
        const string text = "Lunch with Ana today.";
        var listed = MemoryWriterOps.ScanMentions(text, [Shown(AnaRuiz)], owner: null);

        listed.Select(item => item.Said).Should().Equal("Lunch", "Ana");
        var ana = listed[1];
        (ana.QuoteStart, ana.QuoteEnd).Should().Be((11, 14));
        text[ana.QuoteStart..ana.QuoteEnd].Should().Be("Ana");
        ana.Origin.Should().Be(ListedMention.ScanOrigin);
        ana.Type.Should().BeNull("a run is not a shown name: its type is unknown");
        ana.EntityId.Should().BeNull("the scan points at nothing");
    }

    [Fact]
    public void A_run_is_listed_whole_and_a_closing_possessive_is_left_out()
    {
        MemoryWriterOps.ScanMentions("Yesterday Ana called.", [], owner: null).Select(item => item.Said).Should().Equal("Yesterday Ana");
        MemoryWriterOps.ScanMentions("We slept at Ana's flat.", [], owner: null).Select(item => item.Said).Should().Equal("Ana");
    }

    [Fact]
    public void The_owner_is_never_listed_and_a_shown_name_said_whole_comes_with_its_type()
    {
        var owner = Stored("self", "Bruna Costa");
        var listed = MemoryWriterOps.ScanMentions("Bruna Costa and Ana Ruiz met; Bruna laughed.", [Shown(owner), Shown(AnaRuiz, 2)], owner: "Bruna Costa");

        listed.Select(item => item.Said).Should().Equal("Ana Ruiz");
        listed[0].Type.Should().Be("PERSON");
    }

    [Fact]
    public void A_shown_alias_said_whole_is_listed_in_any_case()
    {
        var vale = Stored("vale", "Valentina Ríos", "PERSON", "Vale");
        var listed = MemoryWriterOps.ScanMentions("ran into vale at the market", [Shown(vale)], owner: null);

        listed.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Said = "vale", QuoteStart = 9, QuoteEnd = 13, Type = "PERSON" });
    }

    // ---- The writer: off is byte-identical, on adds no call (sections 1 and 8.1) ----

    private const string Reply = """{"ops":[{"op":"add","kind":"fact","text":"user | had lunch with | Ana","quote":"Lunch with Ana today","ref":null}]}""";

    private static async Task<(UnifiedExtractionResult Result, List<string> Requests)> Write(bool unresolved, MemoryScope scope,
        bool eventIdentities = true, string reply = Reply, string text = "Lunch with Ana today, she loved the paella.",
        Entity? shownEntity = null)
    {
        var chat = Substitute.For<IChatClient>();
        var requests = new List<string>();
        chat.GetResponseAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatOptions?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var options = call.Arg<ChatOptions?>();
            requests.Add(string.Join("\n--\n", call.Arg<IEnumerable<ChatMessage>>().Select(message => $"{message.Role}: {message.Text}")) +
                $"\n|{options?.MaxOutputTokens}|{options?.ResponseFormat?.GetType().Name}");
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, reply));
        });
        var facts = Substitute.For<IFactRepository>();
        facts.FindLatestObjectAsync(default!, default!, default!, default).ReturnsForAnyArgs((string?)null);
        facts.FindMentioningAsync(default!, default!, default, default).ReturnsForAnyArgs([]);
        facts.SearchByVectorAsync(default!, default(ValidTimeMode), default, default, default, default).ReturnsForAnyArgs([]);
        var preferences = Substitute.For<IPreferenceRepository>();
        preferences.FindMentioningAsync(default!, default!, default, default).ReturnsForAnyArgs([]);
        preferences.SearchByVectorAsync(default!, default, default, default, default).ReturnsForAnyArgs([]);
        var entities = Substitute.For<IEntityRepository>();
        entities.FindLiveByNameAsync(default!, default, default!, default).ReturnsForAnyArgs((Entity?)null);
        entities.FindLiveBySeenNameAsync(default!, default!, default, default).ReturnsForAnyArgs([]);
        entities.SearchByVectorAsync(default!, default, default, default, default).ReturnsForAnyArgs([(shownEntity ?? AnaRuiz, 0.9)]);
        var relationships = Substitute.For<IRelationshipRepository>();
        relationships.GetLiveAroundAsync(default!, default!, default, default, default, default).ReturnsForAnyArgs([]);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new float[4]);
        using var services = new ServiceCollection().AddSingleton(facts).AddSingleton(preferences).AddSingleton(entities)
            .AddSingleton(relationships).AddSingleton(embeddings).AddSingleton(Substitute.For<IMessageRepository>()).BuildServiceProvider();
        var writer = new LlmMemoryWriter(chat, Options.Create(new LlmExtractionOptions
        {
            UseMemoryWriter = true, MemoryWriterEventIdentities = eventIdentities, MemoryWriterUnresolvedMentions = unresolved,
        }), services, NullLogger<LlmMemoryWriter>.Instance);
        var result = await writer.WriteAsync(new(ExtractionWindow.ForTargets([Turn(text)]), scope));
        await entities.DidNotReceiveWithAnyArgs().FindFittingAsync(default!, default!, default, default, default!, default, default);
        return (result, requests);
    }

    [Fact]
    public async Task Off_the_writer_makes_its_one_call_and_lists_nothing()
    {
        var (result, requests) = await Write(unresolved: false, Owned);

        requests.Should().ContainSingle();
        result.ListedMentions.Should().BeNull("off, nothing is listed and nothing downstream reads anything");
    }

    [Fact]
    public async Task On_the_writer_sends_the_same_request_writes_the_same_items_and_lists_the_turn_s_names()
    {
        var (off, offRequests) = await Write(unresolved: false, Owned);
        var (on, onRequests) = await Write(unresolved: true, Owned);

        onRequests.Should().Equal(offRequests, "the option makes no model call and changes no request");
        on.Facts.Should().BeEquivalentTo(off.Facts);
        on.Entities.Should().BeEquivalentTo(off.Entities);
        on.Relationships.Should().BeEquivalentTo(off.Relationships);
        on.ListedMentions!.Select(item => item.Said).Should().Equal("Lunch", "Ana");
    }

    [Theory]
    [InlineData(false, true)]   // a write shared with everyone
    [InlineData(true, false)]   // the default writer, outside event-identity mode
    public async Task The_option_applies_only_to_an_owned_write_in_event_identity_mode(bool owned, bool eventIdentities)
    {
        var (result, requests) = await Write(unresolved: true, owned ? Owned : SharedScopes.SharedOnly, eventIdentities);

        requests.Should().ContainSingle();
        result.ListedMentions.Should().BeNull();
    }

    // ---- The rule (section 4) ----

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    }

    private readonly IEntityRepository _entities = Substitute.For<IEntityRepository>();
    private readonly IIdentityDecisionRepository _store = Substitute.For<IIdentityDecisionRepository>();
    private readonly IIdentityCandidateProvider _candidates = Substitute.For<IIdentityCandidateProvider>();
    private readonly Dictionary<string, Entity[]> _fits = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Entity[]> _fitsByPointer = new(StringComparer.Ordinal);
    private readonly List<string> _fitted = [];

    public UnresolvedMentionTests()
    {
        _store.IsEnabled.Returns(true);
        _store.SupportsAtomicIngestion.Returns(true);
        _store.SupportsUnresolvedMentions.Returns(true);
        _candidates.Capabilities.Returns(new IdentityCandidateCapabilities { BoundedReads = true, CalendarValueLookup = true, VerifiedKeyLookup = true });
        _candidates.FindExactCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<CancellationToken>())
            .Returns(new IdentityCandidateSet { ExactIdentityLookupComplete = true });
        _candidates.FindApproximateCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<float[]?>(), Arg.Any<CancellationToken>())
            .Returns(new IdentityCandidateSet { ExactIdentityLookupComplete = true });
        _entities.FindFittingAsync(default!, default!, default, default, default!, default, default).ReturnsForAnyArgs(call =>
        {
            var said = call.ArgAt<string>(0);
            var pointer = call.ArgAt<string?>(3);
            _fitted.Add(said);
            return (IReadOnlyList<Entity>)(pointer is not null && _fitsByPointer.TryGetValue(pointer, out var pointed) ? pointed
                : _fits.GetValueOrDefault(said) ?? []);
        });
    }

    private IdentityIngestion Identity(bool wholeRecord = false)
    {
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<float>());
        embeddings.EmbedEntityAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<float>());
        var ids = Substitute.For<IIdGenerator>();
        ids.GenerateId().Returns(_ => Guid.NewGuid().ToString("N"));
        return new IdentityIngestion(IdentityConfiguration.Capture(new() { Enabled = true, MaxAdjudicationsPerIngestion = 0, WholeRecord = new() { Enabled = wholeRecord } }), new FixedClock(),
            _candidates, _store, embeddings, ids, entities: _entities);
    }

    private static IdentityDecisionWrite Plan(string name, IdentityDecisionKind status, string? confirmed = null, params string[] pending) => new()
    {
        Decision = new()
        {
            DecisionId = "identity-decision-" + name, ObservationKey = name, Observation = Stored("identity-observation-" + name, name),
            Policy = new(), Status = status, ConfirmedEntityId = confirmed, PendingEntityIds = pending,
            CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch,
        },
    };

    private static IdentityIngestion.RefusedReference Refused(string quote, string pointer, string code = "gated_different", string type = "PERSON") =>
        new(new ExtractedEntity { Name = quote, Type = type, Confidence = 1, Reference = new() { EntityId = pointer, Quote = quote, Implied = true, Gated = true } }, code);

    private static ListedMention Listed(string text, string said, string? type = null)
    {
        var at = text.IndexOf(said, StringComparison.Ordinal);
        return new() { Said = said, QuoteStart = at, QuoteEnd = at + said.Length, Type = type };
    }

    private Task<IReadOnlyList<UnresolvedMention>> Records(string text, IReadOnlyList<IdentityIngestion.RefusedReference>? refused = null,
        IReadOnlyList<ListedMention>? listed = null, IReadOnlyList<IdentityDecisionWrite>? plans = null, MemoryScope? scope = null,
        IReadOnlySet<string>? references = null) =>
        Identity().UnresolvedAsync(refused ?? [], listed ?? [], plans ?? [], references ?? new HashSet<string>(), Turn(text), scope ?? Owned, default);

    [Fact]
    public async Task Every_offered_mention_has_a_counted_outcome_without_recording_its_words()
    {
        const string text = "Ana met Dana and Robin.";
        _fits["Ana"] = [AnaRuiz];
        using var span = new Activity("memory.extract.resolution").Start();
        var records = await Records(text, listed: [Listed(text, "Ana"), Listed(text, "Ana"),
            Listed(text, "Dana"), Listed(text, "Robin"), Listed(text, "missing")],
            plans: [Plan("Robin", IdentityDecisionKind.New)]);
        records.Should().ContainSingle().Which.Said.Should().Be("Ana");
        span.GetTagItem("identity.unresolved_mention.inputs").Should().Be(5);
        span.GetTagItem("identity.unresolved_mention.duplicate").Should().Be(1);
        span.GetTagItem("identity.unresolved_mention.no_fit").Should().Be(1);
        span.GetTagItem("identity.unresolved_mention.covered").Should().Be(1);
        span.GetTagItem("identity.unresolved_mention.no_span").Should().Be(1);
        span.TagObjects.Should().OnlyContain(entry => entry.Value is int && !entry.Key.Contains("Ana"));
        _fitted.Should().Equal("Ana", "Ana", "Dana");
    }

    [Fact]
    public async Task An_empty_scan_and_a_full_record_page_are_distinguishable()
    {
        using var span = new Activity("memory.extract.resolution").Start();
        (await Records("nothing to report")).Should().BeEmpty();
        span.GetTagItem("identity.unresolved_mention.empty").Should().Be(1);
        var names = Enumerable.Range(0, 10).Select(i => "Person" + (char)('A' + i)).ToArray();
        var text = string.Join(" and ", names);
        foreach (var name in names) _fits[name] = [Stored(name, name)];
        (await Records(text, listed: names.Select(name => Listed(text, name)).ToArray())).Should().HaveCount(8);
        span.GetTagItem("identity.unresolved_mention.inputs").Should().Be(10);
        span.GetTagItem("identity.unresolved_mention.capped").Should().Be(2);
    }

    [Fact]
    public async Task A_reference_identity_refused_is_recorded_with_its_pointer_and_its_code()
    {
        const string text = "Lunch with Ana today.";
        _fitsByPointer["ana"] = [AnaRuiz, AnaOrtega];

        var record = (await Records(text, refused: [Refused("Ana", "ana")])).Should().ContainSingle().Subject;

        record.Should().BeEquivalentTo(new
        {
            OwnerId = Owner, Said = "Ana", SaidCanonical = "ana", SaidType = "PERSON", QuoteStart = 11, QuoteEnd = 14,
            Origin = UnresolvedMention.RefusedOrigin, RefusalCode = "gated_different", PointerId = "ana",
            SourceMessageIds = new[] { "current" }, CandidateIds = new[] { "ana", "ortega" }, SaidAtUtc = (DateTimeOffset?)SaidAt,
        });
        record.Id.Should().Be(IdentityIngestion.UnresolvedId(Owner, "current", "ana")).And.StartWith("unresolved-mention-");
    }

    [Theory]
    [InlineData(IdentityDecisionKind.Pending)]
    [InlineData(IdentityDecisionKind.Confirmed)]
    [InlineData(IdentityDecisionKind.New)]
    public async Task An_Ana_the_turn_decided_in_any_status_leaves_no_record(IdentityDecisionKind status)
    {
        const string text = "Lunch with Ana today.";
        _fits["Ana"] = [AnaRuiz];
        var plan = Plan("Ana", status, status == IdentityDecisionKind.Confirmed ? "ana" : null,
            status == IdentityDecisionKind.Pending ? ["ana"] : []);

        (await Records(text, listed: [Listed(text, "Ana")], plans: [plan])).Should().BeEmpty("a decision of the turn covers it");
        _fitted.Should().BeEmpty("a covered mention is not looked up");
    }

    [Theory]
    [InlineData("Ana Ruiz brought bread; Ana Ortega called.", "Ana Ruiz", "Ana")]
    [InlineData("Ana Ruiz Ortega called.", "Ana Ruiz", "Ruiz Ortega")]
    [InlineData("Ana Ruiz brought bread; Ana Ruiz Ortega called.", "Ana Ruiz", "Ruiz Ortega")]
    [InlineData("Ana Ortega called.", "Ana Ruiz", "Ana Ortega")]
    public async Task Shared_words_still_cover_a_short_form_an_overlap_or_an_unanchored_decision(string text, string name, string said)
    {
        _fits[said] = [AnaOrtega];
        var start = text.LastIndexOf(said, StringComparison.Ordinal);
        var listed = new ListedMention { Said = said, QuoteStart = start, QuoteEnd = start + said.Length };

        (await Records(text, listed: [listed], plans: [Plan(name, IdentityDecisionKind.New)])).Should().BeEmpty();
        _fitted.Should().BeEmpty();
    }

    [Fact]
    public async Task An_exact_alias_still_covers_a_separately_said_name()
    {
        const string text = "Ana Ruiz brought bread; Ana Ortega called.";
        _fits["Ana Ortega"] = [AnaOrtega];
        var plan = Plan("Ana Ruiz", IdentityDecisionKind.New);
        plan = plan with { Decision = plan.Decision with { Observation = plan.Decision.Observation with { Aliases = ["Ana Ortega"] } } };

        (await Records(text, listed: [Listed(text, "Ana Ortega")], plans: [plan])).Should().BeEmpty();
        _fitted.Should().BeEmpty();
    }

    [Fact]
    public async Task A_reference_to_an_entity_the_turn_kept_is_covered()
    {
        const string text = "Lunch with Ana today.";
        _fitsByPointer["ana"] = [AnaRuiz];

        (await Records(text, refused: [Refused("Ana", "ana")], references: new HashSet<string> { "ana" })).Should().BeEmpty();
        (await Records(text, refused: [Refused("Ana", "ana")], plans: [Plan("Ruiz family", IdentityDecisionKind.Pending, null, "ana")]))
            .Should().BeEmpty("a pending decision already holds its candidates");
    }

    [Fact]
    public async Task A_name_that_fits_nothing_stored_records_nothing()
    {
        const string text = "Marta came over.";

        (await Records(text, listed: [Listed(text, "Marta")])).Should().BeEmpty("a first naming records nothing");
        _fitted.Should().Equal("Marta");
    }

    [Fact]
    public async Task The_same_name_twice_is_one_record_and_ten_names_are_eight()
    {
        const string twice = "Ana called, then Ana wrote.";
        _fits["Ana"] = [AnaRuiz];
        var second = twice.LastIndexOf("Ana", StringComparison.Ordinal);
        (await Records(twice, listed: [Listed(twice, "Ana"), new() { Said = "Ana", QuoteStart = second, QuoteEnd = second + 3 }]))
            .Should().ContainSingle().Which.QuoteStart.Should().Be(0);

        string[] names = ["Alba", "Bea", "Carla", "Dora", "Elena", "Flor", "Gema", "Hilda", "Inés", "Julia"];
        var ten = string.Join(", ", names) + " came.";
        foreach (var name in names) _fits[name] = [Stored(name.ToLowerInvariant(), name + " Vidal")];
        var records = await Records(ten, listed: [.. names.Reverse().Select(name => Listed(ten, name))]);
        records.Select(record => record.Said).Should().Equal(names.Take(8), "at most eight a turn, in quote order");
    }

    [Fact]
    public async Task Words_that_do_not_fit_are_trimmed_away()
    {
        const string text = "Yesterday Ana called.";
        _fits["Yesterday Ana"] = [AnaRuiz];
        _fits["Ana"] = [AnaRuiz, AnaOrtega];

        var record = (await Records(text, listed: [Listed(text, "Yesterday Ana")])).Should().ContainSingle().Subject;

        record.Said.Should().Be("Ana");
        (record.QuoteStart, record.QuoteEnd).Should().Be((10, 13));
        record.CandidateIds.Should().Equal("ana", "ortega");
        _fitted.Should().Equal("Yesterday Ana", "Ana");
    }

    [Fact]
    public async Task The_owner_a_bare_role_and_a_write_that_is_not_owned_are_never_recorded()
    {
        const string text = "Then my sister said I should call Ana.";
        _fitsByPointer["ana"] = [AnaRuiz];
        _fits["Ana"] = [AnaRuiz];

        (await Records(text, refused: [Refused("my sister", "ana"), Refused("I", "ana")])).Should().BeEmpty(
            "\"my sister\" holds no proper word and is no candidate's name; the owner is never a record");
        (await Records(text, listed: [Listed(text, "Ana")], scope: SharedScopes.SharedOnly)).Should().BeEmpty("records are owned only");
    }

    [Fact]
    public async Task A_refused_reference_wins_its_words_its_pointer_stays_first_and_the_candidates_merge()
    {
        const string text = "Lunch with Ana today.";
        var third = Stored("third", "Ana Belén");
        _fitsByPointer["ana"] = [AnaRuiz, AnaOrtega];
        _fits["Ana"] = [AnaOrtega, third, AnaRuiz];

        var first = await Records(text, refused: [Refused("Ana", "ana")], listed: [Listed(text, "Ana")]);
        var again = await Records(text, refused: [Refused("Ana", "ana")], listed: [Listed(text, "Ana")]);

        var record = first.Should().ContainSingle().Subject;
        record.Origin.Should().Be(UnresolvedMention.RefusedOrigin);
        record.CandidateIds.Should().Equal("ana", "ortega", "third");
        again.Single().Id.Should().Be(record.Id, "the id follows the owner, the message and the words");
        IdentityIngestion.UnresolvedId("other", "current", "ana").Should().NotBe(record.Id);
    }

    [Fact]
    public async Task Saving_links_each_record_to_the_turn_s_facts_that_name_its_words()
    {
        const string text = "Lunch with Ana today.";
        _fits["Ana"] = [AnaRuiz];
        var records = await Records(text, listed: [Listed(text, "Ana")]);
        Fact Written(string id, string subject, string @object, string message) => new()
        {
            FactId = id, Subject = subject, Predicate = "had lunch with", Object = @object, Confidence = 1, OwnerId = Owner,
            SourceMessageIds = [message], CreatedAtUtc = DateTimeOffset.UnixEpoch,
        };
        var persisted = new FactPersistenceResult
        {
            BySourceKey = new Dictionary<string, Fact>(), CreatedIds = new HashSet<string>(), Count = 3, Replacements = FactReplacementResult.Empty,
            WrittenFacts = [Written("f1", "user", "Ana", "current"), Written("f2", "user", "Ana Ruiz", "current"), Written("f3", "ana", "paella", "older")],
        };
        IReadOnlyList<UnresolvedMention>? saved = null;
        _store.SaveUnresolvedMentionsAsync(Arg.Do<IReadOnlyList<UnresolvedMention>>(list => saved = list), Owner, Arg.Any<CancellationToken>()).Returns(1);

        await Identity().SaveUnresolvedAsync(records, persisted, Owner, default);

        saved.Should().ContainSingle().Which.FactIds.Should().Equal("f1");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_records_are_saved_with_the_whole_record_flag_only_when_the_option_is_on(bool wholeRecord)
    {
        const string text = "Lunch with Ana today.";
        _fits["Ana"] = [AnaRuiz];
        var records = await Records(text, listed: [Listed(text, "Ana")]);
        var persisted = new FactPersistenceResult
        {
            BySourceKey = new Dictionary<string, Fact>(), CreatedIds = new HashSet<string>(), Count = 0, Replacements = FactReplacementResult.Empty,
            WrittenFacts = [],
        };
        bool? asked = null;
        _store.SaveUnresolvedMentionsAsync(Arg.Any<IReadOnlyList<UnresolvedMention>>(), Owner, Arg.Any<CancellationToken>(), Arg.Do<bool>(flag => asked = flag)).Returns(1);

        await Identity(wholeRecord).SaveUnresolvedAsync(records, persisted, Owner, default);

        asked.Should().Be(wholeRecord);
    }

    // ---- On against off (section 8.7): identical decisions; the records are all that is added ----

    [Fact]
    public async Task A_separately_said_namesake_survives_the_writer_and_links_to_its_fact()
    {
        const string text = "Ana Ruiz brought bread; Ana Ortega called me.";
        const string reply = """
            {"ops":[
              {"op":"add","kind":"entity","text":"Ana Ruiz (PERSON)","quote":"Ana Ruiz brought bread"},
              {"op":"add","kind":"fact","text":"Ana Ortega | called | user","quote":"Ana Ortega called me"}
            ]}
            """;
        var (input, requests) = await Write(unresolved: true, Owned, reply: reply, text: text, shownEntity: AnaOrtega);
        requests.Should().ContainSingle();
        input.Entities.Should().ContainSingle().Which.Name.Should().Be("Ana Ruiz");
        input.ListedMentions!.Select(item => item.Said).Should().Equal("Ana Ruiz", "Ana Ortega");

        _fits["Ana Ortega"] = [AnaOrtega];
        var identity = Identity();
        var stage = new ExtractionStage([], [], [], [], [], Substitute.For<IEntityResolver>(), Options.Create(new ExtractionOptions()),
            NullLogger<ExtractionStage>.Instance, identity: identity);
        var extraction = await stage.ProcessUnifiedAsync([Turn(text)], input, ExtractionTypes.All, Owned);
        extraction.IdentityPlans.Should().ContainSingle().Which.Decision.Observation.Name.Should().Be("Ana Ruiz");
        var mention = extraction.UnresolvedMentions.Should().ContainSingle().Subject;
        mention.Said.Should().Be("Ana Ortega");
        text[mention.QuoteStart..mention.QuoteEnd].Should().Be(mention.Said);
        mention.CandidateIds.Should().Equal("ortega");

        var fact = extraction.FilteredFacts.Should().ContainSingle().Subject;
        var persisted = new FactPersistenceResult
        {
            BySourceKey = new Dictionary<string, Fact>(), CreatedIds = new HashSet<string>(), Count = 1, Replacements = FactReplacementResult.Empty,
            WrittenFacts =
            [
                new Fact
                {
                    FactId = "called", Subject = fact.Subject, Predicate = fact.Predicate, Object = fact.Object, Confidence = fact.Confidence,
                    OwnerId = Owner, SourceMessageIds = ["current"], CreatedAtUtc = SaidAt,
                },
            ],
        };
        IReadOnlyList<UnresolvedMention>? saved = null;
        _store.SaveUnresolvedMentionsAsync(Arg.Do<IReadOnlyList<UnresolvedMention>>(list => saved = list), Owner, Arg.Any<CancellationToken>()).Returns(1);

        await identity.SaveUnresolvedAsync(extraction.UnresolvedMentions, persisted, Owner, default);

        saved.Should().ContainSingle().Which.FactIds.Should().Equal("called");
    }

    [Fact]
    public async Task On_and_off_plan_the_same_decisions_and_only_on_has_records()
    {
        const string text = "Bruno and Ana had lunch today.";
        _fits["Ana"] = [AnaRuiz];
        var input = new UnifiedExtractionResult
        {
            Entities = [new ExtractedEntity { Name = "Bruno", Type = "PERSON", Confidence = 1 }],
            Facts = [new ExtractedFact { Subject = "Bruno", Predicate = "had lunch with", Object = "Ana", Confidence = 1 }],
        };
        async Task<ExtractionStageResult> Stage(IReadOnlyList<ListedMention>? listed) =>
            await new ExtractionStage([], [], [], [], [], Substitute.For<IEntityResolver>(), Options.Create(new ExtractionOptions()),
                    NullLogger<ExtractionStage>.Instance, identity: Identity())
                .ProcessUnifiedAsync([Turn(text)], input with { ListedMentions = listed }, ExtractionTypes.All, Owned);

        var off = await Stage(null);
        _store.ReceivedCalls().Should().NotContain(call => call.GetMethodInfo().Name.Contains("UnresolvedMentions"),
            "off, the backend is not even asked whether it keeps records");
        _fitted.Should().BeEmpty();
        var on = await Stage([Listed(text, "Bruno"), Listed(text, "Ana")]);

        on.IdentityPlans.Select(plan => plan.Decision).Should().BeEquivalentTo(off.IdentityPlans.Select(plan => plan.Decision),
            options => options.Excluding(decision => decision.CreatedAtUtc).Excluding(decision => decision.UpdatedAtUtc));
        on.ResolvedEntityMap.Keys.Should().BeEquivalentTo(off.ResolvedEntityMap.Keys);
        on.FilteredFacts.Should().BeEquivalentTo(off.FilteredFacts);
        off.UnresolvedMentions.Should().BeEmpty();
        on.UnresolvedMentions.Should().ContainSingle().Which.Said.Should().Be("Ana", "Bruno is the turn's own decision");
    }
}
