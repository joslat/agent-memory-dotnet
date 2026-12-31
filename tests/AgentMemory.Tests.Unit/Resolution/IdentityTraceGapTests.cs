using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// TRACE-GAPS: three identity paths that left no record now do, when (and only when) a sink is registered: the keyed close
/// (File / KeyedClosingGuard), the keyed recall filter (Judge / KeyedRecall) and the past-message lane (Select /
/// PastMessageReader). A record holds ids, codes and counts, never text; with no sink the results are the same and nothing is built.
/// </summary>
public sealed class IdentityTraceGapTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);
    private const string Owner = "alice";

    private sealed class Sink : IIdentityTraceSink
    {
        public List<IdentityTraceRecord> Records { get; } = [];
        public void Record(IdentityTraceRecord record) { lock (Records) Records.Add(record); }
    }

    private static readonly string[] Components = ["KeyedClosingGuard", "KeyedRecall", "PastMessageReader"];
    private static readonly string[] Decisions = ["kept_both", "closes", "not_read", "dropped", "kept_all", "picked", "none", "failed"];
    private static readonly string[] Codes =
    [
        "keys_conflict", "same_identity", "keys_agree_or_absent", "subjects_missing", "read_unsupported", "read_failed",
        "no_decision_store", "keyed_apart", "withheld_partly_corrected", "withheld_corrected", "cap", "no_candidates",
        "all_withheld", "nothing_kept", "unreadable_reply", "latency_budget_spent",
    ];

    /// <summary>The data rule: fixed vocabularies, ids that are ids, and no message or fact text anywhere.</summary>
    private static void AssertOnlyIdsAndCodes(IEnumerable<IdentityTraceRecord> records)
    {
        foreach (var record in records)
        {
            Components.Should().Contain(record.Component);
            Decisions.Should().Contain(record.Decision);
            foreach (var code in record.ReasonCodes) Codes.Should().Contain(code);
            foreach (var id in record.InputIds.Concat(record.OutputIds))
                id.Should().MatchRegex("^[A-Za-z0-9_-]+$", "ids are ids, not text");
            record.Candidates.Should().BeEmpty();
        }
    }

    // ---------------------------------------------------------------- keyed close

    private static VerifiedIdentityKey Key(string employee) => new()
    {
        Namespace = "staff", Authority = "directory", SourceId = "staff:" + employee,
        Values = new Dictionary<string, string> { ["employee"] = employee },
    };

    private static SubjectIdentity Who(string entity, params string[] employees) =>
        new(entity, "PERSON", [.. employees.Select(Key)]);

    private static Fact F(string id, string subject = "Emil Strand", string @object = "windmills") => new()
    {
        FactId = id, Subject = subject, Predicate = "maintains", Object = @object, Confidence = 0.9, OwnerId = Owner, CreatedAtUtc = Now,
    };

    private static KeyedClosingGuard Guard(Sink? sink, Func<IReadOnlyDictionary<string, IReadOnlyList<SubjectIdentity>>>? reads,
        Exception? fails = null, bool identityOn = true)
    {
        var options = new IdentityResolutionOptions { Enabled = identityOn };
        options.Policies["PERSON"] = new EntityIdentityPolicy { IdentityProperties = ["employee"] };
        var store = Substitute.For<IIdentityDecisionRepository>();
        store.IsEnabled.Returns(true);
        store.SupportsAtomicIngestion.Returns(true);
        if (fails is not null)
            store.ReadSubjectIdentitiesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException<IReadOnlyDictionary<string, IReadOnlyList<SubjectIdentity>>>(fails));
        else if (reads is not null)
            store.ReadSubjectIdentitiesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
                .Returns(_ => Task.FromResult(reads()));
        var clock = Substitute.For<TimeProvider>();
        clock.GetUtcNow().Returns(Now);
        var candidates = Substitute.For<IIdentityCandidateProvider>();
        candidates.Capabilities.Returns(new IdentityCandidateCapabilities { BoundedReads = true, CalendarValueLookup = true, VerifiedKeyLookup = true });
        var identity = new IdentityIngestion(IdentityConfiguration.Capture(options), clock,
            candidates, store, Substitute.For<IEmbeddingOrchestrator>(), Substitute.For<IIdGenerator>(),
            trace: sink);
        return new KeyedClosingGuard(identity, NullLogger.Instance);
    }

    public static TheoryData<string, string, string, string[]> CloseCases => new()
    {
        { "keys_conflict", "kept_both", "keys_conflict", ["ent-a", "ent-b"] },
        { "same_identity", "closes", "same_identity", ["ent-a"] },
        { "keys_agree_or_absent", "closes", "keys_agree_or_absent", ["ent-a", "ent-b"] },
        { "subjects_missing", "closes", "subjects_missing", [] },
        { "read_unsupported", "not_read", "read_unsupported", [] },
        { "read_failed", "not_read", "read_failed", [] },
        { "no_decision_store", "not_read", "no_decision_store", [] },
    };

    private static KeyedClosingGuard GuardFor(string path, Sink? sink) => path switch
    {
        "keys_conflict" => Guard(sink, () => Reads(Who("ent-a", "A"), Who("ent-b", "B"))),
        "same_identity" => Guard(sink, () => Reads(Who("ent-a", "A"), Who("ent-a", "A"))),
        "keys_agree_or_absent" => Guard(sink, () => Reads(Who("ent-a"), Who("ent-b", "B"))),
        "subjects_missing" => Guard(sink, () => new Dictionary<string, IReadOnlyList<SubjectIdentity>>()),
        "read_unsupported" => Guard(sink, null, new NotSupportedException("no")),
        "read_failed" => Guard(sink, null, new InvalidOperationException("down")),
        _ => Guard(sink, null, identityOn: false),
    };

    private static IReadOnlyDictionary<string, IReadOnlyList<SubjectIdentity>> Reads(SubjectIdentity before, SubjectIdentity now) =>
        new Dictionary<string, IReadOnlyList<SubjectIdentity>> { ["old1"] = [before], ["new1"] = [now] };

    [Theory]
    [MemberData(nameof(CloseCases))]
    public async Task The_keyed_close_leaves_one_file_record_per_call_with_its_exit_code(string path, string decision, string code, string[] entities)
    {
        var sink = new Sink();

        var kept = await GuardFor(path, sink).KeepsBothAsync(F("old1"), F("new1", @object: "beacons"), Owner, CancellationToken.None);

        kept.Should().Be(decision == "kept_both");
        var record = sink.Records.Should().ContainSingle().Subject;
        record.Stage.Should().Be(IdentityTraceStage.File);
        record.Component.Should().Be("KeyedClosingGuard");
        record.Decision.Should().Be(decision);
        record.ReasonCodes.Should().Equal(code);
        record.InputIds.Should().Equal("old1", "new1");
        record.OutputIds.Should().BeEquivalentTo(entities);
        record.OwnerId.Should().Be(Owner);
        record.ElapsedMs.Should().BeGreaterThanOrEqualTo(0);
        record.TimestampUtc.Should().Be(Now);
        AssertOnlyIdsAndCodes(sink.Records);
    }

    [Theory]
    [MemberData(nameof(CloseCases))]
    public async Task Without_a_sink_the_keyed_close_answers_the_same(string path, string decision, string code, string[] entities)
    {
        _ = code; _ = entities;
        var kept = await GuardFor(path, null).KeepsBothAsync(F("old1"), F("new1", @object: "beacons"), Owner, CancellationToken.None);

        kept.Should().Be(decision == "kept_both");
    }

    // ---------------------------------------------------------------- keyed recall and the past-message lane

    private readonly IShortTermMemoryService _chat = Substitute.For<IShortTermMemoryService, IOwnedMessageReader, IOwnerPastMessageSearch>();
    private readonly ILongTermMemoryService _longTerm = Substitute.For<ILongTermMemoryService>();
    private readonly IReasoningMemoryService _reasoning = Substitute.For<IReasoningMemoryService>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly TimeProvider _clock = Substitute.For<TimeProvider>();
    private readonly IIdentityAdjudicator _reader = Substitute.For<IIdentityAdjudicator>();
    private readonly IIdentityDecisionRepository _decisions = Substitute.For<IIdentityDecisionRepository>();
    private Fact[] _pool = [];

    private IOwnerPastMessageSearch Past => (IOwnerPastMessageSearch)_chat;

    public IdentityTraceGapTests()
    {
        _clock.GetUtcNow().Returns(Now);
        _embeddings.EmbedQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new float[8]));
        var owned = (IOwnedMessageReader)_chat;
        owned.GetOwnedRecentAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([]));
        owned.SearchOwnedMessagesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(),
                Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<(Message, double)>>([]));
        _longTerm.SearchEntitiesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Entity>>([]));
        _longTerm.SearchPreferencesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Preference>>([]));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(_pool.Take(call.ArgAt<int>(1)).ToArray()));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<ValidTimeMode>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(_pool.Take(call.ArgAt<int>(2)).ToArray()));
        _reasoning.SearchSimilarTracesAsync(Arg.Any<float[]>(), Arg.Any<bool?>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ReasoningTrace>>([]));
    }

    private Task<MemoryContext> AskAsync(RecallOptions options, IIdentityTraceSink? sink, RecallIdentityHint? asked = null, string question = "What does Emil maintain?")
    {
        var memory = new MemoryOptions();
        memory.Isolation.Mode = MemoryIsolationMode.StrictMultiTenant;
        var identityOptions = new IdentityResolutionOptions { Enabled = true };
        identityOptions.Policies["PERSON"] = new EntityIdentityPolicy { IdentityProperties = ["employee"] };
        var activation = new IdentityActivation(Options.Create(identityOptions), Substitute.For<IServiceScopeFactory>(),
            Substitute.For<IServiceProviderIsService>());
        return new MemoryContextAssembler(_chat, _longTerm, _reasoning, null, _embeddings, _clock,
                Options.Create(memory), NullLogger<MemoryContextAssembler>.Instance,
                new DefaultMemoryIsolationPolicy(Options.Create(memory.Isolation), NullLogger<DefaultMemoryIsolationPolicy>.Instance),
                rankingContext: null, truncationStrategies: null, rerankers: null, projectionFeatures: null, identity: activation,
                lineJudge: _reader, identityDecisions: _decisions, trace: sink)
            .AssembleContextAsync(new RecallRequest
            {
                SessionId = "ask", UserId = Owner, Query = question, Question = question, QueryEmbedding = new float[8],
                Options = options, AskedIdentity = asked,
            }, CancellationToken.None);
    }

    private static RecallOptions Plain => RecallOptions.Default with { MaxFacts = 10, Scope = MemoryScope.For(Owner, false) };

    private void Binds(params (string Fact, SubjectIdentity Who)[] bound) =>
        _decisions.ReadSubjectIdentitiesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<SubjectIdentity>>>(
                bound.Where(b => call.Arg<IReadOnlyList<string>>().Contains(b.Fact))
                    .ToDictionary(b => b.Fact, b => (IReadOnlyList<SubjectIdentity>)[b.Who])));

    private static RecallIdentityHint Asked(string employee) => new() { Keys = [Key(employee)] };

    [Fact]
    public async Task The_keyed_recall_filter_that_removes_facts_leaves_a_dropped_judge_record()
    {
        _pool = [F("a1"), F("b1", @object: "beacons"), F("u1", "Somebody")];
        Binds(("a1", Who("ent-a", "A")), ("b1", Who("ent-b", "B")));
        var sink = new Sink();

        var context = await AskAsync(Plain, sink, Asked("A"));

        context.RelevantFacts.Items.Select(f => f.FactId).Should().NotContain("b1");
        // The filter runs at each stage of one recall that reads facts; every run that removed something says so.
        var record = sink.Records.Where(r => r.Component == "KeyedRecall").Should().NotBeEmpty().And.Subject.First();
        record.Stage.Should().Be(IdentityTraceStage.Judge);
        record.Decision.Should().Be("dropped");
        record.ReasonCodes.Should().Equal("keyed_apart");
        record.InputIds.Should().Equal("a1", "b1", "u1");
        record.OutputIds.Should().Equal("a1", "u1");
        record.OwnerId.Should().Be(Owner);
        record.RecallId.Should().MatchRegex("^[0-9a-f]{32}$");
        AssertOnlyIdsAndCodes(sink.Records.Where(r => r.Component == "KeyedRecall"));
    }

    [Fact]
    public async Task The_keyed_recall_filter_that_removes_nothing_leaves_a_kept_all_record()
    {
        _pool = [F("a1"), F("u1", "Somebody")];
        Binds(("a1", Who("ent-a", "A")));
        var sink = new Sink();

        await AskAsync(Plain, sink, Asked("A"));

        var record = sink.Records.Where(r => r.Component == "KeyedRecall").Should().NotBeEmpty().And.Subject.First();
        record.Decision.Should().Be("kept_all");
        record.InputIds.Should().Equal("a1", "u1");
        record.OutputIds.Should().Equal("a1", "u1");
        record.ReasonCodes.Should().BeEmpty();
    }

    [Fact]
    public async Task Without_an_asked_identity_the_keyed_recall_never_runs_and_leaves_no_record()
    {
        _pool = [F("a1")];
        Binds(("a1", Who("ent-a", "A")));
        var sink = new Sink();

        await AskAsync(Plain, sink);

        sink.Records.Should().NotContain(r => r.Component == "KeyedRecall");
    }

    [Fact]
    public async Task Without_a_sink_the_keyed_recall_returns_the_same_facts()
    {
        _pool = [F("a1"), F("b1", @object: "beacons"), F("u1", "Somebody")];
        Binds(("a1", Who("ent-a", "A")), ("b1", Who("ent-b", "B")));

        var plain = await AskAsync(Plain, null, Asked("A"));
        var traced = await AskAsync(Plain, new Sink(), Asked("A"));

        plain.RelevantFacts.Items.Select(f => f.FactId).Should().Equal(traced.RelevantFacts.Items.Select(f => f.FactId));
        plain.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("a1", "u1");
    }

    private static Message M(int i) => new()
    {
        MessageId = $"m{i}", ConversationId = "c-old", SessionId = "old", Role = "user",
        Content = $"Sandro said thing {i}.", TimestampUtc = new DateTimeOffset(2026, 3, i, 10, 0, 0, TimeSpan.Zero),
    };

    private static RecallOptions PastOn => Plain with { FactSelectionReader = true, FactRerankPool = 6, MaxFacts = 3, PastConversationMessages = 10 };

    private void ClosuresHold(params (Message Message, bool Corrected, bool Partly)[] found) =>
        Past.SearchOwnerPastMessageClosuresAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(),
                Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<(Message, double, bool, bool)>>(
                found.Select((f, i) => (f.Message, 0.9 - i * 0.01, f.Corrected, f.Partly)).ToArray()));

    private void PastHolds(params Message[] found) =>
        Past.SearchOwnerPastMessagesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(),
                Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<(Message, double, bool)>>(found.Select((m, i) => (m, 0.9 - i * 0.01, false)).ToArray()));

    private void ReaderSays(string reply) =>
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>(reply));

    [Fact]
    public async Task The_past_lane_leaves_a_select_record_with_candidates_kept_picks_and_why()
    {
        ClosuresHold((M(1), false, false), (M(2), false, false), (M(3), false, false), (M(4), false, false), (M(5), false, true));
        ReaderSays("""{"use":[1,2,3,4],"other":[]}""");
        var sink = new Sink();

        var context = await AskAsync(PastOn with { PastMessagesWithheldWhenPartlyCorrected = true }, sink);

        context.RelevantMessages.Items.Select(m => m.MessageId).Should().Equal("m1", "m2", "m3");
        var record = sink.Records.Should().ContainSingle(r => r.Component == "PastMessageReader").Subject;
        record.Stage.Should().Be(IdentityTraceStage.Select);
        record.Decision.Should().Be("picked");
        record.InputIds.Should().Equal("m1", "m2", "m3", "m4", "m5");
        record.OutputIds.Should().Equal("m1", "m2", "m3");
        record.ReasonCodes.Should().BeEquivalentTo("withheld_partly_corrected", "cap");
        record.OwnerId.Should().Be(Owner);
        AssertOnlyIdsAndCodes(sink.Records.Where(r => r.Component == "PastMessageReader"));
    }

    [Fact]
    public async Task The_past_lane_with_no_candidates_says_none()
    {
        PastHolds();
        var sink = new Sink();

        await AskAsync(PastOn, sink);

        var record = sink.Records.Should().ContainSingle(r => r.Component == "PastMessageReader").Subject;
        record.Decision.Should().Be("none");
        record.ReasonCodes.Should().Equal("no_candidates");
        record.InputIds.Should().BeEmpty();
        record.OutputIds.Should().BeEmpty();
    }

    [Fact]
    public async Task The_past_lane_whose_reader_keeps_nothing_says_none_with_its_candidates()
    {
        PastHolds(M(1), M(2));
        ReaderSays("""{"use":[],"other":[]}""");
        var sink = new Sink();

        await AskAsync(PastOn, sink);

        var record = sink.Records.Should().ContainSingle(r => r.Component == "PastMessageReader").Subject;
        record.Decision.Should().Be("none");
        record.ReasonCodes.Should().Equal("nothing_kept");
        record.InputIds.Should().Equal("m1", "m2");
        record.OutputIds.Should().BeEmpty();
    }

    [Fact]
    public async Task The_past_lane_whose_reader_call_fails_says_failed()
    {
        PastHolds(M(1), M(2));
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>())
            .Throws(new InvalidOperationException("model down"));
        var sink = new Sink();

        var context = await AskAsync(PastOn, sink);

        context.RelevantMessages.Items.Should().BeEmpty();
        var record = sink.Records.Should().ContainSingle(r => r.Component == "PastMessageReader").Subject;
        record.Decision.Should().Be("failed");
        record.ReasonCodes.Should().Equal("read_failed");
        record.InputIds.Should().Equal("m1", "m2");
        record.OutputIds.Should().BeEmpty();
        AssertOnlyIdsAndCodes(sink.Records.Where(r => r.Component == "PastMessageReader"));
    }

    [Fact]
    public async Task With_the_lane_off_there_is_no_past_message_record()
    {
        PastHolds(M(1));
        ReaderSays("""{"use":[1],"other":[]}""");
        var sink = new Sink();

        await AskAsync(PastOn with { PastConversationMessages = 0 }, sink);

        sink.Records.Should().NotContain(r => r.Component == "PastMessageReader");
    }

    [Fact]
    public async Task Without_a_sink_the_past_lane_returns_the_same_messages()
    {
        ClosuresHold((M(1), false, false), (M(2), false, false), (M(3), false, false), (M(4), false, false), (M(5), false, true));
        ReaderSays("""{"use":[1,2,3,4],"other":[]}""");
        var options = PastOn with { PastMessagesWithheldWhenPartlyCorrected = true };

        var plain = await AskAsync(options, null);
        var traced = await AskAsync(options, new Sink());

        plain.RelevantMessages.Items.Select(m => m.MessageId).Should().Equal(traced.RelevantMessages.Items.Select(m => m.MessageId))
            .And.Equal("m1", "m2", "m3");
    }

    [Fact]
    public async Task No_record_of_the_three_paths_holds_message_text()
    {
        PastHolds(M(1), M(2));
        ReaderSays("""{"use":[1],"other":[]}""");
        _pool = [F("a1"), F("b1", @object: "beacons")];
        Binds(("a1", Who("ent-a", "A")), ("b1", Who("ent-b", "B")));
        var sink = new Sink();

        await AskAsync(PastOn, sink, Asked("A"));
        await GuardFor("keys_conflict", sink).KeepsBothAsync(F("old1"), F("new1"), Owner, CancellationToken.None);

        sink.Records.Select(r => r.Component).Should().Contain(Components);
        AssertOnlyIdsAndCodes(sink.Records.Where(r => Components.Contains(r.Component)));
        var json = System.Text.Json.JsonSerializer.Serialize(sink.Records.Where(r => Components.Contains(r.Component)),
            new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });
        foreach (var text in new[] { "Sandro", "thing", "Emil", "windmills", "beacons", "Strand", "staff:A", "What does" })
            json.Should().NotContainEquivalentOf(text);
    }
}
