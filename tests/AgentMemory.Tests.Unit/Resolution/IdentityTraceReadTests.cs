using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.Core;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// TRACE-2b: the opt-in question-time identity trace. With a sink registered, one assembled recall leaves a Select record for the
/// pool the reader chose from, a Connect record for the relation anchor, Judge records for what a judge dropped, and one final
/// record with the fact ids that reached the context, all sharing one recall id and the question's hash; with no sink (or a
/// sink that throws) every request and the returned context are what they were, and no record holds any text.
/// </summary>
public sealed class IdentityTraceReadTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);
    private const string Owner = "alice";
    private const string Question = "Where does my sister's husband work?";
    private const string NamesakeQuestion = "What has Marta Ruiz said?";

    private sealed class Sink : IIdentityTraceSink
    {
        public List<IdentityTraceRecord> Records { get; } = [];
        public void Record(IdentityTraceRecord record) { lock (Records) Records.Add(record); }
    }

    private sealed class ThrowingSink : IIdentityTraceSink
    {
        public void Record(IdentityTraceRecord record) => throw new InvalidOperationException("sink failed");
    }

    private readonly IShortTermMemoryService _chat = Substitute.For<IShortTermMemoryService>();
    private readonly ILongTermMemoryService _longTerm = Substitute.For<ILongTermMemoryService>();
    private readonly IReasoningMemoryService _reasoning = Substitute.For<IReasoningMemoryService>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly TimeProvider _clock = Substitute.For<TimeProvider>();
    private readonly IIdentityAdjudicator _judge = Substitute.For<IIdentityAdjudicator>();
    private readonly List<IdentityAdjudicationRequest> _requests = [];
    private readonly float[] _queryEmbedding = [0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f, 0.8f];
    private string _relationReply = """{"refs":[{"said":"my sister's husband","is":[1]},{"said":"my sister","is":[2]}]}""";
    private string _readerReply = """{"use":[2],"other":[]}""";
    private string _judgeReply = """{"different":[2]}""";

    private static Fact T(string id, string subject, string predicate, string @object, int day = 1) => new()
    {
        FactId = id, Subject = subject, Predicate = predicate, Object = @object, Confidence = 0.9, OwnerId = Owner,
        CreatedAtUtc = Now.AddDays(-40 + day),
    };

    private static Fact P(int i) => T($"f{i}", $"Person {i}", "plays", $"game {i}");

    private static Entity E(string id, string name) => new() { EntityId = id, Name = name, Type = "PERSON", Confidence = 0.9, CreatedAtUtc = Now };

    private Fact[] _pool = [P(1), P(2), P(3), P(4), P(5), T("f6", "Marta Ruiz", "likes", "jazz")];

    private readonly IReadOnlyList<Fact> _userRows =
    [
        T("r1", "user", "has sister", "Marta Ruiz", 1),
        T("r2", "user", "lives in", "a flat in town", 2),
        T("r3", "user", "works with", "Jo", 3),
        T("r4", "user's brother", "is called", "Leo Gil", 4),
    ];

    private readonly IReadOnlyList<Fact> _relationRows =
    [
        T("c1", "Tomas Gilabert", "is married to", "Marta Ruiz", 7),
        T("r1", "user", "has sister", "Marta Ruiz", 1),
        T("x1", "Marta Ruiz", "likes", "jazz", 8),
        T("r2", "user", "lives in", "a flat in town", 2),
        T("r4", "user's brother", "is called", "Leo Gil", 4),
    ];

    private readonly IReadOnlyList<Fact> _evidenceRows =
    [
        T("v1", "Tomás Gilabert", "works at", "Porto Port", 10),
        T("b1", "Tomas", "plays", "chess", 11),
        T("v5", "Marta Ruiz", "works at", "Hospital Santa Maria", 14),
    ];

    private readonly IReadOnlyList<RecalledItemEntity> _bindings =
    [
        new() { ItemId = "c1", Entity = E("ent-1", "Tomás Gilabert"), KeptNames = ["Tomas Gilabert"] },
        new() { ItemId = "c1", Entity = E("ent-2", "Marta Ruiz") },
        new() { ItemId = "r1", Entity = E("ent-2", "Marta Ruiz") },
    ];

    private readonly PersonNamesPage _people = new()
    {
        People =
        [
            new PersonIdentity { EntityId = "ent-2", Surfaces = ["Marta Ruiz"], Confirmed = false },
            new PersonIdentity { EntityId = "ent-1", Surfaces = ["Tomás Gilabert", "Tomas Gilabert"], Confirmed = false },
        ],
    };

    public IdentityTraceReadTests()
    {
        _clock.GetUtcNow().Returns(Now);
        _embeddings.EmbedQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(_queryEmbedding));
        _longTerm.SearchEntitiesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Entity>>([]));
        _longTerm.SearchPreferencesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Preference>>([]));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(_pool.Take(call.ArgAt<int>(1)).ToArray()));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<ValidTimeMode>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(_pool.Take(call.ArgAt<int>(2)).ToArray()));
        _longTerm.GetEntitiesByNameAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Entity>>([]));
        _longTerm.FindOwnerFactsMentioningAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<float[]?>(), Arg.Any<IReadOnlyCollection<string>>(),
                Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(Rows(call)));
        _longTerm.FindOwnerFactsClosestAsync(Arg.Any<float[]?>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(),
                Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(_relationRows));
        _longTerm.GetRecalledItemEntitiesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<RecalledItemEntity>>(
                [.. _bindings.Where(b => call.ArgAt<IReadOnlyList<string>>(0).Contains(b.ItemId))]));
        _longTerm.GetPersonNamesPageAsync(Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(_people));
        _longTerm.GetPersonDetailsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<IReadOnlyList<Fact>>([]));
        _reasoning.SearchSimilarTracesAsync(Arg.Any<float[]>(), Arg.Any<bool?>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ReasoningTrace>>([]));
        _judge.GetDecisionAsync(Arg.Do<IdentityAdjudicationRequest>(r => { lock (_requests) _requests.Add(r); }), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<string?>(Answer(call.Arg<IdentityAdjudicationRequest>())));
    }

    private string Answer(IdentityAdjudicationRequest request) =>
        request.SystemInstructions == ReferentLane.RelationAnchorInstructions ? _relationReply
        : request.SystemInstructions == FactSelectionReader.Instructions
          || request.SystemInstructions == ReferentLane.WithAbout(FactSelectionReader.Instructions) ? _readerReply
        : _judgeReply;

    private IReadOnlyList<Fact> Rows(CallInfo call) =>
        call.ArgAt<IReadOnlyCollection<string>>(0).Contains("user") ? _userRows : _evidenceRows;

    private static RecallOptions Reading => RecallOptions.Default with
    {
        FactSelectionReader = true, FactSelectionPicksOnly = true, FactRerankPool = 6, MaxFacts = 3,
        Scope = MemoryScope.For(Owner, false),
    };

    private static RecallOptions Anchoring => Reading with { FactSelectionRelationAnchor = true };

    private static RecallOptions Judging => RecallOptions.Default with
    {
        NamesakeLineJudge = true, MaxFacts = 6, Scope = MemoryScope.For(Owner, false),
    };

    private Task<MemoryContext> AskAsync(RecallOptions options, IIdentityTraceSink? sink, string question = Question) =>
        new MemoryContextAssembler(_chat, _longTerm, _reasoning, null, _embeddings, _clock,
                Options.Create(new MemoryOptions()), NullLogger<MemoryContextAssembler>.Instance,
                new DefaultMemoryIsolationPolicy(Options.Create(new MemoryOptions().Isolation), NullLogger<DefaultMemoryIsolationPolicy>.Instance),
                rankingContext: null, truncationStrategies: null, rerankers: null, projectionFeatures: null, workingMemory: null,
                lineJudge: _judge, trace: sink)
            .AssembleContextAsync(new RecallRequest
            {
                SessionId = "ask", UserId = Owner, Query = question, Question = question, QueryEmbedding = _queryEmbedding, Options = options,
            }, CancellationToken.None);

    private static string KeyOf(string question) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(question))).ToLowerInvariant();

    private static IdentityTraceRecord One(Sink sink, IdentityTraceStage stage, string component, string? decision = null) =>
        sink.Records.Should().ContainSingle(r => r.Stage == stage && r.Component == component && (decision == null || r.Decision == decision)).Subject;

    [Fact]
    public async Task The_reader_leaves_a_select_record_of_its_pool_and_picks_and_a_final_record_of_the_context()
    {
        _readerReply = """{"use":[5,2],"other":[1]}""";
        var sink = new Sink();

        var context = await AskAsync(Reading with { FactSelectionPicksOnly = false }, sink);

        var finalIds = context.RelevantFacts.Items.Select(f => f.FactId).ToArray();
        finalIds.Should().Equal("f5", "f2", "f3");
        var select = One(sink, IdentityTraceStage.Select, "FactSelectionReader", "picked");
        select.InputIds.Should().Equal("f1", "f2", "f3", "f4", "f5", "f6");
        select.OutputIds.Should().Equal("f5", "f2", "f3");
        select.ReasonCodes.Should().Contain(["pool:6", "limit:3", "reader_picks:2", "reader_other:1"]);
        var final = One(sink, IdentityTraceStage.Judge, "MemoryContext", "final");
        final.OutputIds.Should().Equal(finalIds);
        final.OwnerId.Should().Be(Owner);

        sink.Records.Should().OnlyContain(r => r.RecallId == final.RecallId && r.QuestionKey == KeyOf(Question) && r.OwnerId == Owner);
        final.RecallId.Should().MatchRegex("^[0-9a-f]{32}$");
        final.QuestionKey.Should().MatchRegex("^[0-9a-f]{64}$");
        select.TimestampUtc.Should().Be(Now);
    }

    [Fact]
    public async Task Each_recall_has_its_own_recall_id_and_the_same_question_the_same_key()
    {
        var sink = new Sink();

        await AskAsync(Reading, sink);
        await AskAsync(Reading, sink);

        sink.Records.Select(r => r.RecallId).Distinct().Should().HaveCount(2);
        sink.Records.Select(r => r.QuestionKey).Distinct().Should().ContainSingle().Which.Should().Be(KeyOf(Question));
    }

    [Fact]
    public async Task An_unreadable_reply_is_recorded_with_the_search_top_that_filled_the_context()
    {
        _readerReply = "I think the coach is Person 5.";
        var sink = new Sink();

        var context = await AskAsync(Reading, sink);

        var select = One(sink, IdentityTraceStage.Select, "FactSelectionReader", "unreadable");
        select.InputIds.Should().Equal("f1", "f2", "f3", "f4", "f5", "f6");
        select.OutputIds.Should().Equal("f1", "f2", "f3");
        select.ReasonCodes.Should().Contain("fell_back_to_search_top");
        One(sink, IdentityTraceStage.Judge, "MemoryContext").OutputIds.Should().Equal(context.RelevantFacts.Items.Select(f => f.FactId));
    }

    [Fact]
    public async Task A_failing_reader_is_recorded_as_reader_failed_and_the_search_top_is_kept()
    {
        _judge.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<string?>(new InvalidOperationException("model down")));
        var sink = new Sink();

        var context = await AskAsync(Reading, sink);

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f1", "f2", "f3");
        var select = One(sink, IdentityTraceStage.Select, "FactSelectionReader", "reader_failed");
        select.OutputIds.Should().Equal("f1", "f2", "f3");
    }

    [Fact]
    public async Task With_no_adjudicator_the_reader_option_leaves_a_no_reader_record()
    {
        var sink = new Sink();
        var assembler = new MemoryContextAssembler(_chat, _longTerm, _reasoning, null, _embeddings, _clock,
            Options.Create(new MemoryOptions()), NullLogger<MemoryContextAssembler>.Instance,
            new DefaultMemoryIsolationPolicy(Options.Create(new MemoryOptions().Isolation), NullLogger<DefaultMemoryIsolationPolicy>.Instance),
            rankingContext: null, truncationStrategies: null, rerankers: null, projectionFeatures: null, workingMemory: null,
            lineJudge: null, trace: sink);

        var context = await assembler.AssembleContextAsync(new RecallRequest
        {
            SessionId = "ask", UserId = Owner, Query = Question, Question = Question, QueryEmbedding = _queryEmbedding, Options = Reading,
        }, CancellationToken.None);

        var select = One(sink, IdentityTraceStage.Select, "FactSelectionReader", "no_reader");
        select.OutputIds.Should().Equal(context.RelevantFacts.Items.Select(f => f.FactId));
    }

    [Fact]
    public async Task The_relation_anchor_leaves_a_connect_record_with_the_people_it_resolved_and_the_facts_it_added()
    {
        var sink = new Sink();

        var context = await AskAsync(Anchoring, sink);

        var connect = One(sink, IdentityTraceStage.Connect, "RelationAnchor", "referent");
        connect.OutputIds.Should().Equal("v1", "b1", "v5");
        connect.Candidates.Select(c => c.EntityId).Should().BeEquivalentTo("ent-1", "ent-2");
        connect.ChosenEntityId.Should().BeNull("two people were resolved, so no single one is chosen");
        connect.InputIds.Should().NotBeEmpty();
        // The facts it added are in the reader's pool, which the Select record lists after the search's own.
        var select = One(sink, IdentityTraceStage.Select, "FactSelectionReader", "picked");
        select.InputIds.Should().Equal("f1", "f2", "f3", "f4", "f5", "f6", "v1", "b1", "v5");
        select.ReasonCodes.Should().Contain("relation_anchor_added:3");
        select.OutputIds.Should().Equal("f2");
        One(sink, IdentityTraceStage.Judge, "MemoryContext").OutputIds.Should().Equal(context.RelevantFacts.Items.Select(f => f.FactId));
    }

    [Fact]
    public async Task The_relation_anchor_that_resolves_nobody_says_so()
    {
        _relationReply = """{"refs":[]}""";
        var sink = new Sink();

        await AskAsync(Anchoring, sink);

        var connect = One(sink, IdentityTraceStage.Connect, "RelationAnchor");
        connect.Decision.Should().Be("nobody");
        connect.ChosenEntityId.Should().BeNull();
        connect.OutputIds.Should().BeEmpty();
    }

    [Fact]
    public async Task The_namesake_judge_leaves_a_judge_record_with_the_lines_it_dropped_and_why()
    {
        _pool = [P(1), T("g1", "Marta Ruiz", "likes", "jazz"), T("g2", "Marta", "sings", "fado")];
        var sink = new Sink();

        var context = await AskAsync(Judging, sink, NamesakeQuestion);

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f1", "g1");
        var judged = One(sink, IdentityTraceStage.Judge, "NamesakeLineJudge", "judged");
        judged.InputIds.Should().Equal("g1", "g2");
        judged.OutputIds.Should().Equal("g1");
        var dropped = One(sink, IdentityTraceStage.Judge, "NamesakeLineJudge", "dropped");
        dropped.InputIds.Should().Equal("g2");
        dropped.ReasonCodes.Should().Contain(["namesake_different", "kind:fact"]);
        One(sink, IdentityTraceStage.Judge, "MemoryContext").OutputIds.Should().Equal("f1", "g1");
    }

    [Fact]
    public async Task Without_a_sink_the_context_and_every_request_are_the_same_as_with_one()
    {
        var withoutRequests = new List<IdentityAdjudicationRequest>();
        var scenarios = new (RecallOptions Options, string Question)[]
        {
            (Reading, Question), (Anchoring, Question), (Judging, NamesakeQuestion),
        };
        var without = new List<string[]>();
        foreach (var (options, question) in scenarios)
        {
            _pool = question == NamesakeQuestion ? [P(1), T("g1", "Marta Ruiz", "likes", "jazz"), T("g2", "Marta", "sings", "fado")]
                : [P(1), P(2), P(3), P(4), P(5), T("f6", "Marta Ruiz", "likes", "jazz")];
            without.Add([.. (await AskAsync(options, null, question)).RelevantFacts.Items.Select(f => f.FactId)]);
        }
        withoutRequests.AddRange(_requests);
        _requests.Clear();

        var sink = new Sink();
        var with = new List<string[]>();
        foreach (var (options, question) in scenarios)
        {
            _pool = question == NamesakeQuestion ? [P(1), T("g1", "Marta Ruiz", "likes", "jazz"), T("g2", "Marta", "sings", "fado")]
                : [P(1), P(2), P(3), P(4), P(5), T("f6", "Marta Ruiz", "likes", "jazz")];
            with.Add([.. (await AskAsync(options, sink, question)).RelevantFacts.Items.Select(f => f.FactId)]);
        }

        with.Should().BeEquivalentTo(without, o => o.WithStrictOrdering());
        _requests.Should().HaveCount(withoutRequests.Count).And.NotBeEmpty();
        _requests.Select(r => (r.SystemInstructions, r.DataJson, r.MaxOutputTokens, r.VerdictReply))
            .Should().Equal(withoutRequests.Select(r => (r.SystemInstructions, r.DataJson, r.MaxOutputTokens, r.VerdictReply)));
        sink.Records.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Without_a_sink_no_record_is_built_and_a_throwing_sink_changes_nothing()
    {
        var plain = await AskAsync(Anchoring, null);
        var plainRequests = _requests.Select(r => r.DataJson).ToArray();
        _requests.Clear();

        var thrown = await AskAsync(Anchoring, new ThrowingSink());

        thrown.RelevantFacts.Items.Select(f => f.FactId).Should().Equal(plain.RelevantFacts.Items.Select(f => f.FactId));
        _requests.Select(r => r.DataJson).Should().Equal(plainRequests);
    }

    [Fact]
    public async Task No_record_holds_the_question_or_any_fact_text()
    {
        var sink = new Sink();
        await AskAsync(Anchoring, sink);
        _pool = [P(1), T("g1", "Marta Ruiz", "likes", "jazz"), T("g2", "Marta", "sings", "fado")];
        await AskAsync(Judging, sink, NamesakeQuestion);

        sink.Records.Should().NotBeEmpty();
        var json = JsonSerializer.Serialize(sink.Records, new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } });
        foreach (var text in new[]
        {
            Question, "sister", "husband", NamesakeQuestion, "Marta", "Ruiz", "Tomas", "Gilabert", "jazz", "fado", "chess",
            "Porto Port", "Hospital", "game 1", "Person 1", "works at", "likes", "sings",
        })
            json.Should().NotContainEquivalentOf(text);
        // Every string field and list holds ids, codes or numbers: no whitespace-separated prose.
        foreach (var record in sink.Records)
        {
            var fields = new[] { record.Component, record.Decision, record.OwnerId, record.RecallId, record.QuestionKey, record.SourceId, record.ChosenEntityId, record.MentionKey }
                .Concat(record.ReasonCodes).Concat(record.InputIds).Concat(record.OutputIds)
                .Concat(record.Candidates.Select(c => c.EntityId)).Concat(record.Candidates.Select(c => c.Reason));
            foreach (var field in fields.Where(f => f is not null))
                field.Should().NotContain(" ", "ids and codes carry no sentence");
        }
    }

    [Fact]
    public async Task Write_time_records_have_no_recall_id_or_question_key()
    {
        new IdentityTraceRecord { Stage = IdentityTraceStage.Store, Component = "x", Decision = "add" }
            .Should().Match<IdentityTraceRecord>(r => r.RecallId == null && r.QuestionKey == null);
        await Task.CompletedTask;
    }
}
