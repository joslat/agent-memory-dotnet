using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace AgentMemory.Tests.Unit.Services;

/// <summary>
/// REFERENT-LANE (<see cref="RecallOptions.FactSelectionReferentLane"/>, strategy iteration 415): with the fact selection reader
/// on and an owner, one pick-only call reads the owner's lines about the owner and says whom the question refers to; when the
/// question does not name that one, their facts the reader's pool lacks follow the pool, with "about", and the reader chooses
/// among both. Off, without an owner, gated, or on any failure: the reader's request and the facts are exactly as before.
/// </summary>
public sealed class FactSelectionReferentLaneTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);
    private const string Owner = "alice";
    private const string Question = "Where does my sister work now?";
    private const string Anchored = """{"refs":[{"said":"my sister","is":[1],"maybe":[]}]}""";

    private readonly IShortTermMemoryService _chat = Substitute.For<IShortTermMemoryService>();
    private readonly ILongTermMemoryService _longTerm = Substitute.For<ILongTermMemoryService>();
    private readonly IReasoningMemoryService _reasoning = Substitute.For<IReasoningMemoryService>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly TimeProvider _clock = Substitute.For<TimeProvider>();
    private readonly IIdentityAdjudicator _judge = Substitute.For<IIdentityAdjudicator>();
    private readonly List<IdentityAdjudicationRequest> _requests = [];
    private readonly float[] _queryEmbedding = [0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f, 0.8f];
    private IReadOnlyList<Fact> _expansion = [];
    private string? _anchorReply = Anchored;
    private string _readerReply = """{"use":[2],"other":[]}""";
    private Func<IdentityAdjudicationRequest, string?> _answer;

    private static Fact T(string id, string subject, string predicate, string @object, int day = 1) => new()
    {
        FactId = id, Subject = subject, Predicate = predicate, Object = @object, Confidence = 0.9, OwnerId = Owner,
        CreatedAtUtc = Now.AddDays(-40 + day),
    };

    private static Fact P(int i) => T($"f{i}", $"Person {i}", "plays", $"game {i}");

    // The fact search's pool: f6 already names the referent.
    private readonly Fact[] _pool = [P(1), P(2), P(3), P(4), P(5), T("f6", "Marta Ruiz", "likes", "jazz")];

    // The owner read's rows ("user" anywhere in a subject or object), in the store's order.
    private IReadOnlyList<Fact> _ownerRows =
    [
        T("o1", "user", "has sister", "Marta Ruiz", 1),
        T("o2", "user", "lives in", "Lisbon", 2),
        T("o3", "Ana", "moderates", "the superuser forum", 3),
        T("o4", "user's brother", "is called", "Leo Gil", 4),
        T("o5", "user", "has sister", "Marta Ruiz", 5),
    ];

    // The referent read's rows (her names anywhere in a subject or object), closest to the question first.
    private IReadOnlyList<Fact> _laneRows =
    [
        T("l1", "Marta Ruiz", "works at", "Hospital Santa Maria", 6),
        T("x6", "Marta Ruiz", "likes", "jazz", 7),
        T("l2", "Martalina", "sings", "fado", 8),
        T("l3", "Marta Ruiz", "studied", "nursing", 9) with { InvalidatedAtUtc = Now.AddDays(-2) },
        T("l4", "Marta Ruiz", "worked at", "Clinica Norte", 10) with { ValidUntil = Now.AddDays(-1) },
        T("l5", "Tomas Gil", "is married to", "Marta Ruiz", 11),
        T("l6", "Marta Ruiz", "lives in", "Porto", 12),
    ];

    public FactSelectionReferentLaneTests()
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
        _longTerm.GetFactsSharingAliasedEntitiesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(_expansion));
        _longTerm.GetEntitiesByNameAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Entity>>([]));
        _longTerm.FindOwnerFactsMentioningAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<float[]?>(), Arg.Any<IReadOnlyCollection<string>>(),
                Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(call.ArgAt<float[]?>(1) is null ? _ownerRows : _laneRows));
        _reasoning.SearchSimilarTracesAsync(Arg.Any<float[]>(), Arg.Any<bool?>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ReasoningTrace>>([]));
        _answer = r => r.SystemInstructions == ReferentLane.AnchorInstructions ? _anchorReply : _readerReply;
        _judge.GetDecisionAsync(Arg.Do<IdentityAdjudicationRequest>(r => _requests.Add(r)), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(_answer(call.Arg<IdentityAdjudicationRequest>())));
    }

    private static RecallOptions Plain => RecallOptions.Default with
    {
        FactSelectionReader = true, FactSelectionPicksOnly = true, FactRerankPool = 6, MaxFacts = 3,
        Scope = MemoryScope.For(Owner, false),
    };

    private static RecallOptions On => Plain with { FactSelectionReferentLane = 10 };

    private Task<MemoryContext> AskAsync(RecallOptions options, string question = Question, string? owner = Owner) =>
        new MemoryContextAssembler(_chat, _longTerm, _reasoning, null, _embeddings, _clock,
                Options.Create(new MemoryOptions()), NullLogger<MemoryContextAssembler>.Instance,
                new DefaultMemoryIsolationPolicy(Options.Create(new MemoryOptions().Isolation), NullLogger<DefaultMemoryIsolationPolicy>.Instance),
                rankingContext: null, truncationStrategies: null, rerankers: null, projectionFeatures: null, workingMemory: null,
                lineJudge: _judge)
            .AssembleContextAsync(new RecallRequest
            {
                SessionId = "ask", UserId = owner, Query = question, Question = question, QueryEmbedding = _queryEmbedding, Options = options,
            }, CancellationToken.None);

    private IdentityAdjudicationRequest[] Anchors => [.. _requests.Where(r => r.SystemInstructions == ReferentLane.AnchorInstructions)];

    private IdentityAdjudicationRequest[] Reads => [.. _requests.Where(r => r.SystemInstructions != ReferentLane.AnchorInstructions)];

    private static string[] Lines(IdentityAdjudicationRequest request)
    {
        using var data = JsonDocument.Parse(request.DataJson);
        return [.. data.RootElement.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("text").GetString()!)];
    }

    /// <summary>The reader's data as it was before the option existed, byte for byte.</summary>
    private string PlainData(string question = Question) =>
        "{\"question\":" + JsonSerializer.Serialize(question) + ",\"lines\":["
        + string.Join(",", _pool.Select((f, i) => "{\"n\":" + (i + 1) + ",\"text\":" + JsonSerializer.Serialize($"{f.Subject} {f.Predicate} {f.Object}") + "}"))
        + "]}";

    private void ShouldReadAsWithoutIt(string question = Question)
    {
        var read = Reads.Should().ContainSingle().Which;
        read.SystemInstructions.Should().Be(FactSelectionReader.Instructions);
        read.DataJson.Should().Be(PlainData(question));
        read.MaxOutputTokens.Should().Be(FactSelectionReader.OutputTokens);
    }

    private Task LaneReads(int count) => _longTerm.Received(count).FindOwnerFactsMentioningAsync(Arg.Any<IReadOnlyCollection<string>>(),
        Arg.Is<float[]?>(e => e != null), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<DateTimeOffset>(),
        Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>());

    [Fact]
    public async Task Off_by_default_nothing_more_is_read_or_asked_and_the_readers_request_is_as_before()
    {
        RecallOptions.Default.FactSelectionReferentLane.Should().Be(0, "REFERENT-LANE is opt-in until a sealed read");

        var context = await AskAsync(Plain);

        _requests.Should().ContainSingle();
        ShouldReadAsWithoutIt();
        await _longTerm.DidNotReceiveWithAnyArgs().FindOwnerFactsMentioningAsync(default!, default, default!, default, default, default!, default);
        await _longTerm.DidNotReceiveWithAnyArgs().GetEntitiesByNameAsync(default!, default, default, default);
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2");
    }

    [Fact]
    public async Task Without_an_owner_or_without_the_reader_it_is_off()
    {
        await AskAsync(On with { Scope = null }, owner: null);

        ShouldReadAsWithoutIt();
        _requests.Clear();

        await AskAsync(On with { FactSelectionReader = false });

        _requests.Should().BeEmpty();
        await _longTerm.DidNotReceiveWithAnyArgs().FindOwnerFactsMentioningAsync(default!, default, default!, default, default, default!, default);
    }

    [Fact]
    public async Task On_the_anchor_reads_the_owners_live_lines_about_the_owner_each_text_once_in_store_order()
    {
        _ownerRows = [.. _ownerRows, T("o6", "user", "had sister", "Old Name", 6) with { InvalidatedAtUtc = Now.AddDays(-3) }];

        await AskAsync(On);

        await _longTerm.Received(1).FindOwnerFactsMentioningAsync(
            Arg.Is<IReadOnlyCollection<string>>(n => n.SequenceEqual(new[] { "user" })), Arg.Is<float[]?>(e => e == null),
            Arg.Is<IReadOnlyCollection<string>>(x => x.Count == 0), Arg.Is(2 * RecallOptions.MaxReferentLaneOwnerLines), Arg.Is(Now),
            Arg.Is<MemoryScope>(s => s.OwnerId == Owner), Arg.Any<CancellationToken>());
        var anchor = Anchors.Should().ContainSingle().Which;
        anchor.MaxOutputTokens.Should().Be(800);
        anchor.VerdictReply.Should().BeTrue();
        Lines(anchor).Should().Equal("user has sister Marta Ruiz", "user lives in Lisbon", "user's brother is called Leo Gil");
        JsonDocument.Parse(anchor.DataJson).RootElement.GetProperty("question").GetString().Should().Be(Question);
        _requests[0].Should().BeSameAs(anchor, "the anchor is asked before the reader");
    }

    [Fact]
    public async Task On_the_referents_facts_the_pool_lacks_follow_the_pool_and_the_reader_is_told_whom_the_question_means()
    {
        await AskAsync(On);

        var read = Reads.Should().ContainSingle().Which;
        var lines = Lines(read);
        lines.Should().HaveCount(9);
        lines[..6].Should().Equal(_pool.Select(f => $"{f.Subject} {f.Predicate} {f.Object}"));
        lines[6..].Should().Equal("Marta Ruiz works at Hospital Santa Maria", "Tomas Gil is married to Marta Ruiz", "Marta Ruiz lives in Porto");
        using var data = JsonDocument.Parse(read.DataJson);
        data.RootElement.GetProperty("about").GetRawText().Should().Be("""[{"said":"my sister","is":["marta ruiz"]}]""");
        read.SystemInstructions.Should().Be(ReferentLane.WithAbout(FactSelectionReader.Instructions));
        read.SystemInstructions.Should().Contain(ReferentLane.About + " Answer with JSON only");
        read.SystemInstructions.Replace(ReferentLane.About + " ", "", StringComparison.Ordinal).Should().Be(FactSelectionReader.Instructions);
    }

    [Fact]
    public async Task The_lane_leaves_out_what_the_pool_holds_closed_and_ended_facts_and_names_held_only_inside_a_word()
    {
        await AskAsync(On);

        await _longTerm.Received(1).FindOwnerFactsMentioningAsync(
            Arg.Is<IReadOnlyCollection<string>>(n => n.Contains("marta ruiz") && n.Contains("marta") && !n.Contains("user")),
            Arg.Is(_queryEmbedding), Arg.Is<IReadOnlyCollection<string>>(x => x.SequenceEqual(new[] { "f1", "f2", "f3", "f4", "f5", "f6" })),
            Arg.Is(80), Arg.Is(Now), Arg.Is<MemoryScope>(s => s.OwnerId == Owner), Arg.Any<CancellationToken>());
        var added = Lines(Reads.Single())[6..];
        added.Should().NotContain(["Marta Ruiz likes jazz", "Martalina sings fado", "Marta Ruiz studied nursing", "Marta Ruiz worked at Clinica Norte"]);
    }

    [Fact]
    public async Task The_lane_keeps_the_option_s_value_of_the_closest()
    {
        await AskAsync(On with { FactSelectionReferentLane = 2 });

        Lines(Reads.Single())[6..].Should().Equal("Marta Ruiz works at Hospital Santa Maria", "Tomas Gil is married to Marta Ruiz");
        await _longTerm.Received(1).FindOwnerFactsMentioningAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Is(_queryEmbedding),
            Arg.Any<IReadOnlyCollection<string>>(), Arg.Is(48), Arg.Is(Now), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_picked_lane_fact_reaches_the_facts_as_any_pick()
    {
        _readerReply = """{"use":[7,2],"other":[]}""";

        var context = await AskAsync(On);

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("l1", "f2");
    }

    [Fact]
    public async Task Without_picks_only_the_fill_is_the_pools_and_never_a_lane_fact_the_reader_did_not_pick()
    {
        _readerReply = """{"use":[8],"other":[]}""";

        // A pool smaller than the facts kept: the fill would reach the lane's lines after it.
        var context = await AskAsync(On with { FactSelectionPicksOnly = false, MaxFacts = 8, FactRerankPool = 12 });

        Lines(Reads.Single()).Should().HaveCount(9);
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("l5", "f1", "f2", "f3", "f4", "f5", "f6");
    }

    [Fact]
    public async Task When_the_question_names_the_referent_the_gate_leaves_the_reader_as_without_it()
    {
        const string named = "Where does Marta work now?";

        await AskAsync(On, named);

        Anchors.Should().ContainSingle();
        ShouldReadAsWithoutIt(named);
        await LaneReads(0);
    }

    [Fact]
    public async Task A_stored_alias_of_the_referent_is_a_name_the_gate_and_the_lane_read_know_too()
    {
        _longTerm.GetEntitiesByNameAsync(Arg.Is("Marta Ruiz"), Arg.Is(false), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Entity>>([new Entity
            {
                EntityId = "e1", Name = "Marta Ruiz", Type = "PERSON", Confidence = 0.9, Aliases = ["Tita"], CreatedAtUtc = Now,
            }]));

        await AskAsync(On, "Where does Tita work now?");

        ShouldReadAsWithoutIt("Where does Tita work now?");
        _requests.Clear();

        await AskAsync(On);

        await _longTerm.Received(1).FindOwnerFactsMentioningAsync(Arg.Is<IReadOnlyCollection<string>>(n => n.Contains("tita")),
            Arg.Is(_queryEmbedding), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_name_the_owner_gave_means_the_owner_and_is_never_a_referents_name()
    {
        _ownerRows = [T("n1", "user", "is named", "Alice Moreau", 1)];
        _longTerm.FindOwnerFactsMentioningAsync(Arg.Is<IReadOnlyCollection<string>>(n => n.Contains("alice moreau")), Arg.Is<float[]?>(e => e == null),
                Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Fact>>(
            [
                T("n2", "Alice Moreau", "has sister", "Marta Ruiz", 2),
                T("n3", "Alice Moreau and Marta Ruiz", "visited", "Porto", 3),
            ]));

        await AskAsync(On);

        Lines(Anchors.Single()).Should().Equal("user is named Alice Moreau", "Alice Moreau has sister Marta Ruiz");
        await _longTerm.Received(1).FindOwnerFactsMentioningAsync(
            Arg.Is<IReadOnlyCollection<string>>(n => n.Contains("alice") && n.Contains("moreau") && !n.Contains("user")), Arg.Is<float[]?>(e => e == null),
            Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>());

        // The anchor picks the owner's own naming line and the sister's: only her names are forms.
        _requests.Clear();
        _anchorReply = """{"refs":[{"said":"my sister","is":[1,2]}]}""";
        await AskAsync(On);
        await _longTerm.Received(1).FindOwnerFactsMentioningAsync(
            Arg.Is<IReadOnlyCollection<string>>(n => n.Contains("marta ruiz") && !n.Contains("alice") && !n.Contains("moreau")),
            Arg.Is<float[]?>(e => e != null), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"refs":[{"said":"my sister","is":[42],"maybe":["1"]}]}""")]
    [InlineData("""{"refs":[]}""")]
    [InlineData(null)]
    public async Task An_anchor_reply_that_names_nobody_leaves_the_reader_as_without_it(string? reply)
    {
        _anchorReply = reply;

        await AskAsync(On);

        ShouldReadAsWithoutIt();
        await LaneReads(0);
    }

    [Fact]
    public async Task A_failing_owner_read_a_store_that_cannot_read_by_name_or_a_failing_call_leave_the_reader_as_without_it()
    {
        _longTerm.FindOwnerFactsMentioningAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Is<float[]?>(e => e == null), Arg.Any<IReadOnlyCollection<string>>(),
                Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("store down"));
        var context = await AskAsync(On);
        ShouldReadAsWithoutIt();
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2");
        _requests.Clear();

        _longTerm.FindOwnerFactsMentioningAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Is<float[]?>(e => e == null), Arg.Any<IReadOnlyCollection<string>>(),
                Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new NotSupportedException());
        await AskAsync(On);
        ShouldReadAsWithoutIt();
        _requests.Clear();

        _longTerm.FindOwnerFactsMentioningAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Is<float[]?>(e => e == null), Arg.Any<IReadOnlyCollection<string>>(),
                Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(_ownerRows));
        _longTerm.FindOwnerFactsMentioningAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Is<float[]?>(e => e != null),
                Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("store down"));
        await AskAsync(On);
        ShouldReadAsWithoutIt();
        _requests.Clear();

        _answer = r => r.SystemInstructions == ReferentLane.AnchorInstructions ? throw new InvalidOperationException("model down") : _readerReply;
        context = await AskAsync(On);
        Anchors.Should().ContainSingle();
        ShouldReadAsWithoutIt();
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2");
    }

    [Fact]
    public async Task A_latency_budget_that_ends_while_the_owner_read_runs_leaves_the_reader_as_without_it()
    {
        var never = new TaskCompletionSource<IReadOnlyList<Fact>>();
        _longTerm.FindOwnerFactsMentioningAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Is<float[]?>(e => e == null), Arg.Any<IReadOnlyCollection<string>>(),
                Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .Returns(never.Task);

        await AskAsync(On with { LatencyBudget = TimeSpan.FromMilliseconds(1500) });

        Anchors.Should().BeEmpty();
        ShouldReadAsWithoutIt();
    }

    [Fact]
    public void The_anchor_and_about_texts_are_the_pilots_verbatim()
    {
        ReferentLane.AnchorInstructions.Should().Be(
            """You find whom ONE question refers to. You get a question the user asks their assistant and numbered lines: facts the user stated about people and things in their life. For each person or thing the question refers to, by name or by their relation to the user, give the numbers of the lines that say who it is: "is" when the lines settle it, "maybe" when two or more could be meant. Refer to nobody the question does not mean. Pick only; write no names. Answer with JSON only: {"refs": [{"said": "<the question's words>", "is": [n], "maybe": [n]}]}""");
        ReferentLane.About.Should().Be(
            """The data may hold "about": whom the question's words refer to, as the user's own facts settle it. Use it to recognise lines about that one, and leave out lines about anyone else of the same name.""");
    }

    [Theory]
    [InlineData("user", "has sister", "Marta Ruiz", "marta ruiz|marta")]
    [InlineData("Theo", "is brother of", "user", "theo")]
    [InlineData("user's sister", "is married to", "Tomás Gil", "tomas gil|tomas")]
    [InlineData("user", "works with", "Jo and Li", "jo li")]
    [InlineData("user", "lives in", "a flat in town", "")]
    [InlineData("Ana", "met", "Leo at work", "ana|leo")]
    public void A_lines_forms_are_its_referent_ends_capitalised_words_and_first_word(string subject, string predicate, string @object, string expected)
    {
        var owner = new ReferentLane.Owner();
        var line = T("x", subject, predicate, @object);

        var forms = ReferentLane.Forms(ReferentLane.Names(line, owner), owner, new Dictionary<string, IReadOnlyList<string>>());

        string.Join("|", forms.Select(f => f.Form)).Should().Be(expected);
    }

    [Fact]
    public void A_form_is_held_only_as_whole_words_folded()
    {
        ReferentLane.HoldsForm("Where does Tomás work?", ["tomas"]).Should().BeTrue();
        ReferentLane.HoldsForm("Where does Tomasz work?", ["tomas"]).Should().BeFalse();
        ReferentLane.HoldsForm("Marta Ruiz's job", ["marta ruiz"]).Should().BeTrue();
        new ReferentLane.Owner().Is("User’s sister").Should().BeTrue();
        new ReferentLane.Owner().Is("users").Should().BeFalse();
    }

    [Fact]
    public async Task Limit_with_more_owner_lines_than_the_cap_the_lane_is_shown_the_oldest_and_never_the_newest()
    {
        // LANE-CAP (review 11 section 2.4 row 3): 500 owner lines in the store's order, oldest first. On the recorded v21s D and
        // v20s D stores the main owner had about 320 to 350 such lines, and 600 of 750 and 950 of 950 lane calls were at the cap.
        _ownerRows = [.. Enumerable.Range(1, 500).Select(i => T($"o{i}", "user", "knows", $"Person{i:000} Example", i % 39 + 1))];

        await AskAsync(On);

        var shown = Lines(Anchors.Should().ContainSingle().Which);
        shown.Should().HaveCount(RecallOptions.MaxReferentLaneOwnerLines);
        shown.First().Should().Be("user knows Person001 Example");
        shown.Last().Should().Be($"user knows Person{RecallOptions.MaxReferentLaneOwnerLines:000} Example");
        shown.Should().NotContain("user knows Person500 Example", "the newest lines are past the cap");
    }
}
