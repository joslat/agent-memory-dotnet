using System.Text.Json;
using System.Text.Json.Serialization;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Resolution;
using AgentMemory.Extraction.Llm;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// TRACE-2a: the opt-in identity trace sink. With no sink the decisions are what they were; with one, each write-time decision
/// (Identify, Link, File, Store) leaves one record of ids and codes, and no record holds a name or any text.
/// </summary>
public sealed class IdentityTraceTests
{
    private const string Owner = "bruna";
    private const string MentionText = "Silver Comet";
    private const string StoredId = "thing-a";

    private sealed class Sink : IIdentityTraceSink
    {
        public List<IdentityTraceRecord> Records { get; } = [];
        public void Record(IdentityTraceRecord record) { lock (Records) Records.Add(record); }
    }

    private sealed class ThrowingSink : IIdentityTraceSink
    {
        public void Record(IdentityTraceRecord record) => throw new InvalidOperationException("sink failed");
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    private static string Serialized(IEnumerable<IdentityTraceRecord> records) => JsonSerializer.Serialize(records, Json);

    // ── Identify and File ─────────────────────────────────────────────────────

    private static IdentityIngestion Ingestion(IIdentityTraceSink? sink)
    {
        var provider = Substitute.For<IIdentityCandidateProvider>();
        provider.Capabilities.Returns(new IdentityCandidateCapabilities { BoundedReads = true, CalendarValueLookup = true, VerifiedKeyLookup = true });
        var stored = new IdentityCandidate
        {
            Entity = new() { EntityId = StoredId, Name = MentionText, Type = "OBJECT", OwnerId = Owner, Confidence = 1,
                SourceMessageIds = ["prior"], CreatedAtUtc = DateTimeOffset.UnixEpoch },
            Signals = new() { FuzzySimilarity = 0.9 },
        };
        provider.FindExactCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<CancellationToken>())
            .Returns(new IdentityCandidateSet { ExactIdentityLookupComplete = true, Candidates = [stored] });
        provider.FindApproximateCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<float[]?>(), Arg.Any<CancellationToken>())
            .Returns(new IdentityCandidateSet { ExactIdentityLookupComplete = true, Candidates = [] });
        var store = Substitute.For<IIdentityDecisionRepository>();
        store.IsEnabled.Returns(true); store.SupportsAtomicIngestion.Returns(true);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedEntityAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<float>());
        var ids = Substitute.For<IIdGenerator>(); ids.GenerateId().Returns("temporary");
        var options = new IdentityResolutionOptions { Enabled = true, MaxCandidates = 4, MaxAdjudicationsPerIngestion = 0 };
        options.Policies["OBJECT"] = new() { JoinSoleExactNameCandidate = true };
        return new IdentityIngestion(IdentityConfiguration.Capture(options), new FixedClock(), provider, store, embeddings, ids, trace: sink);
    }

    private static Task<IdentityDecisionWrite> Plan(IdentityIngestion ingestion) =>
        ingestion.PlanAsync(new() { Name = MentionText, Type = "OBJECT", Confidence = 1 },
            new() { Targets = [new() { MessageId = "current", Content = "We drove the Silver Comet down to the coast again.", Role = "user",
                SessionId = "s", ConversationId = "c", TimestampUtc = DateTimeOffset.UnixEpoch }] },
            MemoryScope.For(Owner, false), default);

    [Fact]
    public async Task With_no_sink_the_plan_is_the_same_as_with_one()
    {
        var without = await Plan(Ingestion(null));
        var sink = new Sink();
        var with = await Plan(Ingestion(sink));

        with.Decision.Status.Should().Be(without.Decision.Status).And.Be(IdentityDecisionKind.Confirmed);
        with.Decision.ConfirmedEntityId.Should().Be(without.Decision.ConfirmedEntityId);
        with.Decision.ObservationKey.Should().Be(without.Decision.ObservationKey);
        with.Decision.Diagnostics.Should().Equal(without.Decision.Diagnostics);
        with.ExpectedCandidates.Select(c => c.Entity.EntityId).Should().Equal(without.ExpectedCandidates.Select(c => c.Entity.EntityId));
        sink.Records.Should().ContainSingle();
    }

    [Fact]
    public async Task Identify_records_the_decision_with_its_candidates_scores_and_codes()
    {
        var sink = new Sink();
        var plan = await Plan(Ingestion(sink));

        var record = sink.Records.Should().ContainSingle().Subject;
        record.Stage.Should().Be(IdentityTraceStage.Identify);
        record.OwnerId.Should().Be(Owner);
        record.SourceId.Should().Be("current");
        record.MentionKey.Should().Be(plan.Decision.ObservationKey);
        record.Decision.Should().Be("confirmed");
        record.ChosenEntityId.Should().Be(StoredId);
        record.ReasonCodes.Should().Equal(plan.Decision.Diagnostics);
        var candidate = record.Candidates.Should().ContainSingle().Subject;
        candidate.EntityId.Should().Be(StoredId);
        candidate.Rank.Should().Be(1);
        candidate.Score.Should().Be(0.9);
        candidate.Reason.Should().Contain("fuzzy");
        record.OutputIds.Should().Contain(plan.Decision.DecisionId);
    }

    [Fact]
    public async Task No_record_carries_the_mention_text()
    {
        var sink = new Sink();
        var ingestion = Ingestion(sink);
        var plan = await Plan(ingestion);
        var fact = new Fact { FactId = "f1", Subject = MentionText, Predicate = "is", Object = "fast", Confidence = 1, OwnerId = Owner,
            SourceMessageIds = ["current"], CreatedAtUtc = DateTimeOffset.UnixEpoch };
        await ingestion.BindFactsAsync([plan], Persisted(fact), Owner);

        sink.Records.Should().HaveCountGreaterThan(1);
        Serialized(sink.Records).Should().NotContain(MentionText).And.NotContain("Comet").And.NotContain("fast");
    }

    private static FactPersistenceResult Persisted(params Fact[] facts) => new()
    {
        BySourceKey = new Dictionary<string, Fact>(), WrittenFacts = facts, CreatedIds = new HashSet<string>(), Count = facts.Length,
        Replacements = FactReplacementResult.Empty,
    };

    [Fact]
    public async Task File_records_a_binding_with_its_role_and_a_mention_left_unbound_with_the_reason()
    {
        var sink = new Sink();
        var ingestion = Ingestion(sink);
        var plan = await Plan(ingestion);
        var bound = new Fact { FactId = "f1", Subject = MentionText, Predicate = "is", Object = "fast", Confidence = 1, OwnerId = Owner,
            SourceMessageIds = ["current"], CreatedAtUtc = DateTimeOffset.UnixEpoch };
        await ingestion.BindFactsAsync([plan], Persisted(bound), Owner);
        await ingestion.BindFactsAsync([plan], Persisted(), Owner);

        var files = sink.Records.Where(r => r.Stage == IdentityTraceStage.File).ToList();
        files.Should().HaveCount(2);
        files[0].Decision.Should().Be("bound");
        files[0].InputIds.Should().Equal("f1");
        files[0].OutputIds.Should().Equal(StoredId);
        files[0].ReasonCodes.Should().Equal("role_subject");
        files[1].Decision.Should().Be("unbound");
        files[1].ReasonCodes.Should().Equal("no_fact_names_mention");
    }

    [Fact]
    public async Task A_sink_that_throws_never_changes_the_decision()
    {
        var plan = await Plan(Ingestion(new ThrowingSink()));
        plan.Decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
    }

    // ── Link: the held-record pass ────────────────────────────────────────────

    [Fact]
    public async Task The_held_record_pass_records_a_link_and_its_bindings_and_a_kept_record()
    {
        var decisions = Substitute.For<IIdentityDecisionRepository>();
        var entities = Substitute.For<IEntityRepository>();
        var facts = Substitute.For<IFactRepository>();
        var decider = Substitute.For<IHeldRecordDecider>();
        decisions.SupportsHeldRecordPass.Returns(true);
        string[] texts = ["Ana is my sister.", "Ana lives near the river.", "Ana called me.", "Ana, my colleague, joined.", "Ana wrote."];
        decisions.ListOwnerMessagesAsync(Owner, Arg.Any<CancellationToken>()).Returns(texts
            .Select((t, i) => new OwnerMessageText($"m{i + 1}", "owner-s1", t, new DateTimeOffset(2026, 1, 1, 10, i, 0, TimeSpan.Zero))).ToList());
        decisions.GetAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns((IdentityDecision?)null);
        IdentityDecision? saved = null;
        decisions.SaveAsync(Arg.Any<IdentityDecisionWrite>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
            saved = call.ArgAt<IdentityDecisionWrite>(0).Decision with { Version = 1 });
        decisions.ReviewAsync(Arg.Any<IdentityReviewRequest>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var decision = saved! with { Status = IdentityDecisionKind.Confirmed, ConfirmedEntityId = "ana-a", PendingEntityIds = [], Version = 2 };
            return new IdentityReviewResult { CurrentDecision = decision, AppliedRevision = decision, AlreadyApplied = false };
        });
        foreach (var id in new[] { "ana-a", "ana-b" })
            entities.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(new Entity
            { EntityId = id, Name = "Ana", Type = "PERSON", OwnerId = Owner, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
        decisions.GetEntityEvidenceMessageIdsAsync(Arg.Any<IReadOnlyCollection<string>>(), Owner, Arg.Any<CancellationToken>())
            .Returns((IReadOnlyDictionary<string, IReadOnlyList<string>>)new Dictionary<string, IReadOnlyList<string>>
            { ["ana-a"] = ["m1", "m2"], ["ana-b"] = ["m4"] });
        facts.GetByIdAsync("f1", Arg.Any<CancellationToken>()).Returns(new Fact { FactId = "f1", Subject = "Ana", Predicate = "wrote", Object = "x",
            Confidence = 1, OwnerId = Owner, SourceMessageIds = ["m5"], CreatedAtUtc = DateTimeOffset.UnixEpoch });
        decider.DecideAsync(Arg.Any<HeldRecordCase>(), Arg.Any<CancellationToken>())
            .Returns(new HeldRecordDecision("ana-a", HeldRecordOutcomes.Pick, 1.0, "the sister Ana from the first message"));
        UnresolvedMention Rec(string id, string[] facts2) => new()
        {
            Id = id, OwnerId = Owner, Said = "Ana", SaidCanonical = "ana", SaidType = "PERSON", Origin = "scan",
            SourceMessageIds = ["m5"], CandidateIds = ["ana-a", "ana-b"], FactIds = facts2, CreatedAtUtc = DateTimeOffset.UnixEpoch,
        };
        decisions.ListSessionUnresolvedMentionsAsync(Owner, "owner-s1", Arg.Any<CancellationToken>()).Returns([Rec("rec-1", ["f1"])]);
        var sink = new Sink();
        var held = new HeldRecordPassOptions { Enabled = true };
        var pass = new HeldRecordPass(IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true, HeldRecordPass = held }),
            decisions, entities, facts, decider, TimeProvider.System, sink);

        var report = await pass.RunAsync(Owner, "owner-s1");

        report.Linked.Should().Be(1);
        var link = sink.Records.Single(r => r.Stage == IdentityTraceStage.Link);
        link.Component.Should().Be("HeldRecordPass");
        link.Decision.Should().Be("joined");
        link.ChosenEntityId.Should().Be("ana-a");
        link.Candidates.Select(c => c.EntityId).Should().Equal("ana-a", "ana-b");
        link.ReasonCodes.Should().Contain(HeldRecordOutcomes.Pick);
        var filed = sink.Records.Single(r => r.Stage == IdentityTraceStage.File);
        filed.Decision.Should().Be("bound");
        filed.InputIds.Should().Equal("f1");
        filed.ReasonCodes.Should().Equal("role_subject");
        Serialized(sink.Records).Should().NotContain("sister").And.NotContain("Ana");

        // The pass's answer does not depend on the sink.
        var bare = new HeldRecordPass(IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true, HeldRecordPass = held }),
            decisions, entities, facts, decider, TimeProvider.System);
        decisions.GetAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns((IdentityDecision?)null);
        (await bare.RunAsync(Owner, "owner-s1")).Should().Be(report);
    }

    [Fact]
    public async Task A_link_that_fails_shows_as_refused_and_the_pass_goes_on_to_the_next_record()
    {
        // WIRING-AUDIT W3's signature in the trace: before f5c2227a a failing link (here its decision save) stopped the session's pass, so every later record
        // went unasked and left no Link record. The trace must show the failure as "refused" on its own record and the next record's
        // decision after it.
        var decisions = Substitute.For<IIdentityDecisionRepository>();
        var entities = Substitute.For<IEntityRepository>();
        var facts = Substitute.For<IFactRepository>();
        var decider = Substitute.For<IHeldRecordDecider>();
        decisions.SupportsHeldRecordPass.Returns(true);
        string[] texts = ["Ana is my sister.", "Ana lives near the river.", "Ana called me.", "Ana, my colleague, joined.", "Ana wrote."];
        decisions.ListOwnerMessagesAsync(Owner, Arg.Any<CancellationToken>()).Returns(texts
            .Select((t, i) => new OwnerMessageText($"m{i + 1}", "owner-s1", t, new DateTimeOffset(2026, 1, 1, 10, i, 0, TimeSpan.Zero))).ToList());
        decisions.GetAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns((IdentityDecision?)null);
        IdentityDecision? saved = null;
        var saves = 0;
        decisions.SaveAsync(Arg.Any<IdentityDecisionWrite>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
            ++saves == 1 ? throw new InvalidOperationException("store down") : saved = call.ArgAt<IdentityDecisionWrite>(0).Decision with { Version = 1 });
        decisions.ReviewAsync(Arg.Any<IdentityReviewRequest>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var decision = saved! with { Status = IdentityDecisionKind.Confirmed, ConfirmedEntityId = "ana-b", PendingEntityIds = [], Version = 2 };
            return new IdentityReviewResult { CurrentDecision = decision, AppliedRevision = decision, AlreadyApplied = false };
        });
        foreach (var id in new[] { "ana-a", "ana-b" })
            entities.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(new Entity
            { EntityId = id, Name = "Ana", Type = "PERSON", OwnerId = Owner, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
        decisions.GetEntityEvidenceMessageIdsAsync(Arg.Any<IReadOnlyCollection<string>>(), Owner, Arg.Any<CancellationToken>())
            .Returns((IReadOnlyDictionary<string, IReadOnlyList<string>>)new Dictionary<string, IReadOnlyList<string>>
            { ["ana-a"] = ["m1", "m2"], ["ana-b"] = ["m4"] });
        foreach (var id in new[] { "f1", "f2" })
            facts.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(new Fact { FactId = id, Subject = "Ana", Predicate = "wrote", Object = "x",
                Confidence = 1, OwnerId = Owner, SourceMessageIds = ["m5"], CreatedAtUtc = DateTimeOffset.UnixEpoch });
        decider.DecideAsync(Arg.Any<HeldRecordCase>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<HeldRecordCase>().Record.Id == "rec-1"
                ? new HeldRecordDecision("ana-a", HeldRecordOutcomes.Pick, 1.0, "first")
                : new HeldRecordDecision("ana-b", HeldRecordOutcomes.Pick, 1.0, "second"));
        UnresolvedMention Rec(string id, string[] facts2) => new()
        {
            Id = id, OwnerId = Owner, Said = "Ana", SaidCanonical = "ana", SaidType = "PERSON", Origin = "scan",
            SourceMessageIds = ["m5"], CandidateIds = ["ana-a", "ana-b"], FactIds = facts2, CreatedAtUtc = DateTimeOffset.UnixEpoch,
        };
        decisions.ListSessionUnresolvedMentionsAsync(Owner, "owner-s1", Arg.Any<CancellationToken>()).Returns([Rec("rec-1", ["f1"]), Rec("rec-2", ["f2"])]);
        var sink = new Sink();
        var pass = new HeldRecordPass(IdentityConfiguration.Capture(new IdentityResolutionOptions
            { Enabled = true, HeldRecordPass = new HeldRecordPassOptions { Enabled = true } }), decisions, entities, facts, decider, TimeProvider.System, sink);

        var report = await pass.RunAsync(Owner, "owner-s1");

        report.Refused.Should().Be(1);
        report.Linked.Should().Be(1);
        var links = sink.Records.Where(r => r.Stage == IdentityTraceStage.Link).ToList();
        links.Select(r => (r.MentionKey, r.Decision)).Should().Equal(("rec-1", "refused"), ("rec-2", "joined"));
        links[0].ChosenEntityId.Should().BeNull();
        links[0].OutputIds.Should().BeEmpty();
        links[0].ReasonCodes.Should().Contain("answer_refused");
        links[1].ChosenEntityId.Should().Be("ana-b");
    }

    // ── Link: the copy join ───────────────────────────────────────────────────

    [Fact]
    public async Task The_copy_join_records_each_copy_it_joined_or_kept()
    {
        var decisions = Substitute.For<IIdentityDecisionRepository>();
        var entities = Substitute.For<IEntityRepository>();
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        decisions.SupportsHeldRecordPass.Returns(true);
        var when = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
        var live = new List<LiveIdentity>
        {
            new("ana-lopez", "PERSON", "Ana Lopez", [], when, ["m1"], []),
            new("ana", "PERSON", "Ana", [], when.AddMinutes(1), ["m4"], []),
            new("marta", "PERSON", "Marta", [], when.AddMinutes(2), ["m2"], []),
        };
        decisions.ListLiveIdentitiesAsync(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<LiveIdentity>)live);
        entities.MergeEntitiesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>()).Returns(true);
        entities.InvalidateAsync(Arg.Any<string>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>()).Returns(true);
        entities.GetByIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new Entity
        { EntityId = "ana-lopez", Name = "Ana Lopez", Type = "PERSON", OwnerId = Owner, Confidence = 1, CreatedAtUtc = when });
        embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([0.5f]);
        var sink = new Sink();
        var pass = new CopyJoinPass(IdentityConfiguration.Capture(new IdentityResolutionOptions
            { Enabled = true, CopyJoinPass = new CopyJoinPassOptions { Enabled = true } }, true, contextRootedLookup: false),
            decisions, entities, embeddings, sink);

        var report = await pass.RunAsync(Owner);

        report.Joined.Should().Be(1);
        sink.Records.Should().HaveCount(2).And.OnlyContain(r => r.Stage == IdentityTraceStage.Link && r.Component == "CopyJoinPass");
        var joined = sink.Records.Single(r => r.Decision == "joined");
        joined.MentionKey.Should().Be("ana");
        joined.ChosenEntityId.Should().Be("ana-lopez");
        joined.Candidates.Select(c => c.EntityId).Should().Equal("ana-lopez");
        var kept = sink.Records.Single(r => r.Decision == "kept");
        kept.MentionKey.Should().Be("marta");
        kept.ReasonCodes.Should().Equal("no_holder");
        Serialized(sink.Records).Should().NotContain("Ana Lopez").And.NotContain("Marta");
    }

    // ── Store: the writer's operations ────────────────────────────────────────

    [Fact]
    public async Task The_writer_records_each_operation_and_each_one_dropped_without_their_text()
    {
        var chat = Substitute.For<IChatClient>();
        var clock = Substitute.For<TimeProvider>();
        var now = new DateTimeOffset(2027, 3, 5, 19, 0, 0, TimeSpan.Zero);
        clock.GetUtcNow().Returns(now);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new float[4]);
        var facts = Substitute.For<IFactRepository>();
        facts.FindLatestObjectAsync(default!, default!, default!, default).ReturnsForAnyArgs((string?)null);
        facts.FindMentioningAsync(default!, default!, default, default).ReturnsForAnyArgs([]);
        facts.SearchByVectorAsync(default!, default(ValidTimeMode), default, default, default, default).ReturnsForAnyArgs([]);
        var preferences = Substitute.For<IPreferenceRepository>();
        preferences.FindMentioningAsync(default!, default!, default, default).ReturnsForAnyArgs([]);
        preferences.SearchByVectorAsync(default!, default, default, default, default).ReturnsForAnyArgs([]);
        var entities = Substitute.For<IEntityRepository>();
        entities.FindLiveByNameAsync(default!, default, default!, default).ReturnsForAnyArgs((Entity?)null);
        entities.SearchByVectorAsync(default!, default, default, default, default).ReturnsForAnyArgs([]);
        var relationships = Substitute.For<IRelationshipRepository>();
        relationships.GetLiveAroundAsync(default!, default!, default, default, default, default).ReturnsForAnyArgs([]);
        chat.GetResponseAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(new ChatResponse(new ChatMessage(ChatRole.Assistant, """
                {"ops":[
                  {"op":"add","kind":"fact","text":"Tom | owns | a red bicycle","quote":"red bicycle"},
                  {"op":"add","kind":"fact","text":"Tom | lives in | Oslo","quote":"words that are not in the message"}
                ]}
                """)));
        var sink = new Sink();
        var services = new ServiceCollection().AddSingleton(facts).AddSingleton(preferences).AddSingleton(entities)
            .AddSingleton(relationships).AddSingleton(embeddings).AddSingleton(clock).AddSingleton(Substitute.For<IMessageRepository>())
            .AddIdentityTrace(sink).BuildServiceProvider();
        var writer = new LlmMemoryWriter(chat, Options.Create(new LlmExtractionOptions { UseMemoryWriter = true }), services,
            NullLogger<LlmMemoryWriter>.Instance);

        await writer.WriteAsync(new(new ExtractionWindow { Targets = [new Message { MessageId = "m", ConversationId = "c", SessionId = "s",
            Role = "user", Content = "Tom has a red bicycle.", TimestampUtc = now }] }, MemoryScope.For("lukas")));

        sink.Records.Should().HaveCount(2).And.OnlyContain(r => r.Stage == IdentityTraceStage.Store && r.SourceId == "m" && r.OwnerId == "lukas");
        sink.Records.Should().ContainSingle(r => r.Decision == "add").Which.ReasonCodes.Should().Contain("kind_fact");
        var skipped = sink.Records.Single(r => r.Decision == "skip");
        skipped.ReasonCodes.Should().Contain("QuoteNotFound");
        Serialized(sink.Records).Should().NotContain("Tom").And.NotContain("bicycle").And.NotContain("Oslo");
    }

    // ── The JSONL sink ────────────────────────────────────────────────────────

    [Fact]
    public async Task The_jsonl_sink_appends_whole_lines_from_many_threads_and_flushes_on_dispose()
    {
        var path = Path.Combine(Path.GetTempPath(), "identity-trace-" + Guid.NewGuid().ToString("N"), "trace.jsonl");
        try
        {
            using (var sink = new JsonlIdentityTraceSink(path))
            {
                await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(() =>
                {
                    for (var i = 0; i < 50; i++)
                        sink.Record(new IdentityTraceRecord { Stage = IdentityTraceStage.Identify, Component = "t", OwnerId = "o" + t,
                            Decision = "new", ReasonCodes = ["a", "b"] });
                })));
            }
            var lines = await File.ReadAllLinesAsync(path);
            lines.Should().HaveCount(400);
            lines.Should().OnlyContain(line => JsonDocument.Parse(line).RootElement.GetProperty("stage").GetString() == "identify");
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }
}
