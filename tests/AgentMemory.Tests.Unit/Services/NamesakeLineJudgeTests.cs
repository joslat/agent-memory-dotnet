using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace AgentMemory.Tests.Unit.Services;

/// <summary>
/// RECALL-LINE-JUDGE (<see cref="RecallOptions.NamesakeLineJudge"/>, round 7 of the identity work): the identity reader is
/// shown the recalled lines that say a name the question asks about, with the sentence each was said in, and the lines it
/// lists as about a different one that only shares the name leave the context. Off by default, and then nothing is asked.
/// The design is the replay that passed its registered test on 24 stored runs (questions passed 205 to 349 of 532).
/// </summary>
public sealed class NamesakeLineJudgeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
    private const string Question = "What has Daniel Mensah asked for at the clinic?";

    private readonly IShortTermMemoryService _shortTerm = Substitute.For<IShortTermMemoryService>();
    private readonly ILongTermMemoryService _longTerm = Substitute.For<ILongTermMemoryService>();
    private readonly IReasoningMemoryService _reasoning = Substitute.For<IReasoningMemoryService>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly TimeProvider _clock = Substitute.For<TimeProvider>();
    private readonly IIdentityAdjudicator _reader = Substitute.For<IIdentityAdjudicator>();
    private readonly IMessageRepository _messages = Substitute.For<IMessageRepository>();
    private IReadOnlyList<Fact> _relevant = [];

    private static readonly IMemoryIsolationPolicy Policy =
        new DefaultMemoryIsolationPolicy(Options.Create(new MemoryIsolationOptions()), NullLogger<DefaultMemoryIsolationPolicy>.Instance);

    private static Fact F(string id, string subject, string predicate, string obj, params string[] sources) => new()
    {
        FactId = id, Subject = subject, Predicate = predicate, Object = obj, Confidence = 0.9,
        CreatedAtUtc = Now.AddDays(-3), SourceMessageIds = sources,
    };

    private static Message M(string id, string content) => new()
    {
        MessageId = id, ConversationId = "c", SessionId = "s", Role = "user", Content = content, TimestampUtc = Now.AddDays(-3),
    };

    private static readonly Fact Clinic = F("clinic", "Daniel Mensah", "asked for", "a bigger waiting room in the Madina clinic", "m1");
    private static readonly Fact Church = F("church", "Daniel", "asked user to look at", "the cracks in the church hall", "m2");
    private static readonly Fact Kiosk = F("kiosk", "the kiosk at the junction", "has started selling", "Fan Milk", "m3");

    public NamesakeLineJudgeTests()
    {
        _clock.GetUtcNow().Returns(Now);
        _embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new float[8]));
        _embeddings.EmbedQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new float[8]));
        _shortTerm.GetRecentMessagesAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([]));
        _shortTerm.SearchMessagesAsync(Arg.Any<string?>(), Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([]));
        _longTerm.SearchEntitiesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Entity>>([]));
        _longTerm.SearchPreferencesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Preference>>([]));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(_relevant));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<ValidTimeMode>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(_relevant));
        _reasoning.SearchSimilarTracesAsync(Arg.Any<float[]>(), Arg.Any<bool?>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ReasoningTrace>>([]));
        _messages.GetByIdsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([
                M("m1", "Daniel Mensah asked for a bigger waiting room in the Madina clinic."),
                M("m2", "We had choir practice. Pastor Daniel asked me to look at the cracks in the church hall."),
                M("m3", "The kiosk at the junction has started selling Fan Milk."),
            ]));
    }

    private Task<MemoryContext> AskAsync(string question, RecallOptions options, bool withReader = true) =>
        Assembler(withReader, NullLogger<MemoryContextAssembler>.Instance).AssembleContextAsync(Request(question, options), CancellationToken.None);

    private MemoryContextAssembler Assembler(bool withReader, ILogger<MemoryContextAssembler> logger) =>
        new(_shortTerm, _longTerm, _reasoning, null, _embeddings, _clock,
            Options.Create(new MemoryOptions()), logger, Policy,
            rankingContext: null, truncationStrategies: null, rerankers: null, projectionFeatures: null,
            lineJudge: withReader ? _reader : null, messages: _messages);

    private static RecallRequest Request(string question, RecallOptions options) => new()
    {
        SessionId = "s1", Query = question, Question = question, QueryEmbedding = new float[8], Options = options,
    };

    private static IEnumerable<string> Ids(MemoryContext context) => context.RelevantFacts.Items.Select(f => f.FactId);

    private void ReaderSays(string reply) =>
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>(reply));

    [Fact]
    public async Task Off_by_default_nothing_is_asked_and_recall_is_unchanged()
    {
        _relevant = [Clinic, Church, Kiosk];
        ReaderSays("""{"different": [2]}""");

        var context = await AskAsync(Question, RecallOptions.Default);

        Ids(context).Should().Equal("clinic", "church", "kiosk");
        await _reader.DidNotReceiveWithAnyArgs().GetDecisionAsync(default!, default);
    }

    [Fact]
    public async Task On_with_no_adjudicator_registered_recall_is_unchanged_and_one_warning_says_why()
    {
        _relevant = [Clinic, Church, Kiosk];
        var logger = new WarningCounter();
        var assembler = Assembler(withReader: false, logger);
        var on = RecallOptions.Default with { NamesakeLineJudge = true };

        var first = await assembler.AssembleContextAsync(Request(Question, on), CancellationToken.None);
        await assembler.AssembleContextAsync(Request(Question, on), CancellationToken.None);

        Ids(first).Should().Equal("clinic", "church", "kiosk");
        logger.Warnings.Should().ContainSingle().Which.Should().Contain("NamesakeLineJudge");
    }

    [Fact]
    public async Task Off_with_no_adjudicator_registered_says_nothing()
    {
        _relevant = [Clinic, Church, Kiosk];
        var logger = new WarningCounter();

        await Assembler(withReader: false, logger).AssembleContextAsync(Request(Question, RecallOptions.Default), CancellationToken.None);

        logger.Warnings.Should().BeEmpty();
    }

    private sealed class WarningCounter : ILogger<MemoryContextAssembler>
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }

    [Fact]
    public async Task On_a_question_with_a_date_takes_the_as_of_path_and_its_namesake_lines_leave_too()
    {
        // AREAS-P3-WHY: a date in the question routes to the as-of path, which never judged its lines.
        _relevant = [Clinic, Church, Kiosk];
        _longTerm.SearchFactsAsOfAsync(Arg.Any<float[]>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<double>(),
                Arg.Any<MemoryScope?>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(_relevant));
        _shortTerm.GetRecentMessagesAsOfAsync(Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([]));
        ReaderSays("""{"different": [2], "unsure": []}""");
        var asOf = Now.AddDays(-1);

        var off = await Assembler(withReader: true, NullLogger<MemoryContextAssembler>.Instance)
            .AssembleContextAsOfAsync(Request(Question, RecallOptions.Default), asOf, asOf, CancellationToken.None);
        var on = await Assembler(withReader: true, NullLogger<MemoryContextAssembler>.Instance)
            .AssembleContextAsOfAsync(Request(Question, RecallOptions.Default with { NamesakeLineJudge = true }), asOf, asOf, CancellationToken.None);

        Ids(off).Should().Equal("clinic", "church", "kiosk");
        Ids(on).Should().Equal("clinic", "kiosk");
    }

    [Fact]
    public async Task On_the_lines_the_reader_lists_as_another_one_leave_and_the_rest_stay_in_order()
    {
        _relevant = [Clinic, Church, Kiosk];
        ReaderSays("""{"different": [2], "unsure": []}""");

        var context = await AskAsync(Question, RecallOptions.Default with { NamesakeLineJudge = true });

        Ids(context).Should().Equal("clinic", "kiosk");
    }

    [Fact]
    public async Task The_reader_is_shown_only_the_lines_that_say_a_name_in_play_each_with_the_sentence_it_was_said_in()
    {
        _relevant = [Clinic, Church, Kiosk];
        IdentityAdjudicationRequest? asked = null;
        _reader.GetDecisionAsync(Arg.Do<IdentityAdjudicationRequest>(r => asked = r), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>("""{"different": []}"""));

        await AskAsync(Question, RecallOptions.Default with { NamesakeLineJudge = true });

        asked.Should().NotBeNull();
        asked!.VerdictReply.Should().BeTrue("the reply is plain JSON, as it was measured");
        using var data = JsonDocument.Parse(asked.DataJson);
        data.RootElement.GetProperty("question").GetString().Should().Be(Question);
        var lines = data.RootElement.GetProperty("lines").EnumerateArray().ToList();
        lines.Select(l => l.GetProperty("line").GetString()).Should().Equal(
            "Daniel Mensah asked for a bigger waiting room in the Madina clinic",
            "Daniel asked user to look at the cracks in the church hall");
        lines[1].GetProperty("said").GetString().Should().Be("Pastor Daniel asked me to look at the cracks in the church hall.");
    }

    [Theory]
    [InlineData("what is new this week?")]
    [InlineData("How are things at the junction?")]
    public async Task A_question_that_names_no_one_recalled_asks_nothing(string question)
    {
        _relevant = [Clinic, Church, Kiosk];
        ReaderSays("""{"different": [1, 2, 3]}""");

        var context = await AskAsync(question, RecallOptions.Default with { NamesakeLineJudge = true });

        Ids(context).Should().Equal("clinic", "church", "kiosk");
        await _reader.DidNotReceiveWithAnyArgs().GetDecisionAsync(default!, default);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("""{"different": "2"}""")]
    [InlineData("""{"same": [2]}""")]
    [InlineData("")]
    public async Task A_reply_it_cannot_read_drops_nothing(string reply)
    {
        _relevant = [Clinic, Church, Kiosk];
        ReaderSays(reply);

        var context = await AskAsync(Question, RecallOptions.Default with { NamesakeLineJudge = true });

        Ids(context).Should().Equal("clinic", "church", "kiosk");
    }

    [Fact]
    public async Task A_reader_that_fails_leaves_the_context_as_it_was()
    {
        _relevant = [Clinic, Church, Kiosk];
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("The identity adjudicator has reached its in-flight call limit."));

        var context = await AskAsync(Question, RecallOptions.Default with { NamesakeLineJudge = true });

        Ids(context).Should().Equal("clinic", "church", "kiosk");
    }

    [Fact]
    public async Task With_no_reader_registered_the_option_changes_nothing()
    {
        _relevant = [Clinic, Church, Kiosk];

        var context = await AskAsync(Question, RecallOptions.Default with { NamesakeLineJudge = true }, withReader: false);

        Ids(context).Should().Equal("clinic", "church", "kiosk");
        await _messages.DidNotReceiveWithAnyArgs().GetByIdsAsync(default!, default);
    }

    // ── The pure parts ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_name_words_are_the_questions_capitalised_words_and_those_of_recalled_names_it_says_whole()
    {
        NamesakeLineJudge.NameWords("What has Daniel Mensah asked for?", []).Should().BeEquivalentTo(["daniel", "mensah"]);
        NamesakeLineJudge.NameWords("Did we win Sankofa?", []).Should().BeEquivalentTo(["sankofa"]);
        NamesakeLineJudge.NameWords("What is wrong with the family house in Kumasi?", ["the family house in Kumasi", "Kofi"])
            .Should().BeEquivalentTo(["kumasi"]);
        NamesakeLineJudge.NameWords("How is our block supplier doing?", ["the supplier on the Madina road called Adom"])
            .Should().BeEmpty("the question says no recalled name whole and no capitalised word");
        NamesakeLineJudge.NameWords("What does Auntie Ésther do?", []).Should().BeEquivalentTo(["auntie", "esther"]);
    }

    [Theory]
    [InlineData("""{"different": [1, "3", 9, 0, -1]}""", new[] { 1, 3 })]
    [InlineData("""Here: {"different": [2], "unsure": [1]} done""", new[] { 2 })]
    [InlineData("""{"different": []}""", new int[0])]
    public void The_reply_is_read_as_line_numbers_in_range(string reply, int[] expected) =>
        NamesakeLineJudge.Different(reply, 3).Should().BeEquivalentTo(expected);

    [Fact]
    public void Dropping_reaches_every_section_a_line_can_come_from_and_nothing_else()
    {
        var pastor = new Entity { EntityId = "pastor", Name = "Pastor Daniel", Type = "PERSON", Confidence = 1, CreatedAtUtc = Now };
        var mensah = new Entity { EntityId = "mensah", Name = "Daniel Mensah", Type = "PERSON", Confidence = 1, CreatedAtUtc = Now };
        var choir = new RecalledRelationship
        {
            Relationship = new() { RelationshipId = "r1", SourceEntityId = "pastor", TargetEntityId = "choir", RelationshipType = "LEADS", Confidence = 1, CreatedAtUtc = Now },
            SourceName = "Pastor Daniel", TargetName = "the church choir",
        };
        var context = new MemoryContext
        {
            SessionId = "s", AssembledAtUtc = Now,
            WorkingMemoryBlock = "Stable facts:\nPastor Daniel asked user to look at the cracks in the church hall\nKey entities:\nDaniel Mensah (PERSON)",
            RelevantEntities = new() { Items = [pastor, mensah] },
            RelevantFacts = new()
            {
                Items = [Clinic, Church, Kiosk],
                RankedItems = [new("clinic", 0.9, 1, 1), new("church", 0.8, 2, 2), new("kiosk", 0.7, 3, 3)],
            },
            OverlappingFacts = new() { Items = [Church] },
            RelevantRelationships = new() { Items = [choir] },
        };
        var words = NamesakeLineJudge.NameWords(Question, ["Daniel Mensah", "Pastor Daniel"]);
        var lines = NamesakeLineJudge.Lines(context, words);
        lines.Select(l => l.Text).Should().Equal(
            "Pastor Daniel asked user to look at the cracks in the church hall", "Daniel Mensah (PERSON)",
            "Pastor Daniel (PERSON)", "Daniel Mensah (PERSON)",
            "Daniel asked user to look at the cracks in the church hall",
            "Daniel Mensah asked for a bigger waiting room in the Madina clinic",
            "Pastor Daniel — leads → the church choir");

        var pastors = lines.Select((l, i) => (l, i)).Where(x => x.l.Text.Contains("Pastor", StringComparison.Ordinal)
            || x.l.Text.StartsWith("Daniel asked", StringComparison.Ordinal)).Select(x => x.i + 1).ToHashSet();
        var kept = NamesakeLineJudge.Drop(context, lines, pastors);

        kept.WorkingMemoryBlock.Should().Be("Stable facts:\nKey entities:\nDaniel Mensah (PERSON)");
        kept.RelevantEntities.Items.Select(e => e.EntityId).Should().Equal("mensah");
        kept.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("clinic", "kiosk");
        kept.RelevantFacts.RankedItems.Select(r => r.ItemId).Should().Equal("clinic", "kiosk");   // the explanation names only what the prompt holds
        kept.OverlappingFacts.Items.Should().BeEmpty();
        kept.RelevantRelationships.Items.Should().BeEmpty();
        NamesakeLineJudge.Drop(context, lines, new HashSet<int>()).Should().BeSameAs(context);
    }

    // R9-JUDGE-TURNS: the recalled turns, shown only with the option, as the sentences that say a name in play.
    private static MemoryContext WithTurns() => new()
    {
        SessionId = "s", AssembledAtUtc = Now,
        RelevantFacts = new() { Items = [Clinic] },
        RelevantMessages = new()
        {
            Items =
            [
                M("t1", "We had choir practice. Pastor Daniel asked me to look at the cracks in the church hall."),
                M("t2", "The kiosk at the junction has started selling Fan Milk."),
                M("t3", "Daniel Mensah wants the waiting room painted blue."),
            ],
        },
    };

    [Fact]
    public void Turns_are_shown_only_with_the_option_each_as_the_sentences_that_say_a_name_in_play()
    {
        var words = NamesakeLineJudge.NameWords(Question, []);

        NamesakeLineJudge.Lines(WithTurns(), words).Should().ContainSingle().Which.Kind.Should().Be(NamesakeLineJudge.LineKind.Fact);
        var lines = NamesakeLineJudge.Lines(WithTurns(), words, turns: true);
        lines.Select(l => (l.Kind, l.Key, l.Text)).Should().Equal(
            (NamesakeLineJudge.LineKind.Fact, "clinic", "Daniel Mensah asked for a bigger waiting room in the Madina clinic"),
            (NamesakeLineJudge.LineKind.Turn, "t1", "Pastor Daniel asked me to look at the cracks in the church hall."),
            (NamesakeLineJudge.LineKind.Turn, "t3", "Daniel Mensah wants the waiting room painted blue."));
    }

    [Fact]
    public void A_turn_listed_as_about_another_one_leaves_the_recalled_turns_and_the_others_stay()
    {
        var context = WithTurns();
        var lines = NamesakeLineJudge.Lines(context, NamesakeLineJudge.NameWords(Question, []), turns: true);

        var kept = NamesakeLineJudge.Drop(context, lines, new HashSet<int> { 2 });

        kept.RelevantMessages.Items.Select(m => m.MessageId).Should().Equal("t2", "t3");
        kept.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("clinic");
    }

    [Fact]
    public void At_most_twelve_turns_are_shown_beside_the_lines()
    {
        var many = Enumerable.Range(0, 20).Select(i => M($"t{i}", $"Daniel did thing {i}.")).ToList();
        var context = new MemoryContext { SessionId = "s", AssembledAtUtc = Now, RelevantMessages = new() { Items = many } };

        NamesakeLineJudge.Lines(context, NamesakeLineJudge.NameWords("What did Daniel do?", []), turns: true)
            .Should().HaveCount(NamesakeLineJudge.MaxTurnLines);
    }

    [Fact]
    public async Task With_the_option_the_reader_is_shown_the_recalled_turns_and_one_it_lists_leaves()
    {
        _relevant = [Clinic];
        _shortTerm.SearchMessagesAsync(Arg.Any<string?>(), Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([
                M("t1", "We had choir practice. Pastor Daniel asked me to look at the cracks in the church hall."),
                M("t3", "Daniel Mensah wants the waiting room painted blue."),
            ]));
        IdentityAdjudicationRequest? asked = null;
        _reader.GetDecisionAsync(Arg.Do<IdentityAdjudicationRequest>(r => asked = r), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>("""{"different": [2]}"""));

        var off = await AskAsync(Question, RecallOptions.Default with { NamesakeLineJudge = true });
        var offLines = JsonDocument.Parse(asked!.DataJson).RootElement.GetProperty("lines").GetArrayLength();
        var on = await AskAsync(Question, RecallOptions.Default with { NamesakeLineJudge = true, NamesakeLineJudgeTurns = true });

        offLines.Should().Be(1, "without the option the reader is asked about the fact only, as before");
        off.RelevantMessages.Items.Select(m => m.MessageId).Should().Equal("t1", "t3");
        JsonDocument.Parse(asked!.DataJson).RootElement.GetProperty("lines").GetArrayLength().Should().Be(3);
        on.RelevantMessages.Items.Select(m => m.MessageId).Should().Equal("t3");
        Ids(on).Should().Equal("clinic");
    }

    // R9-JUDGE-IDENTITY: identity's records on the judged lines.
    private static RecalledItemEntity Link(string item, string id, string name, string[]? knownAs = null, string[]? undecided = null) => new()
    {
        ItemId = item, Entity = new Entity { EntityId = id, Name = name, Type = "PERSON", Confidence = 1, CreatedAtUtc = Now },
        KnownAs = knownAs ?? [], UndecidedWith = undecided ?? [],
    };

    [Fact]
    public void A_placed_line_carries_who_it_is_about_and_who_is_undecided_with_them_and_an_unplaced_one_nothing()
    {
        var context = new MemoryContext { SessionId = "s", AssembledAtUtc = Now, RelevantFacts = new() { Items = [Clinic, Church] } };
        var words = NamesakeLineJudge.NameWords(Question, []);
        var lines = NamesakeLineJudge.Lines(context, words);
        var labels = NamesakeLineJudge.Labels(lines, [Link("church", "pastor", "Pastor Daniel", ["pastor"], ["Daniel Mensah (PERSON)"])]);

        labels.Keys.Should().Equal(2);
        labels[2].About.Should().Equal("Pastor Daniel (PERSON), known as: pastor");
        labels[2].Undecided.Should().Equal("Daniel Mensah (PERSON)");

        using var data = JsonDocument.Parse(NamesakeLineJudge.Data(Question, lines, new Dictionary<string, string>(), words, labels));
        var shown = data.RootElement.GetProperty("lines").EnumerateArray().ToList();
        shown[0].TryGetProperty("about", out _).Should().BeFalse();
        shown[1].GetProperty("about")[0].GetString().Should().Be("Pastor Daniel (PERSON), known as: pastor");
        shown[1].GetProperty("undecided")[0].GetString().Should().Be("Daniel Mensah (PERSON)");
        NamesakeLineJudge.Data(Question, lines, new Dictionary<string, string>(), words, new Dictionary<int, NamesakeLineJudge.LineIdentity>())
            .Should().Be(NamesakeLineJudge.Data(Question, lines, new Dictionary<string, string>(), words), "no record, no change");
    }

    [Fact]
    public void The_identity_instructions_are_the_instructions_with_one_paragraph_before_the_answer_format()
    {
        NamesakeLineJudge.IdentityInstructions.Should().NotBe(NamesakeLineJudge.Instructions);
        NamesakeLineJudge.IdentityInstructions.Should().Contain("\"undecided\"").And.EndWith(
            NamesakeLineJudge.Instructions[NamesakeLineJudge.Instructions.IndexOf("Answer with JSON only:", StringComparison.Ordinal)..]);
        NamesakeLineJudge.IdentityInstructions.Should().StartWith(
            NamesakeLineJudge.Instructions[..NamesakeLineJudge.Instructions.IndexOf("Answer with JSON only:", StringComparison.Ordinal)]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task With_the_option_the_reader_is_told_what_identity_recorded_and_without_it_nothing_is_read(bool on)
    {
        _relevant = [Clinic, Church, Kiosk];
        _longTerm.GetRecalledItemEntitiesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<RecalledItemEntity>>([Link("church", "pastor", "Pastor Daniel", ["pastor"])]));
        IdentityAdjudicationRequest? asked = null;
        _reader.GetDecisionAsync(Arg.Do<IdentityAdjudicationRequest>(r => asked = r), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>("""{"different": [2]}"""));

        var context = await AskAsync(Question, RecallOptions.Default with { NamesakeLineJudge = true, NamesakeLineJudgeIdentity = on });

        Ids(context).Should().Equal("clinic", "kiosk");
        asked!.SystemInstructions.Should().Be(on ? NamesakeLineJudge.IdentityInstructions : NamesakeLineJudge.Instructions);
        asked.DataJson.Contains("\"about\"", StringComparison.Ordinal).Should().Be(on);
        await _longTerm.Received(on ? 1 : 0).GetRecalledItemEntitiesAsync(
            Arg.Is<IReadOnlyList<string>>(ids => ids.SequenceEqual(new[] { "clinic", "church" })), Arg.Any<IReadOnlyList<string>>(),
            Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task With_the_option_a_failed_identity_read_leaves_the_reader_asked_as_without_it()
    {
        _relevant = [Clinic, Church, Kiosk];
        _longTerm.GetRecalledItemEntitiesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("store down"));
        IdentityAdjudicationRequest? asked = null;
        _reader.GetDecisionAsync(Arg.Do<IdentityAdjudicationRequest>(r => asked = r), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>("""{"different": [2]}"""));

        var context = await AskAsync(Question, RecallOptions.Default with { NamesakeLineJudge = true, NamesakeLineJudgeIdentity = true });

        asked!.SystemInstructions.Should().Be(NamesakeLineJudge.Instructions);
        Ids(context).Should().Equal("clinic", "kiosk");
    }

    // R9-QUESTION-RESOLVE: whom recall resolved the question to, told to the reader.
    [Fact]
    public void The_instructions_gain_one_sentence_only_when_the_question_was_resolved()
    {
        NamesakeLineJudge.InstructionsFor(false, false).Should().Be(NamesakeLineJudge.Instructions);
        NamesakeLineJudge.InstructionsFor(true, false).Should().Be(NamesakeLineJudge.IdentityInstructions);
        NamesakeLineJudge.InstructionsFor(false, true).Should().Contain(NamesakeLineJudge.ResolvedSentence).And.Contain("Answer with JSON only:");
        NamesakeLineJudge.InstructionsFor(true, true).Should().Contain(NamesakeLineJudge.ResolvedSentence).And.Contain("\"undecided\"");
    }

    [Fact]
    public void A_resolved_question_tells_the_reader_whom_it_asks_about_and_marks_the_lines()
    {
        var pastor = new Entity { EntityId = "pastor", Name = "Pastor Daniel", Type = "PERSON", Confidence = 1, CreatedAtUtc = Now };
        var context = new MemoryContext
        {
            SessionId = "s", AssembledAtUtc = Now, RelevantEntities = new() { Items = [pastor] }, RelevantFacts = new() { Items = [Clinic, Church, Kiosk] },
        };
        var words = NamesakeLineJudge.NameWords(Question, ["Pastor Daniel"]);
        var lines = NamesakeLineJudge.Lines(context, words);

        var marks = NamesakeLineJudge.Marks(lines, [Link("clinic", "mensah", "Daniel Mensah"), Link("church", "pastor", "Pastor Daniel")],
            ["mensah"], new HashSet<string>(StringComparer.Ordinal) { "pastor" });

        marks.Should().BeEquivalentTo(new Dictionary<int, string> { [1] = "a different person", [2] = "the one asked", [3] = "a different person" });
        using var data = JsonDocument.Parse(NamesakeLineJudge.Data(Question, lines, new Dictionary<string, string>(), words, null,
            [new NamesakeLineJudge.Asked("daniel", "Daniel Mensah (PERSON)")], marks));
        data.RootElement.GetProperty("asked")[0].GetProperty("is").GetString().Should().Be("Daniel Mensah (PERSON)");
        data.RootElement.GetProperty("lines")[1].GetProperty("store").GetString().Should().Be("the one asked");
    }

    [Fact]
    public void At_most_forty_lines_are_shown()
    {
        var many = Enumerable.Range(0, 60).Select(i => F($"f{i}", "Daniel", "did", $"thing {i}")).ToList();
        var context = new MemoryContext { SessionId = "s", AssembledAtUtc = Now, RelevantFacts = new() { Items = many } };

        NamesakeLineJudge.Lines(context, NamesakeLineJudge.NameWords("What did Daniel do?", [])).Should().HaveCount(NamesakeLineJudge.MaxLines);
    }

    [Fact]
    public void The_sentences_shown_are_those_that_say_a_name_in_play_at_most_two()
    {
        var words = NamesakeLineJudge.NameWords("Where is Rocky?", []);
        NamesakeLineJudge.Said(["It rained. Rocky bit a delivery boy. The watchman's dog Rocky barked! Rocky slept."], words)
            .Should().Be("Rocky bit a delivery boy. / The watchman's dog Rocky barked!");
        NamesakeLineJudge.Said(["Nothing about the dog here."], words).Should().BeEmpty();
    }

    // AREAS-P2-JUDGE-PREFS: the recalled preferences, shown only with the option, after the facts and before the relationships.
    private static Preference Pref(string id, string text, params string[] sources) => new()
    {
        PreferenceId = id, Category = "general", PreferenceText = text, Confidence = 0.9, CreatedAtUtc = Now.AddDays(-3),
        SourceMessageIds = sources,
    };

    private static readonly Preference Quiet = Pref("quiet", "Daniel prefers the \"quiet\" room at Caf\u00e9 \u00d1and\u00fa+1 <b>", "m4");
    private static readonly Preference Tea = Pref("tea", "likes green tea", "m5");

    private static readonly RecalledRelationship Choir = new()
    {
        Relationship = new() { RelationshipId = "r1", SourceEntityId = "pastor", TargetEntityId = "choir", RelationshipType = "LEADS", Confidence = 1, CreatedAtUtc = Now },
        SourceName = "Pastor Daniel", TargetName = "the church choir",
    };

    private static MemoryContext WithPreferences() => new()
    {
        SessionId = "s", AssembledAtUtc = Now,
        RelevantFacts = new() { Items = [Clinic] },
        RelevantPreferences = new() { Items = [Quiet, Tea] },
        RelevantRelationships = new() { Items = [Choir] },
    };

    [Fact]
    public void Preferences_are_shown_only_with_the_option_after_the_facts_and_before_the_relationships()
    {
        var words = NamesakeLineJudge.NameWords(Question, []);

        NamesakeLineJudge.Lines(WithPreferences(), words).Select(l => l.Kind).Should().Equal(
            NamesakeLineJudge.LineKind.Fact, NamesakeLineJudge.LineKind.Relationship);
        NamesakeLineJudge.Lines(WithPreferences(), words, preferences: true).Select(l => (l.Kind, l.Key, l.Text)).Should().Equal(
            (NamesakeLineJudge.LineKind.Fact, "clinic", "Daniel Mensah asked for a bigger waiting room in the Madina clinic"),
            (NamesakeLineJudge.LineKind.Preference, "quiet", "[general] Daniel prefers the \"quiet\" room at Caf\u00e9 \u00d1and\u00fa+1 <b>"),
            (NamesakeLineJudge.LineKind.Relationship, "r1", "Pastor Daniel \u2014 leads \u2192 the church choir"));
    }

    [Fact]
    public void A_preference_listed_as_about_another_one_leaves_the_recalled_preferences_and_the_others_stay()
    {
        var context = WithPreferences();
        var lines = NamesakeLineJudge.Lines(context, NamesakeLineJudge.NameWords(Question, []), preferences: true);

        var kept = NamesakeLineJudge.Drop(context, lines, new HashSet<int> { 2 });

        kept.RelevantPreferences.Items.Select(p => p.PreferenceId).Should().Equal("tea");
        kept.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("clinic");
        kept.RelevantRelationships.Items.Should().ContainSingle();
        NamesakeLineJudge.Drop(context, lines, new HashSet<int> { 1 }).RelevantPreferences.Should().BeSameAs(context.RelevantPreferences);
    }

    [Fact]
    public void The_request_with_preferences_is_byte_equal_to_the_format_the_paid_replay_sent()
    {
        // The judge-only replay that measured this option (strategy 18-areas/05-m11-step0.md, p23_replay.py) built its
        // requests with a port of this class. The expected string is that script's output for the same three lines, so the
        // replay's replies stand for the library's requests.
        var words = NamesakeLineJudge.NameWords(Question, ["Daniel Mensah", "Pastor Daniel"]);
        var lines = NamesakeLineJudge.Lines(WithPreferences(), words, preferences: true);
        var messages = new Dictionary<string, string>
        {
            ["m1"] = "Daniel Mensah asked for a bigger waiting room in the Madina clinic.",
            ["m4"] = "We met at noon. Pastor Daniel said he prefers the \"quiet\" room at Caf\u00e9 \u00d1and\u00fa+1 <b>, always. Nothing else.",
        };

        NamesakeLineJudge.Data(Question, lines, messages, words).Should().Be(
            """
            {"question":"What has Daniel Mensah asked for at the clinic?","lines":[{"n":1,"line":"Daniel Mensah asked for a bigger waiting room in the Madina clinic"},{"n":2,"line":"[general] Daniel prefers the \u0022quiet\u0022 room at Caf\u00E9 \u00D1and\u00FA\u002B1 \u003Cb\u003E","said":"Pastor Daniel said he prefers the \u0022quiet\u0022 room at Caf\u00E9 \u00D1and\u00FA\u002B1 \u003Cb\u003E, always."},{"n":3,"line":"Pastor Daniel \u2014 leads \u2192 the church choir"}]}
            """);
    }

    [Fact]
    public async Task By_default_the_reader_is_shown_the_recalled_preferences_and_one_it_lists_leaves()
    {
        _relevant = [Clinic];
        _longTerm.SearchPreferencesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Preference>>([Quiet, Tea]));
        IdentityAdjudicationRequest? asked = null;
        _reader.GetDecisionAsync(Arg.Do<IdentityAdjudicationRequest>(r => asked = r), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>("""{"different": [2]}"""));

        var off = await AskAsync(Question, RecallOptions.Default with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false });
        var offLines = JsonDocument.Parse(asked!.DataJson).RootElement.GetProperty("lines").GetArrayLength();
        var on = await AskAsync(Question, RecallOptions.Default with { NamesakeLineJudge = true });

        offLines.Should().Be(1, "with the option off the reader is asked about the fact only, as before 12 December");
        off.RelevantPreferences.Items.Select(p => p.PreferenceId).Should().Equal("quiet", "tea");
        JsonDocument.Parse(asked!.DataJson).RootElement.GetProperty("lines").GetArrayLength().Should().Be(2);
        on.RelevantPreferences.Items.Select(p => p.PreferenceId).Should().Equal("tea");
        Ids(on).Should().Equal("clinic");
    }
}
