using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.AgentFramework;
using AgentMemory.AgentFramework.Mapping;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services;
using AgentMemory.Neo4j.Repositories;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace AgentMemory.Tests.Unit.Services;

/// <summary>
/// EVIDENCE-EDITOR (<see cref="RecallOptions.ContestedEvidenceEditor"/>): on a question that names a contested person (a
/// name word two or more stored people hold, or one whose same-name mention identity refused), the identity reader is shown
/// every recalled line and the sessions behind them and writes the evidence for the question, which replaces the recalled
/// lines. Off by default, and then nothing is read or asked. The design is the offline replay that passed its registered
/// bars on three development stores (REGISTER, 24 December 2026, EVIDENCE-EDITOR and EDITOR-ALL).
/// </summary>
public sealed class ContestedEvidenceEditorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
    private const string Question = "Where does my cousin Ana work now?";

    private readonly IShortTermMemoryService _shortTerm = Substitute.For<IShortTermMemoryService, IOwnerPastMessageSearch>();
    private readonly ILongTermMemoryService _longTerm = Substitute.For<ILongTermMemoryService>();
    private readonly IReasoningMemoryService _reasoning = Substitute.For<IReasoningMemoryService>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly TimeProvider _clock = Substitute.For<TimeProvider>();
    private readonly IIdentityAdjudicator _reader = Substitute.For<IIdentityAdjudicator>();
    private readonly IMessageRepository _messages = Substitute.For<IMessageRepository>();
    private readonly IIdentityDecisionRepository _decisions = Substitute.For<IIdentityDecisionRepository>();
    private IReadOnlyList<Fact> _relevant = [];
    private IReadOnlyList<PersonIdentity> _people = [];

    private static readonly IMemoryIsolationPolicy Policy =
        new DefaultMemoryIsolationPolicy(Options.Create(new MemoryIsolationOptions()), NullLogger<DefaultMemoryIsolationPolicy>.Instance);

    private static Fact F(string id, string subject, string predicate, string obj, params string[] sources) => new()
    {
        FactId = id, Subject = subject, Predicate = predicate, Object = obj, Confidence = 0.9,
        CreatedAtUtc = Now.AddDays(-3), SourceMessageIds = sources,
    };

    private static Message M(string id, string session, string content, int daysAgo, string role = "user") => new()
    {
        MessageId = id, ConversationId = "c-" + session, SessionId = session, Role = role, Content = content,
        TimestampUtc = Now.AddDays(-daysAgo),
    };

    private static PersonIdentity P(string id, params string[] surfaces) => new() { EntityId = id, Surfaces = surfaces };

    private static readonly Fact Bakery = F("bakery", "Ana", "works at", "the bakery on Elm Street", "m1");
    private static readonly Fact Bank = F("bank", "Ana", "works at", "the city bank", "m2");

    public ContestedEvidenceEditorTests()
    {
        _clock.GetUtcNow().Returns(Now);
        _embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new float[8]));
        _embeddings.EmbedQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new float[8]));
        _shortTerm.GetRecentMessagesAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([]));
        _shortTerm.SearchMessagesAsync(Arg.Any<string?>(), Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([]));
        ((IOwnerPastMessageSearch)_shortTerm).FindOwnerSessionsSayingAsync(Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(["s3"]));
        _longTerm.SearchEntitiesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Entity>>([]));
        _longTerm.SearchPreferencesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Preference>>([]));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(_relevant));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<ValidTimeMode>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(_relevant));
        _longTerm.GetPersonNamesPageAsync(Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(new PersonNamesPage { People = _people }));
        _reasoning.SearchSimilarTracesAsync(Arg.Any<float[]>(), Arg.Any<bool?>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ReasoningTrace>>([]));
        _messages.GetByIdsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([
                M("m1", "s1", "My cousin Ana started at the bakery on Elm Street.", 30),
                M("m2", "s2", "Ana from my running club works at the city bank.", 20),
            ]));
        _messages.GetAllBySessionAsync("s1", Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Message>>([
            M("m1", "s1", "My cousin Ana started at the bakery on Elm Street.", 30),
            M("a1", "s1", "That sounds lovely.", 30, role: "assistant"),
        ]));
        _messages.GetAllBySessionAsync("s2", Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Message>>([
            M("m2", "s2", "Ana from my running club works at the city bank.", 20),
        ]));
        _messages.GetAllBySessionAsync("s3", Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Message>>([
            M("m9", "s3", "Ana, my cousin, now manages the bakery.", 5),
        ]));
        _decisions.ListRefusedNameRecordsAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<UnresolvedMention>?>([]));
    }

    private Task<MemoryContext> AskAsync(string question, RecallOptions options, bool withReader = true) =>
        Assembler(withReader, NullLogger<MemoryContextAssembler>.Instance).AssembleContextAsync(Request(question, options), CancellationToken.None);

    private MemoryContextAssembler Assembler(bool withReader, ILogger<MemoryContextAssembler> logger) =>
        new(_shortTerm, _longTerm, _reasoning, null, _embeddings, _clock,
            Options.Create(new MemoryOptions()), logger, Policy,
            rankingContext: null, truncationStrategies: null, rerankers: null, projectionFeatures: null,
            lineJudge: withReader ? _reader : null, messages: _messages, identityDecisions: _decisions);

    private static RecallRequest Request(string question, RecallOptions options) => new()
    {
        SessionId = "now", UserId = "owner", Query = question, Question = question, QueryEmbedding = new float[8], Options = options,
    };

    private static readonly RecallOptions On = RecallOptions.Default with { ContestedEvidenceEditor = true };

    private void ReaderSays(string? reply) =>
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(reply));

    private IdentityAdjudicationRequest Asked() =>
        (IdentityAdjudicationRequest)_reader.ReceivedCalls().Single().GetArguments()[0]!;

    // ---- the gate, the lines, the reply (pure) ----

    [Fact]
    public void The_question_words_are_its_capitalised_words_after_the_first_folded()
    {
        ContestedEvidenceEditor.QuestionWords("What does Ana from Work say? I asked Bo.").Should().BeEquivalentTo(["ana", "work", "bo"]);
        ContestedEvidenceEditor.QuestionWords("Where is the bakery?").Should().BeEmpty();
    }

    [Fact]
    public void A_word_two_people_hold_is_contested_and_one_a_single_person_holds_is_not()
    {
        var people = new[] { P("e1", "Ana Ruiz", "Ana"), P("e2", "Ana"), P("e3", "Bo Lind") };

        ContestedEvidenceEditor.Contested(new HashSet<string> { "ana", "bo" }, people, new HashSet<string>()).Should().Equal("ana");
    }

    [Fact]
    public void A_word_a_refused_person_holds_is_contested()
    {
        var people = new[] { P("e3", "Bo Lind") };

        ContestedEvidenceEditor.Contested(new HashSet<string> { "bo" }, people, new HashSet<string> { "e3" }).Should().Equal("bo");
    }

    [Fact]
    public void Only_gated_refusals_that_say_a_word_of_the_candidate_count_as_refused()
    {
        var people = new[] { P("e1", "Ana Ruiz"), P("e2", "Bo Lind") };
        UnresolvedMention R(string said, string code, params string[] candidates) => new()
        {
            Id = said + code, OwnerId = "owner", Said = said, SaidCanonical = said.ToLowerInvariant(), Origin = UnresolvedMention.RefusedOrigin,
            RefusalCode = code, CandidateIds = candidates,
        };

        ContestedEvidenceEditor.Refused([R("Ana", "gated_different", "e1"), R("Bo", "too_far", "e2"), R("Cleo", "gated_unsure", "e2")], people)
            .Should().BeEquivalentTo(["e1"]);
    }

    [Fact]
    public void The_reply_is_read_as_its_lines_and_an_unreadable_one_as_none()
    {
        ContestedEvidenceEditor.Parse("""Sure: {"lines": ["Ana works at the bakery.", "  ", 3]}""").Should().Equal("Ana works at the bakery.");
        ContestedEvidenceEditor.Parse("""{"lines": []}""").Should().BeEmpty();
        ContestedEvidenceEditor.Parse("""{"drop": [1]}""").Should().BeNull();
        ContestedEvidenceEditor.Parse("no json").Should().BeNull();
        ContestedEvidenceEditor.Parse(null).Should().BeNull();
    }

    [Fact]
    public void The_lines_replace_every_recalled_line_and_the_recent_messages_stay()
    {
        var recent = M("r1", "now", "Hi again.", 0);
        var context = new MemoryContext
        {
            SessionId = "now", AssembledAtUtc = Now, WorkingMemoryBlock = "### Profile\n- Name: Lee",
            RelevantFacts = new MemoryContextSection<Fact> { Items = [Bakery] },
            RelevantMessages = new MemoryContextSection<Message> { Items = [M("m2", "s2", "x", 2)] },
            RecentMessages = new MemoryContextSection<Message> { Items = [recent] },
        };

        var edited = ContestedEvidenceEditor.Apply(context, ["Ana (cousin) manages the bakery."]);

        edited.EditedEvidence.Should().Equal("Ana (cousin) manages the bakery.");
        edited.RelevantFacts.Items.Should().BeEmpty();
        edited.RelevantMessages.Items.Should().BeEmpty();
        edited.WorkingMemoryBlock.Should().BeNull();
        edited.RecentMessages.Items.Should().Equal(recent);
    }

    [Fact]
    public void The_facts_block_comes_first_with_its_sources_and_only_it_and_the_turns_bring_sessions()
    {
        var context = new MemoryContext
        {
            SessionId = "now", AssembledAtUtc = Now, WorkingMemoryBlock = "### Profile\n- Name: Lee",
            RelevantEntities = new MemoryContextSection<Entity> { Items = [new Entity { EntityId = "e1", Name = "Ana Ruiz", Type = "PERSON", Description = "cousin", SourceMessageIds = ["m7"], Confidence = 0.9, CreatedAtUtc = Now }] },
            DueFacts = new MemoryContextSection<Fact> { Items = [F("due", "Ana", "has", "a birthday on Friday", "m8")] },
            RelevantFacts = new MemoryContextSection<Fact> { Items = [Bakery] },
            RelevantPreferences = new MemoryContextSection<Preference> { Items = [new Preference { PreferenceId = "p", Category = "food", PreferenceText = "Ana likes tea", SourceMessageIds = ["m6"], Confidence = 0.9, CreatedAtUtc = Now }] },
            RelevantMessages = new MemoryContextSection<Message> { Items = [M("m2", "s2", "Ana from my running club works at the city bank.", 20)] },
        };

        var lines = ContestedEvidenceEditor.Lines(context);

        // The profile block's lines as the prompt shows them (its heading too), and the entity as the prompt names it.
        lines.Select(l => l.Text).Should().Equal("Ana works at the bakery on Elm Street", "### Profile", "- Name: Lee",
            "Ana has a birthday on Friday", "Ana Ruiz (PERSON): cousin", "Ana likes tea",
            "[2026-12-04] Ana from my running club works at the city bank.");
        lines.Select(l => l.SourceMessageIds.Count).Should().Equal(1, 0, 0, 0, 0, 0, 1);
    }

    [Fact]
    public void The_question_names_are_its_capitalised_words_after_the_first_as_said()
    {
        ContestedEvidenceEditor.QuestionNames("Where did Ana go in Porto at Christmas? Ana said so.").Should().Equal("Ana", "Porto", "Christmas");
    }

    [Fact]
    public void A_name_said_possessively_is_the_name_and_other_apostrophes_stay()
    {
        ContestedEvidenceEditor.QuestionNames("Where does Ana's brother live, and James' sister, and Ana’s aunt O'Brien?")
            .Should().Equal("Ana", "James", "O'Brien");
        ContestedEvidenceEditor.QuestionWords("Where does Ana's brother live, with James' sister and Ana’s aunt O'Brien?")
            .Should().BeEquivalentTo(["ana", "james", "o'brien"]);
        ContestedEvidenceEditor.NameWords("Ana's").Should().BeEquivalentTo(["ana"]);
    }

    [Fact]
    public void A_fact_line_reads_as_the_prompt_shows_it_with_its_change_note_and_the_profile_keeps_its_headings()
    {
        var moved = F("moved", "Ana", "lives in", "Porto", "m9");
        var context = new MemoryContext
        {
            SessionId = "now", AssembledAtUtc = Now, WorkingMemoryBlock = "### Profile\nStable facts:\n- Ana lives in Porto",
            RelevantFacts = new MemoryContextSection<Fact> { Items = [moved] },
            RelevantEntities = new MemoryContextSection<Entity> { Items = [new Entity { EntityId = "e1", Name = "Ana Ruiz", Type = "PERSON", Confidence = 0.9, CreatedAtUtc = Now }] },
            Projection = new ProjectedContext
            {
                Annotations = new Dictionary<string, ProjectedItemAnnotation>(StringComparer.Ordinal)
                {
                    ["moved"] = new() { SupersessionNote = "(since 2026-05-01; previously Lisbon)" },
                    ["e1"] = new() { SourceDate = "said 2026-04-02" },
                },
            },
        };

        ContestedEvidenceEditor.Lines(context).Select(l => l.Text).Should().Equal(
            "Ana lives in Porto (since 2026-05-01; previously Lisbon)", "### Profile", "Stable facts:", "- Ana lives in Porto",
            "Ana Ruiz (PERSON) (said 2026-04-02)");
    }

    [Fact]
    public void The_data_shows_the_question_the_lines_and_the_sessions_in_order()
    {
        var data = ContestedEvidenceEditor.Data("Where does Ana work?",
            [new("Ana works at the bank", ["m2"])], [new("2026-12-01", ["Ana works at the bank."])]);

        data.Should().Be("Question: Where does Ana work?\n\nRecalled lines:\n- Ana works at the bank\n\nSessions:\n"
            + "Session 1 (2026-12-01):\n- Ana works at the bank.");
    }

    // ---- in recall ----

    [Fact]
    public async Task Off_by_default_nothing_is_read_or_asked_and_recall_is_unchanged()
    {
        _relevant = [Bakery, Bank];
        _people = [P("e1", "Ana Ruiz"), P("e2", "Ana")];
        ReaderSays("""{"lines": ["x"]}""");

        var context = await AskAsync(Question, RecallOptions.Default);

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("bakery", "bank");
        context.EditedEvidence.Should().BeEmpty();
        await _reader.DidNotReceiveWithAnyArgs().GetDecisionAsync(default!, default);
        await _longTerm.DidNotReceiveWithAnyArgs().GetPersonNamesPageAsync(default, default, default);
    }

    [Fact]
    public async Task On_a_question_naming_no_contested_person_asks_nothing()
    {
        _relevant = [Bakery];
        _people = [P("e1", "Ana Ruiz"), P("e3", "Bo Lind")];
        ReaderSays("""{"lines": ["x"]}""");

        var context = await AskAsync(Question, On);

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("bakery");
        context.EditedEvidence.Should().BeEmpty();
        await _reader.DidNotReceiveWithAnyArgs().GetDecisionAsync(default!, default);
    }

    [Fact]
    public async Task On_a_contested_name_the_written_lines_become_the_recalled_context()
    {
        _relevant = [Bakery, Bank];
        _people = [P("e1", "Ana Ruiz"), P("e2", "Ana")];
        ReaderSays("""{"lines": ["Ana, the cousin, now manages the bakery on Elm Street."]}""");

        var context = await AskAsync(Question, On);

        context.EditedEvidence.Should().Equal("Ana, the cousin, now manages the bakery on Elm Street.");
        context.RelevantFacts.Items.Should().BeEmpty();
        var asked = Asked();
        asked.SystemInstructions.Should().Be(ContestedEvidenceEditor.Instructions);
        asked.VerdictReply.Should().BeTrue();
        asked.DataJson.Should().StartWith("Question: " + Question)
            .And.Contain("- Ana works at the bakery on Elm Street")
            .And.Contain("- Ana works at the city bank")
            // the lines' sessions and the session found by name, in the order spoken, the owner's messages only
            .And.Contain("Session 1 (2026-11-24):\n- My cousin Ana started at the bakery on Elm Street.")
            .And.Contain("Session 2 (2026-12-04):\n- Ana from my running club works at the city bank.")
            .And.Contain("Session 3 (2026-12-19):\n- Ana, my cousin, now manages the bakery.")
            .And.NotContain("That sounds lovely.");
        await ((IOwnerPastMessageSearch)_shortTerm).Received(1).FindOwnerSessionsSayingAsync("owner", "now",
            Arg.Is<IReadOnlyCollection<string>>(w => w.SequenceEqual(new[] { "ana" })), ContestedEvidenceEditor.MaxNameSessions,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_sessions_said_by_name_include_a_stored_place_the_question_names_and_not_another_capitalised_word()
    {
        _relevant = [Bakery, Bank];
        _people = [P("e1", "Ana Ruiz"), P("e2", "Ana")];
        _longTerm.GetEntitiesByNameAsync("Porto", Arg.Any<bool>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Entity>>([new Entity { EntityId = "porto", Name = "Porto", Type = "LOCATION", Confidence = 0.9, CreatedAtUtc = Now }]));
        _longTerm.GetEntitiesByNameAsync("Christmas", Arg.Any<bool>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Entity>>([]));
        ReaderSays("""{"lines": ["Ana, the cousin, went to Porto."]}""");

        await AskAsync("Where did my cousin Ana go in Porto at Christmas?", On);

        await ((IOwnerPastMessageSearch)_shortTerm).Received(1).FindOwnerSessionsSayingAsync("owner", "now",
            Arg.Is<IReadOnlyCollection<string>>(w => w.SequenceEqual(new[] { "ana", "porto" })), ContestedEvidenceEditor.MaxNameSessions,
            Arg.Any<CancellationToken>());
        await _longTerm.DidNotReceive().GetEntitiesByNameAsync("Ana", Arg.Any<bool>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
    }

    // ---- EDITOR-ALLQ and EDITOR-HOP (opt-in scope and name hop) ----

    [Fact]
    public void The_hop_candidates_are_the_facts_capitalised_words_most_said_first_without_the_question_s_names()
    {
        ContestedEvidenceEditor.HopCandidates(
                ["Ana is married to Bob Lee", "Bob Lee works at Acme", "Ana's sister Cara-Mae visits Bob"],
                new HashSet<string>(StringComparer.Ordinal) { "ana" })
            .Should().Equal("Bob", "Lee", "Acme", "Cara-Mae");
        ContestedEvidenceEditor.HopCandidates(["the bakery on elm street"], new HashSet<string>()).Should().BeEmpty();
    }

    [Fact]
    public void Only_the_facts_block_lines_are_marked_as_facts()
    {
        var context = new MemoryContext
        {
            SessionId = "now", AssembledAtUtc = Now,
            RelevantFacts = new MemoryContextSection<Fact> { Items = [Bakery] },
            RelevantMessages = new MemoryContextSection<Message> { Items = [M("m5", "s5", "Bob came by.", 3)] },
        };

        ContestedEvidenceEditor.Lines(context).Select(l => l.Fact).Should().Equal(true, false);
    }

    [Fact]
    public async Task On_every_question_a_question_naming_no_contested_person_is_edited_too()
    {
        _relevant = [Bakery];
        _people = [P("e1", "Ana Ruiz"), P("e3", "Bo Lind")];
        ReaderSays("""{"lines": ["Ana works at the bakery on Elm Street."]}""");

        var context = await AskAsync(Question, On with { EvidenceEditorEveryQuestion = true });

        context.EditedEvidence.Should().Equal("Ana works at the bakery on Elm Street.");
        Asked().DataJson.Should().Contain("Session 1 (2026-11-24):\n- My cousin Ana started at the bakery on Elm Street.");
    }

    [Fact]
    public async Task On_every_question_a_question_with_no_name_is_edited_from_its_lines_sessions_without_a_name_search()
    {
        _relevant = [Bakery];
        _people = [P("e1", "Ana Ruiz")];
        ReaderSays("""{"lines": ["Ana works at the bakery on Elm Street."]}""");

        var context = await AskAsync("where do they work now?", On with { EvidenceEditorEveryQuestion = true });

        context.EditedEvidence.Should().Equal("Ana works at the bakery on Elm Street.");
        await ((IOwnerPastMessageSearch)_shortTerm).DidNotReceiveWithAnyArgs().FindOwnerSessionsSayingAsync(default!, default!, default!, default, default);
    }

    [Fact]
    public async Task The_name_hop_adds_the_sessions_of_a_stored_name_the_facts_say_and_the_question_does_not()
    {
        var married = F("married", "Ana", "is married to", "Bob", "m1");
        _relevant = [married, Bank];
        _people = [P("e1", "Ana Ruiz"), P("e2", "Ana"), P("e3", "Bob Lind")];
        _longTerm.GetEntitiesByNameAsync("Monday", Arg.Any<bool>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Entity>>([]));
        ((IOwnerPastMessageSearch)_shortTerm).FindOwnerSessionsSayingAsync(Arg.Any<string>(), Arg.Any<string>(),
                Arg.Is<IReadOnlyCollection<string>>(w => w.Contains("bob")), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(["s4", "s3", "s1"]));
        _messages.GetAllBySessionAsync("s4", Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Message>>([
            M("m10", "s4", "Bob just started at the harbour office.", 2),
        ]));
        ReaderSays("""{"lines": ["Ana's husband Bob works at the harbour office."]}""");

        await AskAsync("Where does Ana's husband work since Monday?", On with { EvidenceEditorEveryQuestion = true, EvidenceEditorNameHop = true });

        // the question's own names first, then one hop: Bob, a stored person the facts say; the sessions already shown stay once
        await ((IOwnerPastMessageSearch)_shortTerm).Received(1).FindOwnerSessionsSayingAsync("owner", "now",
            Arg.Is<IReadOnlyCollection<string>>(w => w.SequenceEqual(new[] { "bob" })), Arg.Any<int>(), Arg.Any<CancellationToken>());
        Asked().DataJson.Should().Contain("- Bob just started at the harbour office.")
            .And.Contain("- Ana, my cousin, now manages the bakery.");
        Asked().DataJson.Split("Session ").Length.Should().Be(1 + 4, "s1, s2, s3 and the hop's s4, each once");
    }

    [Fact]
    public async Task Without_the_name_hop_only_the_question_s_names_are_searched()
    {
        var married = F("married", "Ana", "is married to", "Bob", "m1");
        _relevant = [married, Bank];
        _people = [P("e1", "Ana Ruiz"), P("e2", "Ana"), P("e3", "Bob Lind")];
        ReaderSays("""{"lines": ["x"]}""");

        await AskAsync("Where does Ana's husband work?", On with { EvidenceEditorEveryQuestion = true });

        await ((IOwnerPastMessageSearch)_shortTerm).Received(1).FindOwnerSessionsSayingAsync("owner", "now",
            Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
        await ((IOwnerPastMessageSearch)_shortTerm).DidNotReceive().FindOwnerSessionsSayingAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Is<IReadOnlyCollection<string>>(w => w.Contains("bob")), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void The_scope_and_the_hop_are_off_by_default_and_outside_the_preset()
    {
        RecallOptions.Default.EvidenceEditorEveryQuestion.Should().BeFalse();
        RecallOptions.Default.EvidenceEditorNameHop.Should().BeFalse();
        RecallOptions.Default.WithMeasuredSelection().EvidenceEditorEveryQuestion.Should().BeFalse();
        RecallOptions.Default.WithMeasuredSelection().EvidenceEditorNameHop.Should().BeFalse();
    }

    [Fact]
    public async Task A_single_holder_whose_same_name_mention_was_refused_is_contested()
    {
        _relevant = [Bakery];
        _people = [P("e1", "Ana Ruiz")];
        _decisions.ListRefusedNameRecordsAsync(Arg.Any<IReadOnlyCollection<string>>(), "owner", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<UnresolvedMention>?>([new UnresolvedMention
            {
                Id = "u1", OwnerId = "owner", Said = "Ana", SaidCanonical = "ana", Origin = UnresolvedMention.RefusedOrigin,
                RefusalCode = "gated_different", CandidateIds = ["e1"],
            }]));
        ReaderSays("""{"lines": ["Ana works at the bakery on Elm Street."]}""");

        var context = await AskAsync(Question, On);

        context.EditedEvidence.Should().Equal("Ana works at the bakery on Elm Street.");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"lines": []}""")]
    [InlineData(null)]
    public async Task A_reply_with_no_readable_lines_keeps_the_context(string? reply)
    {
        _relevant = [Bakery, Bank];
        _people = [P("e1", "Ana Ruiz"), P("e2", "Ana")];
        ReaderSays(reply);

        var context = await AskAsync(Question, On);

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("bakery", "bank");
        context.EditedEvidence.Should().BeEmpty();
    }

    [Fact]
    public async Task A_failing_reader_keeps_the_context()
    {
        _relevant = [Bakery, Bank];
        _people = [P("e1", "Ana Ruiz"), P("e2", "Ana")];
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("down"));

        var context = await AskAsync(Question, On);

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("bakery", "bank");
        context.EditedEvidence.Should().BeEmpty();
    }

    [Fact]
    public async Task A_store_that_cannot_list_all_its_people_asks_nothing()
    {
        _relevant = [Bakery, Bank];
        _longTerm.GetPersonNamesPageAsync(Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PersonNamesPage { People = [P("e1", "Ana Ruiz"), P("e2", "Ana")], BoundReached = true }));
        ReaderSays("""{"lines": ["x"]}""");

        var context = await AskAsync(Question, On);

        context.EditedEvidence.Should().BeEmpty();
        await _reader.DidNotReceiveWithAnyArgs().GetDecisionAsync(default!, default);
    }

    [Fact]
    public async Task On_with_no_adjudicator_registered_recall_is_unchanged_and_one_warning_says_why()
    {
        _relevant = [Bakery, Bank];
        _people = [P("e1", "Ana Ruiz"), P("e2", "Ana")];
        var logger = new WarningCounter();
        var assembler = Assembler(withReader: false, logger);

        var first = await assembler.AssembleContextAsync(Request(Question, On), CancellationToken.None);
        await assembler.AssembleContextAsync(Request(Question, On), CancellationToken.None);

        first.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("bakery", "bank");
        logger.Warnings.Should().ContainSingle().Which.Should().Contain("ContestedEvidenceEditor");
    }

    // ---- rendering ----

    private static MemoryContext Edited() => new()
    {
        SessionId = "now", AssembledAtUtc = Now, EditedEvidence = ["Ana (cousin) manages the bakery.", "Ana started there in 2026."],
    };

    [Fact]
    public void The_agent_framework_renders_the_evidence_as_one_block_and_nothing_without_it()
    {
        var messages = MafTypeMapper.ToContextMessages(Edited(), new ContextFormatOptions()).Select(m => m.Text).ToList();
        var none = MafTypeMapper.ToContextMessages(Edited() with { EditedEvidence = [] }, new ContextFormatOptions()).Select(m => m.Text).ToList();

        messages.Should().ContainSingle(t => t.Contains("category=\"evidence\"")).Which.Should()
            .Contain("Evidence: Ana (cousin) manages the bakery.\nAna started there in 2026.");
        none.Should().NotContain(t => t.Contains("evidence"));
    }

    [Fact]
    public void The_core_formatter_renders_the_evidence_and_nothing_without_it()
    {
        // MemoryService counts the evidence lines among the items retrieved, so the formatter renders a recall whose only
        // content is the evidence.
        var on = MemoryContextFormatter.FormatRecallResult(new RecallResult { Context = Edited(), TotalItemsRetrieved = 2 });
        var off = MemoryContextFormatter.FormatRecallResult(new RecallResult { Context = Edited() with { EditedEvidence = [] }, TotalItemsRetrieved = 0 });

        on.Should().Contain("### Evidence").And.Contain("- Ana (cousin) manages the bakery.");
        off.Should().NotContain("Evidence");
    }

    [Fact]
    public void The_name_search_quotes_each_word_and_escapes_quotes()
    {
        // Each word also as said possessively: the index's analyzer keeps "Ana's" as one word.
        Neo4jMessageRepository.FulltextWords(["Ana", " ", "O\"Neil", "ana"]).Should().Be(
            "\"Ana\" OR \"Ana's\" OR \"Ana’s\" OR \"O\\\"Neil\" OR \"O\\\"Neil's\" OR \"O\\\"Neil’s\"");
        Neo4jMessageRepository.FulltextWords([]).Should().BeEmpty();
    }

    // ---- LINE-SOURCES (opt-in: each recalled line names the shown sessions it was said in) ----

    [Fact]
    public void With_line_sessions_each_line_names_the_shown_sessions_its_messages_are_in()
    {
        var data = ContestedEvidenceEditor.Data("Where does Ana work?",
            [new("Ana works at the bank", ["m2"]), new("Ana works at the bakery", ["m1", "m3"]), new("Ana is kind", ["m9"]),
             new("Ana likes tea", [])],
            [new("2026-11-01", ["Ana started at the bakery."], "s1"), new("2026-12-01", ["Ana works at the bank."], "s2")],
            new Dictionary<string, string> { ["m1"] = "s1", ["m2"] = "s2", ["m3"] = "s2", ["m9"] = "s9" });

        data.Should().Be("Question: Where does Ana work?\n\nRecalled lines:\n- Ana works at the bank (said in session 2)\n"
            + "- Ana works at the bakery (said in sessions 1, 2)\n- Ana is kind\n- Ana likes tea\n\nSessions:\n"
            + "Session 1 (2026-11-01):\n- Ana started at the bakery.\nSession 2 (2026-12-01):\n- Ana works at the bank.");
        ContestedEvidenceEditor.Data("Where does Ana work?", [new("Ana works at the bank", ["m2"])],
                [new("2026-12-01", ["Ana works at the bank."], "s2")])
            .Should().Be("Question: Where does Ana work?\n\nRecalled lines:\n- Ana works at the bank\n\nSessions:\n"
                + "Session 1 (2026-12-01):\n- Ana works at the bank.");
    }

    [Fact]
    public async Task With_line_sessions_on_the_editor_is_told_each_line_s_session_and_to_read_it()
    {
        _relevant = [Bakery, Bank];
        _people = [P("e1", "Ana Ruiz"), P("e2", "Ana")];
        ReaderSays("""{"lines": ["x"]}""");

        await AskAsync(Question, On with { EvidenceEditorLineSessions = true });

        var asked = Asked();
        asked.SystemInstructions.Should().Be(ContestedEvidenceEditor.InstructionsWithLineSessions)
            .And.StartWith(ContestedEvidenceEditor.Instructions.TrimEnd());
        asked.DataJson.Should().Contain("- Ana works at the bakery on Elm Street (said in session 1)")
            .And.Contain("- Ana works at the city bank (said in session 2)")
            .And.Contain("Session 3 (2026-12-19):\n- Ana, my cousin, now manages the bakery.");
    }

    [Fact]
    public async Task Without_line_sessions_the_request_is_as_before()
    {
        _relevant = [Bakery, Bank];
        _people = [P("e1", "Ana Ruiz"), P("e2", "Ana")];
        ReaderSays("""{"lines": ["x"]}""");

        await AskAsync(Question, On);

        Asked().SystemInstructions.Should().Be(ContestedEvidenceEditor.Instructions);
        Asked().DataJson.Should().NotContain("(said in");
        RecallOptions.Default.EvidenceEditorLineSessions.Should().BeFalse();
        RecallOptions.Default.WithMeasuredSelection().EvidenceEditorLineSessions.Should().BeFalse();
    }

    // ---- HOP-RANK (opt-in: the hop's sessions ranked by the question, not by date) ----

    [Fact]
    public void The_rank_words_are_the_question_s_content_words_without_its_names_or_function_words()
    {
        ContestedEvidenceEditor.RankWords("Where does my sister's husband work these days?")
            .Should().Equal("sister's", "husband", "work", "these", "days");
        // a name the question says, also said possessively, is the hop's to search, not a rank word
        ContestedEvidenceEditor.RankWords("Where did Ana's husband BOB work, and with whom?").Should().Equal("husband", "work");
        ContestedEvidenceEditor.RankWords("Who is it?").Should().BeEmpty();
    }

    [Fact]
    public async Task The_ranked_hop_asks_for_the_hop_name_s_sessions_ranked_by_the_question_s_words()
    {
        var married = F("married", "Ana", "is married to", "Bob", "m1");
        _relevant = [married, Bank];
        _people = [P("e1", "Ana Ruiz"), P("e2", "Ana"), P("e3", "Bob Lind")];
        ((IOwnerPastMessageSearch)_shortTerm).FindOwnerSessionsSayingRankedAsync(Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(["s5", "s1"]));
        _messages.GetAllBySessionAsync("s5", Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Message>>([
            M("m11", "s5", "Bob's new job at the harbour office is going well.", 40),
        ]));
        ReaderSays("""{"lines": ["Ana's husband Bob works at the harbour office."]}""");

        await AskAsync("Where does Ana's husband work?",
            On with { EvidenceEditorEveryQuestion = true, EvidenceEditorNameHop = true, EvidenceEditorHopByQuestion = true });

        await ((IOwnerPastMessageSearch)_shortTerm).Received(1).FindOwnerSessionsSayingRankedAsync("owner", "now",
            Arg.Is<IReadOnlyCollection<string>>(w => w.SequenceEqual(new[] { "bob" })),
            Arg.Is<IReadOnlyCollection<string>>(w => w.SequenceEqual(new[] { "husband", "work" })), Arg.Any<int>(), Arg.Any<CancellationToken>());
        await ((IOwnerPastMessageSearch)_shortTerm).DidNotReceive().FindOwnerSessionsSayingAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Is<IReadOnlyCollection<string>>(w => w.Contains("bob")), Arg.Any<int>(), Arg.Any<CancellationToken>());
        Asked().DataJson.Should().Contain("- Bob's new job at the harbour office is going well.");
    }

    [Fact]
    public async Task Without_the_ranked_hop_the_hop_s_sessions_are_the_most_recent()
    {
        var married = F("married", "Ana", "is married to", "Bob", "m1");
        _relevant = [married, Bank];
        _people = [P("e1", "Ana Ruiz"), P("e2", "Ana"), P("e3", "Bob Lind")];
        ReaderSays("""{"lines": ["x"]}""");

        await AskAsync("Where does Ana's husband work?", On with { EvidenceEditorEveryQuestion = true, EvidenceEditorNameHop = true });

        await ((IOwnerPastMessageSearch)_shortTerm).Received(1).FindOwnerSessionsSayingAsync("owner", "now",
            Arg.Is<IReadOnlyCollection<string>>(w => w.SequenceEqual(new[] { "bob" })), Arg.Any<int>(), Arg.Any<CancellationToken>());
        await ((IOwnerPastMessageSearch)_shortTerm).DidNotReceiveWithAnyArgs().FindOwnerSessionsSayingRankedAsync(
            default!, default!, default!, default!, default, default);
    }

    [Fact]
    public void The_ranked_hop_is_off_by_default_and_outside_the_preset()
    {
        RecallOptions.Default.EvidenceEditorHopByQuestion.Should().BeFalse();
        RecallOptions.Default.WithMeasuredSelection().EvidenceEditorHopByQuestion.Should().BeFalse();
    }

    [Fact]
    public async Task A_backend_that_cannot_rank_falls_back_to_the_most_recent_sessions()
    {
        IOwnerPastMessageSearch plain = new NewestOnly();

        (await plain.FindOwnerSessionsSayingRankedAsync("owner", "now", ["bob"], ["husband"], 3)).Should().Equal("n1", "n2");
    }

    private sealed class NewestOnly : IOwnerPastMessageSearch
    {
        public Task<IReadOnlyList<(Message Message, double Score, bool Corrected)>> SearchOwnerPastMessagesAsync(string ownerId,
            string currentSessionId, float[] queryEmbedding, int limit, double minScore, DateTimeOffset? asOfUtc,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>> FindOwnerSessionsSayingAsync(string ownerId, string currentSessionId,
            IReadOnlyCollection<string> words, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["n1", "n2"]);
    }

    [Fact]
    public void The_ranked_search_requires_a_hop_name_and_lets_the_rank_words_score()
    {
        // The names' clause is required and nearly weightless, so a message's score is its rank words'; each rank word quoted.
        Neo4jMessageRepository.FulltextRanked(["Bob"], ["husband", "o\"k"]).Should().Be(
            "+(\"Bob\" OR \"Bob's\" OR \"Bob’s\")^0.0001 \"husband\" \"o\\\"k\"");
        Neo4jMessageRepository.FulltextRanked(["Bob"], []).Should().Be("+(\"Bob\" OR \"Bob's\" OR \"Bob’s\")^0.0001");
        Neo4jMessageRepository.FulltextRanked([], ["husband"]).Should().BeEmpty();
    }

    private sealed class WarningCounter : ILogger<MemoryContextAssembler>
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }
}
