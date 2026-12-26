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
using NSubstitute.Core;
using NSubstitute.ExceptionExtensions;

namespace AgentMemory.Tests.Unit.Services;

/// <summary>
/// RELATION-ANCHOR (<see cref="RecallOptions.FactSelectionRelationAnchor"/>, architecture review 4, <c>rp_pilot.py</c>
/// ASK-SELECT 2 arm a): with the fact selection reader on and an owner, the owner's relation lines (the owner and a name, or
/// two names) are read beside the fact search, closest to the question first; one pick-only call says whom the question
/// refers to, with no gate; the strict facts of the picked lines' ends (bound to that one, or naming a name only one person
/// holds) that the reader's pool and the lane lack follow them, ten a line and thirty in all, with "about". Off, without an
/// owner, or on any failure: the reader's request and the facts are exactly as before.
/// </summary>
public sealed class FactSelectionRelationAnchorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);
    private const string Owner = "alice";
    private const string Question = "Where does my sister's husband work?";

    private readonly IShortTermMemoryService _chat = Substitute.For<IShortTermMemoryService>();
    private readonly ILongTermMemoryService _longTerm = Substitute.For<ILongTermMemoryService>();
    private readonly IReasoningMemoryService _reasoning = Substitute.For<IReasoningMemoryService>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly TimeProvider _clock = Substitute.For<TimeProvider>();
    private readonly IIdentityAdjudicator _judge = Substitute.For<IIdentityAdjudicator>();
    private readonly List<IdentityAdjudicationRequest> _requests = [];
    private readonly float[] _queryEmbedding = [0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f, 0.8f];
    private IReadOnlyList<Fact> _expansion = [];
    private string? _relationReply = """{"refs":[{"said":"my sister's husband","is":[1]},{"said":"my sister","is":[2]}]}""";
    private string? _laneReply = """{"refs":[{"said":"my sister","is":[1]},{"said":"my brother","is":[3]}]}""";
    private string _readerReply = """{"use":[2],"other":[]}""";
    private Func<IdentityAdjudicationRequest, string?> _answer;

    private static Fact T(string id, string subject, string predicate, string @object, int day = 1) => new()
    {
        FactId = id, Subject = subject, Predicate = predicate, Object = @object, Confidence = 0.9, OwnerId = Owner,
        CreatedAtUtc = Now.AddDays(-40 + day),
    };

    private static Fact P(int i) => T($"f{i}", $"Person {i}", "plays", $"game {i}");

    private static string Text(Fact f) => $"{f.Subject} {f.Predicate} {f.Object}";

    private static Entity E(string id, string name) => new() { EntityId = id, Name = name, Type = "PERSON", Confidence = 0.9, CreatedAtUtc = Now };

    // The fact search's pool: f6 is one of the sister's facts already.
    private readonly Fact[] _pool = [P(1), P(2), P(3), P(4), P(5), T("f6", "Marta Ruiz", "likes", "jazz")];

    // The first relation read ("user" anywhere in a subject or object), closest to the question first.
    private IReadOnlyList<Fact> _userRows =
    [
        T("r1", "user", "has sister", "Marta Ruiz", 1),
        T("r2", "user", "lives in", "a flat in town", 2),
        T("r3", "user", "works with", "Jo", 3),
        T("r4", "user's brother", "is called", "Leo Gil", 4),
        T("r5", "user", "has sister", "Marta Ruiz", 5),
        T("r6", "user", "had sister", "Old Name", 6) with { InvalidatedAtUtc = Now.AddDays(-3) },
    ];

    // The relation read (every live fact of the owner, no name filter), closest first.
    private IReadOnlyList<Fact> _relationRows =
    [
        T("c1", "Tomas Gilabert", "is married to", "Marta Ruiz", 7),
        T("r1", "user", "has sister", "Marta Ruiz", 1),
        T("x1", "Marta Ruiz", "likes", "jazz", 8),
        T("x2", "the flat", "has", "two rooms", 9),
        T("r2", "user", "lives in", "a flat in town", 2),
        T("r4", "user's brother", "is called", "Leo Gil", 4),
        T("r5", "user", "has sister", "Marta Ruiz", 5),
    ];

    // The strict evidence read (the picked lines' names and their people's names), closest first.
    private IReadOnlyList<Fact> _evidenceRows =
    [
        T("v1", "Tomás Gilabert", "works at", "Porto Port", 10),
        T("b1", "Tomas", "plays", "chess", 11),
        T("v3", "Tomas Lee", "lives in", "Faro", 12),
        T("v4", "Tomas", "sings", "fado", 13),
        T("v5", "Marta Ruiz", "works at", "Hospital Santa Maria", 14),
        T("v6", "Marta Ruiz", "likes", "jazz", 15),
    ];

    // The referent lane's own rows: its owner read (no embedding) and its referent read.
    private IReadOnlyList<Fact> _laneOwnerRows =
    [
        T("o1", "user", "has sister", "Marta Ruiz", 1),
        T("o2", "user", "lives in", "Lisbon", 2),
        T("o3", "user's brother", "is called", "Leo Gil", 3),
    ];

    private IReadOnlyList<Fact> _laneRows =
    [
        T("l1", "Marta Ruiz", "works at", "Hospital Santa Maria", 16),
        T("l7", "Leo Gil", "lives in", "Braga", 17),
    ];

    // Identity: the husband's line is bound to him and to her; her line to her.
    private IReadOnlyList<RecalledItemEntity> _bindings =
    [
        new() { ItemId = "c1", Entity = E("e-tomas", "Tomás Gilabert"), KeptNames = ["Tomas Gilabert"] },
        new() { ItemId = "c1", Entity = E("e-marta", "Marta Ruiz") },
        new() { ItemId = "r1", Entity = E("e-marta", "Marta Ruiz") },
    ];

    // Two people hold the first name "Tomás": it is nobody's alone.
    private PersonNamesPage _people = new()
    {
        People =
        [
            new PersonIdentity { EntityId = "e-lee", Surfaces = ["Tomás Lee"], Confirmed = false },
            new PersonIdentity { EntityId = "e-marta", Surfaces = ["Marta Ruiz"], Confirmed = false },
            new PersonIdentity { EntityId = "e-tomas", Surfaces = ["Tomás Gilabert", "Tomas Gilabert"], Confirmed = false },
        ],
    };

    // The facts bound to each person (newest first); "Mr G coaches rowing" names none of his names.
    private readonly Dictionary<string, IReadOnlyList<Fact>> _bound = new(StringComparer.Ordinal)
    {
        ["e-tomas"] = [T("b2", "Mr G", "coaches", "rowing", 18), T("b1", "Tomas", "plays", "chess", 11)],
        ["e-marta"] = [],
    };

    // RELATION-EDGES: the owner's connections, newest first. The first two are new; the third says what the husband's fact line
    // says; the fourth names nobody.
    private IReadOnlyList<RecalledRelationship> _edges =
    [
        R("e1", "Marta Ruiz", "SISTER_OF", "Ines Costa", "e-marta", "e-ines"),
        R("e2", "Leo Gil", "WORKS_WITH", "Rui Pinto"),
        R("e3", "Tomas Gilabert", "IS_MARRIED_TO", "Marta Ruiz"),
        R("e4", "user", "KNOWS", "the neighbour"),
    ];

    private static RecalledRelationship R(string id, string source, string type, string target, string sourceId = "", string targetId = "") => new()
    {
        Relationship = new Relationship
        {
            RelationshipId = id, SourceEntityId = sourceId, TargetEntityId = targetId, RelationshipType = type, Confidence = 0.9,
            OwnerId = Owner, CreatedAtUtc = Now.AddDays(-2),
        },
        SourceName = source, TargetName = target,
    };

    public FactSelectionRelationAnchorTests()
    {
        _clock.GetUtcNow().Returns(Now);
        _longTerm.GetOwnerRelationshipsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(_edges));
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
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(
                [.. call.ArgAt<IReadOnlyList<string>>(0).SelectMany(id => _bound.TryGetValue(id, out var facts) ? facts : [])]));
        _reasoning.SearchSimilarTracesAsync(Arg.Any<float[]>(), Arg.Any<bool?>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ReasoningTrace>>([]));
        _answer = r => r.SystemInstructions == ReferentLane.RelationAnchorInstructions ? _relationReply
            : r.SystemInstructions == ReferentLane.AnchorInstructions ? _laneReply : _readerReply;
        _judge.GetDecisionAsync(Arg.Do<IdentityAdjudicationRequest>(r => _requests.Add(r)), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(_answer(call.Arg<IdentityAdjudicationRequest>())));
    }

    /// <summary>Which read a call is: the lane's (no embedding, or the lane's limit), the "user" read, the evidence read.</summary>
    private IReadOnlyList<Fact> Rows(CallInfo call)
    {
        var names = call.ArgAt<IReadOnlyCollection<string>>(0);
        if (call.ArgAt<float[]?>(1) is null) return _laneOwnerRows;
        if (call.ArgAt<int>(3) == 80) return _laneRows;
        if (names.Contains("user")) return _userRows;
        return _evidenceRows;
    }

    private static RecallOptions Plain => RecallOptions.Default with
    {
        FactSelectionReader = true, FactSelectionPicksOnly = true, FactRerankPool = 6, MaxFacts = 3,
        Scope = MemoryScope.For(Owner, false),
    };

    private static RecallOptions On => Plain with { FactSelectionRelationAnchor = true };

    private static RecallOptions Edges => On with { FactSelectionRelationEdges = true };

    private Task<MemoryContext> AskAsync(RecallOptions options, string question = Question, string? owner = Owner,
        IIdentityAdjudicator? judge = null) =>
        new MemoryContextAssembler(_chat, _longTerm, _reasoning, null, _embeddings, _clock,
                Options.Create(new MemoryOptions()), NullLogger<MemoryContextAssembler>.Instance,
                new DefaultMemoryIsolationPolicy(Options.Create(new MemoryOptions().Isolation), NullLogger<DefaultMemoryIsolationPolicy>.Instance),
                rankingContext: null, truncationStrategies: null, rerankers: null, projectionFeatures: null, workingMemory: null,
                lineJudge: judge ?? _judge)
            .AssembleContextAsync(new RecallRequest
            {
                SessionId = "ask", UserId = owner, Query = question, Question = question, QueryEmbedding = _queryEmbedding, Options = options,
            }, CancellationToken.None);

    private IdentityAdjudicationRequest[] Anchors => [.. _requests.Where(r => r.SystemInstructions == ReferentLane.RelationAnchorInstructions)];

    private IdentityAdjudicationRequest[] Reads => [.. _requests.Where(r =>
        r.SystemInstructions != ReferentLane.RelationAnchorInstructions && r.SystemInstructions != ReferentLane.AnchorInstructions)];

    private static string[] Lines(IdentityAdjudicationRequest request)
    {
        using var data = JsonDocument.Parse(request.DataJson);
        return [.. data.RootElement.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("text").GetString()!)];
    }

    /// <summary>The data's "about", one "said=is|is" a referent; null when it has none.</summary>
    private static string[]? About(IdentityAdjudicationRequest request)
    {
        using var data = JsonDocument.Parse(request.DataJson);
        return data.RootElement.TryGetProperty("about", out var about)
            ? [.. about.EnumerateArray().Select(a => a.GetProperty("said").GetString() + "=" + string.Join("|",
                a.GetProperty("is").EnumerateArray().Select(n => n.GetString())))]
            : null;
    }

    private string[] PoolLines => [.. _pool.Select(Text)];

    /// <summary>The reader's data as it was before the option existed, byte for byte.</summary>
    private string PlainData(string question = Question) =>
        "{\"question\":" + JsonSerializer.Serialize(question) + ",\"lines\":["
        + string.Join(",", _pool.Select((f, i) => "{\"n\":" + (i + 1) + ",\"text\":" + JsonSerializer.Serialize(Text(f)) + "}"))
        + "]}";

    private void ShouldReadAsWithoutIt(string question = Question)
    {
        var read = Reads.Should().ContainSingle().Which;
        read.SystemInstructions.Should().Be(FactSelectionReader.Instructions);
        read.DataJson.Should().Be(PlainData(question));
        read.MaxOutputTokens.Should().Be(FactSelectionReader.OutputTokens);
    }

    private Task EvidenceReads(int count) => _longTerm.Received(count).FindOwnerFactsMentioningAsync(
        Arg.Is<IReadOnlyCollection<string>>(n => !n.Contains("user")), Arg.Is<float[]?>(e => e != null), Arg.Any<IReadOnlyCollection<string>>(),
        Arg.Is(RelationAnchor.ReadLimit), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>());

    private static readonly string[] Evidence =
        ["Tomás Gilabert works at Porto Port", "Tomas plays chess", "Marta Ruiz works at Hospital Santa Maria", "Mr G coaches rowing"];

    [Fact]
    public async Task Off_by_default_nothing_more_is_read_or_asked_and_the_readers_request_is_as_before()
    {
        RecallOptions.Default.FactSelectionRelationAnchor.Should().BeFalse("RELATION-ANCHOR is opt-in until a sealed read");

        var context = await AskAsync(Plain);

        _requests.Should().ContainSingle();
        ShouldReadAsWithoutIt();
        await _longTerm.DidNotReceiveWithAnyArgs().FindOwnerFactsMentioningAsync(default!, default, default!, default, default, default!, default);
        await _longTerm.DidNotReceiveWithAnyArgs().FindOwnerFactsClosestAsync(default, default!, default, default, default!, default);
        await _longTerm.DidNotReceiveWithAnyArgs().GetRecalledItemEntitiesAsync(default!, default!, default, default);
        await _longTerm.DidNotReceiveWithAnyArgs().GetPersonNamesPageAsync(default, default, default);
        await _longTerm.DidNotReceiveWithAnyArgs().GetPersonDetailsAsync(default!, default!, default, default, default);
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2");
    }

    [Fact]
    public async Task Off_beside_the_referent_lane_the_lane_reads_and_asks_alone()
    {
        await AskAsync(Plain with { FactSelectionReferentLane = 10 });

        _requests.Should().HaveCount(2);
        _requests.Should().NotContain(r => r.SystemInstructions == ReferentLane.RelationAnchorInstructions);
        var read = Reads.Should().ContainSingle().Which;
        Lines(read).Should().Equal([.. PoolLines, "Marta Ruiz works at Hospital Santa Maria", "Leo Gil lives in Braga"]);
        About(read).Should().Equal("my sister=marta ruiz", "my brother=leo gil");
        await EvidenceReads(0);
        await _longTerm.DidNotReceiveWithAnyArgs().GetRecalledItemEntitiesAsync(default!, default!, default, default);
        await _longTerm.DidNotReceiveWithAnyArgs().GetPersonNamesPageAsync(default, default, default);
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
        await _longTerm.DidNotReceiveWithAnyArgs().FindOwnerFactsClosestAsync(default, default!, default, default, default!, default);
    }

    [Fact]
    public void The_relation_anchor_instructions_are_the_lanes_with_one_sentence_before_refer_to_nobody()
    {
        ReferentLane.RelationAnchorInstructions.Should().Be(ReferentLane.AnchorInstructions.Replace(
            "Refer to nobody the question does not mean.",
            "When the question reaches someone through another person, give the lines of every step. Refer to nobody the question does not mean.",
            StringComparison.Ordinal));
        ReferentLane.RelationAnchorInstructions.Should().Be(
            """You find whom ONE question refers to. You get a question the user asks their assistant and numbered lines: facts the user stated about people and things in their life. For each person or thing the question refers to, by name or by their relation to the user, give the numbers of the lines that say who it is: "is" when the lines settle it, "maybe" when two or more could be meant. When the question reaches someone through another person, give the lines of every step. Refer to nobody the question does not mean. Pick only; write no names. Answer with JSON only: {"refs": [{"said": "<the question's words>", "is": [n], "maybe": [n]}]}""");
    }

    [Fact]
    public async Task On_the_anchor_is_shown_the_owners_relation_lines_and_person_to_person_lines_closest_first_each_text_once()
    {
        await AskAsync(On);

        await _longTerm.Received(1).FindOwnerFactsMentioningAsync(
            Arg.Is<IReadOnlyCollection<string>>(n => n.SequenceEqual(new[] { "user" })), Arg.Is(_queryEmbedding),
            Arg.Is<IReadOnlyCollection<string>>(x => x.Count == 0), Arg.Is(RelationAnchor.ReadLimit), Arg.Is(Now),
            Arg.Is<MemoryScope>(s => s.OwnerId == Owner), Arg.Any<CancellationToken>());
        // Every live fact of the owner is ranked in one read, with no name filter; the "user" read was the only read by name.
        await _longTerm.Received(1).FindOwnerFactsClosestAsync(Arg.Is(_queryEmbedding), Arg.Is<IReadOnlyCollection<string>>(x => x.Count == 0),
            Arg.Is(RelationAnchor.ReadLimit), Arg.Is(Now), Arg.Is<MemoryScope>(s => s.OwnerId == Owner), Arg.Any<CancellationToken>());
        await _longTerm.Received(1).FindOwnerFactsMentioningAsync(Arg.Is<IReadOnlyCollection<string>>(n => n.Contains("user")),
            Arg.Any<float[]?>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(),
            Arg.Any<CancellationToken>());
        var anchor = Anchors.Should().ContainSingle().Which;
        anchor.MaxOutputTokens.Should().Be(800);
        anchor.VerdictReply.Should().BeTrue();
        Lines(anchor).Should().Equal("Tomas Gilabert is married to Marta Ruiz", "user has sister Marta Ruiz", "user's brother is called Leo Gil");
        JsonDocument.Parse(anchor.DataJson).RootElement.GetProperty("question").GetString().Should().Be(Question);
        _requests[0].Should().BeSameAs(anchor, "the anchor is asked before the reader");
    }

    [Fact]
    public async Task On_at_most_the_lanes_number_of_closest_relation_lines_are_shown()
    {
        _relationRows = [.. Enumerable.Range(1, 300).Select(i => T($"m{i}", "user", "met", $"Person Number{i}", 1))];

        await AskAsync(On);

        Lines(Anchors.Single()).Should().HaveCount(RecallOptions.MaxReferentLaneOwnerLines)
            .And.StartWith("user met Person Number1").And.EndWith("user met Person Number220");
    }

    [Fact]
    public async Task On_a_line_between_two_people_neither_of_whom_is_in_an_owner_line_is_shown()
    {
        _relationRows = [T("p1", "Ines Costa", "is married to", "Rui Pinto", 7), .. _relationRows];

        await AskAsync(On);

        Lines(Anchors.Single()).Should().StartWith("Ines Costa is married to Rui Pinto");
    }

    [Fact]
    public async Task On_the_ranked_reads_order_is_kept_and_the_user_facts_not_in_it_follow()
    {
        _relationRows = [T("c1", "Tomas Gilabert", "is married to", "Marta Ruiz", 7), T("r4", "user's brother", "is called", "Leo Gil", 4)];

        await AskAsync(On);

        // r2 and r3 are no relation lines; r5 says what r1 says.
        Lines(Anchors.Single()).Should().Equal("Tomas Gilabert is married to Marta Ruiz", "user's brother is called Leo Gil", "user has sister Marta Ruiz");
    }

    [Fact]
    public async Task A_store_that_cannot_read_the_closest_facts_leaves_the_reader_as_without_it()
    {
        _longTerm.FindOwnerFactsClosestAsync(Arg.Any<float[]?>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(),
                Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new NotSupportedException());

        await AskAsync(On);

        Anchors.Should().BeEmpty();
        ShouldReadAsWithoutIt();
    }

    [Fact]
    public async Task The_referents_strict_facts_follow_the_pool_and_the_reader_is_told_whom_the_question_means()
    {
        await AskAsync(On);

        var read = Reads.Should().ContainSingle().Which;
        // Bound to him ("Tomas plays chess", and "Mr G coaches rowing", which names none of his names, after the ranked ones),
        // or naming a name only one person holds; never "Tomas Lee lives in Faro" nor "Tomas sings fado": two people hold
        // "Tomás". "Marta Ruiz likes jazz" is in the pool already.
        Lines(read).Should().Equal([.. PoolLines, .. Evidence]);
        About(read).Should().Equal("my sister's husband=tomas gilabert", "my sister=marta ruiz");
        read.SystemInstructions.Should().Be(ReferentLane.WithAbout(FactSelectionReader.Instructions));

        await _longTerm.Received(1).GetRecalledItemEntitiesAsync(Arg.Is<IReadOnlyList<string>>(ids => ids.SequenceEqual(new[] { "c1", "r1" })),
            Arg.Is<IReadOnlyList<string>>(m => m.Count == 0), Arg.Is<MemoryScope?>(s => s!.OwnerId == Owner), Arg.Any<CancellationToken>());
        await _longTerm.Received(1).GetPersonDetailsAsync(Arg.Is<IReadOnlyList<string>>(ids => ids.SequenceEqual(new[] { "e-tomas" })),
            Arg.Is<IReadOnlyCollection<string>>(x => x.SequenceEqual(_pool.Select(f => f.FactId))), Arg.Is(64), Arg.Any<MemoryScope?>(),
            Arg.Any<CancellationToken>());
        await _longTerm.Received(1).FindOwnerFactsMentioningAsync(
            Arg.Is<IReadOnlyCollection<string>>(n => n.Contains("tomas gilabert") && n.Contains("tomás gilabert") && n.Contains("tomas")
                && n.Contains("marta ruiz") && n.Contains("marta") && !n.Contains("user")),
            Arg.Is(_queryEmbedding), Arg.Is<IReadOnlyCollection<string>>(x => x.SequenceEqual(_pool.Select(f => f.FactId))),
            Arg.Is(RelationAnchor.ReadLimit), Arg.Is(Now), Arg.Is<MemoryScope>(s => s.OwnerId == Owner), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task There_is_no_gate_a_question_that_names_the_referent_still_gets_their_facts()
    {
        const string named = "Where does Tomás Gilabert work now?";
        _relationReply = """{"refs":[{"said":"Tomás Gilabert","is":[1]}]}""";

        await AskAsync(On, named);

        var read = Reads.Should().ContainSingle().Which;
        Lines(read)[6..].Should().Equal(Evidence);
        About(read).Should().Equal("Tomás Gilabert=tomas gilabert");
    }

    [Fact]
    public async Task Without_readable_bindings_the_unique_name_rule_alone_brings_the_facts()
    {
        _longTerm.GetRecalledItemEntitiesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new NotSupportedException());

        await AskAsync(On);

        Lines(Reads.Single())[6..].Should().Equal("Tomás Gilabert works at Porto Port", "Marta Ruiz works at Hospital Santa Maria");
        await _longTerm.DidNotReceiveWithAnyArgs().GetPersonDetailsAsync(default!, default!, default, default, default);
        _requests.Clear();

        // A store that tells no entities (the default) is read the same way.
        _longTerm.GetRecalledItemEntitiesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<RecalledItemEntity>>([]));
        await AskAsync(On);
        Lines(Reads.Single())[6..].Should().Equal("Tomás Gilabert works at Porto Port", "Marta Ruiz works at Hospital Santa Maria");
    }

    [Fact]
    public async Task Without_readable_people_no_name_is_known_to_be_unique_and_only_bound_facts_come()
    {
        _longTerm.GetPersonNamesPageAsync(Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new NotSupportedException());

        await AskAsync(On);

        Lines(Reads.Single())[6..].Should().Equal("Tomas plays chess", "Mr G coaches rowing");
        _requests.Clear();

        // A page that stops at its bound cannot tell either.
        _longTerm.GetPersonNamesPageAsync(Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PersonNamesPage { People = [], BoundReached = true }));
        await AskAsync(On);
        Lines(Reads.Single())[6..].Should().Equal("Tomas plays chess", "Mr G coaches rowing");
    }

    [Fact]
    public async Task A_name_one_person_holds_brings_its_facts_and_one_two_people_hold_does_not()
    {
        // Nobody else holds "Tomás" now: the first name is his alone.
        _people = new PersonNamesPage { People = [new PersonIdentity { EntityId = "e-tomas", Surfaces = ["Tomás Gilabert"] }] };

        await AskAsync(On);

        Lines(Reads.Single())[6..].Should().Equal("Tomás Gilabert works at Porto Port", "Tomas plays chess", "Tomas Lee lives in Faro",
            "Tomas sings fado", "Marta Ruiz works at Hospital Santa Maria", "Mr G coaches rowing");
    }

    [Fact]
    public async Task Ten_facts_a_picked_line_and_thirty_in_all_the_closest_first()
    {
        string[] friends = ["Ana Paz", "Bea Ruiz", "Carla Mota", "Dora Vaz"];
        _userRows = [.. friends.Select((name, i) => T($"u{i}", "user", "has friend", name, i))];
        _relationRows = _userRows;
        _relationReply = """{"refs":[{"said":"my friends","is":[1,2,3,4]}]}""";
        _bindings = [];
        _people = new PersonNamesPage { People = [] };
        _evidenceRows = [.. Enumerable.Range(1, 12).SelectMany(k => friends.Select(name => T($"{name[0]}{k}", name, "did", $"thing {k}", k)))];

        await AskAsync(On);

        var added = Lines(Reads.Single())[6..];
        added.Should().HaveCount(RelationAnchor.MaxEvidence);
        added.Should().Equal([.. friends.Take(3).SelectMany(name => Enumerable.Range(1, RelationAnchor.MaxEvidencePerLine).Select(k => $"{name} did thing {k}"))]);
    }

    [Fact]
    public async Task Beside_the_lane_its_referents_come_first_then_the_lanes_and_its_facts_follow_the_lanes_lines()
    {
        await AskAsync(On with { FactSelectionReferentLane = 10 });

        var read = Reads.Should().ContainSingle().Which;
        // "Marta Ruiz works at Hospital Santa Maria" is a lane line already.
        Lines(read).Should().Equal([.. PoolLines, "Marta Ruiz works at Hospital Santa Maria", "Leo Gil lives in Braga",
            "Tomás Gilabert works at Porto Port", "Tomas plays chess", "Mr G coaches rowing"]);
        About(read).Should().Equal("my sister's husband=tomas gilabert", "my sister=marta ruiz", "my brother=leo gil");
        read.SystemInstructions.Should().Be(ReferentLane.WithAbout(FactSelectionReader.Instructions));
        await _longTerm.Received(1).FindOwnerFactsMentioningAsync(Arg.Is<IReadOnlyCollection<string>>(n => !n.Contains("user")),
            Arg.Is(_queryEmbedding), Arg.Is<IReadOnlyCollection<string>>(x => x.SequenceEqual(new[] { "f1", "f2", "f3", "f4", "f5", "f6", "l1", "l7" })),
            Arg.Is(RelationAnchor.ReadLimit), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void About_keeps_the_first_lists_referents_then_the_seconds_not_already_in_it()
    {
        var merged = RelationAnchor.Merge(
            [new ReferentLane.Referent("my sister's husband", ["tomas gilabert"]), new ReferentLane.Referent("my sister", ["marta ruiz"])],
            [new ReferentLane.Referent("my sister", ["marta ruiz"]), new ReferentLane.Referent("my sister", ["marta"]),
             new ReferentLane.Referent("my brother", ["leo gil"])]);

        merged.Select(r => r.Said + "=" + string.Join("|", r.Is)).Should().Equal(
            "my sister's husband=tomas gilabert", "my sister=marta ruiz", "my sister=marta", "my brother=leo gil");
        RelationAnchor.Merge([new ReferentLane.Referent("a", ["b"])], null).Select(r => r.Said).Should().Equal("a");
    }

    [Fact]
    public async Task A_picked_fact_of_the_referent_reaches_the_facts_as_any_pick()
    {
        _readerReply = """{"use":[7,2],"other":[]}""";

        var context = await AskAsync(On);

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("v1", "f2");
    }

    [Fact]
    public async Task Without_picks_only_the_fill_is_the_pools_and_never_a_referents_fact_the_reader_did_not_pick()
    {
        _readerReply = """{"use":[8],"other":[]}""";

        var context = await AskAsync(On with { FactSelectionPicksOnly = false, MaxFacts = 8, FactRerankPool = 12 });

        Lines(Reads.Single()).Should().HaveCount(10);
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("b1", "f1", "f2", "f3", "f4", "f5", "f6");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"refs":[{"said":"my sister's husband","is":[42],"maybe":["1"]}]}""")]
    [InlineData("""{"refs":[]}""")]
    [InlineData(null)]
    public async Task An_anchor_reply_that_names_nobody_leaves_the_reader_as_without_it(string? reply)
    {
        _relationReply = reply;

        await AskAsync(On);

        Anchors.Should().ContainSingle();
        ShouldReadAsWithoutIt();
        await EvidenceReads(0);
    }

    [Fact]
    public async Task A_failing_read_a_store_that_cannot_read_by_name_or_a_failing_call_leave_the_reader_as_without_it()
    {
        _longTerm.FindOwnerFactsMentioningAsync(Arg.Is<IReadOnlyCollection<string>>(n => n.Count == 1), Arg.Any<float[]?>(),
                Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("store down"));
        var context = await AskAsync(On);
        Anchors.Should().BeEmpty();
        ShouldReadAsWithoutIt();
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2");
        _requests.Clear();

        _longTerm.FindOwnerFactsMentioningAsync(Arg.Is<IReadOnlyCollection<string>>(n => n.Count == 1), Arg.Any<float[]?>(),
                Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new NotSupportedException());
        await AskAsync(On);
        Anchors.Should().BeEmpty();
        ShouldReadAsWithoutIt();
        _requests.Clear();

        _longTerm.FindOwnerFactsMentioningAsync(Arg.Is<IReadOnlyCollection<string>>(n => n.Count == 1), Arg.Any<float[]?>(),
                Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(Rows(call)));
        _longTerm.FindOwnerFactsMentioningAsync(Arg.Is<IReadOnlyCollection<string>>(n => !n.Contains("user")), Arg.Any<float[]?>(),
                Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("store down"));
        await AskAsync(On);
        Anchors.Should().ContainSingle();
        ShouldReadAsWithoutIt();
        _requests.Clear();

        _longTerm.FindOwnerFactsMentioningAsync(Arg.Is<IReadOnlyCollection<string>>(n => !n.Contains("user")), Arg.Any<float[]?>(),
                Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(Rows(call)));
        _answer = r => r.SystemInstructions == ReferentLane.RelationAnchorInstructions ? throw new InvalidOperationException("model down") : _readerReply;
        context = await AskAsync(On);
        Anchors.Should().ContainSingle();
        ShouldReadAsWithoutIt();
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2");
    }

    [Fact]
    public async Task A_latency_budget_that_ends_while_the_relation_read_runs_leaves_the_reader_as_without_it()
    {
        var never = new TaskCompletionSource<IReadOnlyList<Fact>>();
        _longTerm.FindOwnerFactsMentioningAsync(Arg.Is<IReadOnlyCollection<string>>(n => n.Count == 1), Arg.Any<float[]?>(),
                Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .Returns(never.Task);

        await AskAsync(On with { LatencyBudget = TimeSpan.FromMilliseconds(1500) });

        await _longTerm.Received(1).FindOwnerFactsMentioningAsync(Arg.Is<IReadOnlyCollection<string>>(n => n.SequenceEqual(new[] { "user" })),
            Arg.Any<float[]?>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(),
            Arg.Any<CancellationToken>());
        Anchors.Should().BeEmpty();
        ShouldReadAsWithoutIt();
    }

    [Theory]
    [InlineData("user", "has sister", "Marta Ruiz", true)]
    [InlineData("Theo", "is brother of", "user", true)]
    [InlineData("user's sister", "is married to", "Tomás Gil", true)]
    [InlineData("Tomas Gil", "is married to", "Marta Ruiz", true)]
    [InlineData("Ana", "met", "Leo at work", true)]
    [InlineData("user", "works with", "Jo", false)]
    [InlineData("user", "lives in", "a flat in town", false)]
    [InlineData("Marta Ruiz", "likes", "jazz", false)]
    [InlineData("the flat", "has", "two rooms", false)]
    public void A_relation_line_holds_the_owner_and_a_name_or_a_name_at_both_ends(string subject, string predicate, string @object, bool relation)
    {
        RelationAnchor.IsRelation(T("x", subject, predicate, @object), new ReferentLane.Owner()).Should().Be(relation);
    }

    private static readonly string[] FactRelationLines =
        ["Tomas Gilabert is married to Marta Ruiz", "user has sister Marta Ruiz", "user's brother is called Leo Gil"];

    private Task ConnectionReads(int count) => _longTerm.Received(count).GetOwnerRelationshipsAsync(
        Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>());

    [Fact]
    public async Task Edges_are_off_by_default_and_the_anchor_alone_reads_no_connections()
    {
        RecallOptions.Default.FactSelectionRelationEdges.Should().BeFalse("RELATION-EDGES is opt-in until a sealed read");

        await AskAsync(On);

        await ConnectionReads(0);
        Lines(Anchors.Single()).Should().Equal(FactRelationLines);
    }

    [Fact]
    public async Task Edges_without_the_anchor_change_nothing()
    {
        await AskAsync(Plain with { FactSelectionRelationEdges = true });

        await ConnectionReads(0);
        Anchors.Should().BeEmpty();
        ShouldReadAsWithoutIt();
    }

    [Fact]
    public async Task With_edges_the_owners_connections_follow_the_fact_lines_each_text_once_and_only_relation_lines()
    {
        await AskAsync(Edges);

        await _longTerm.Received(1).GetOwnerRelationshipsAsync(Arg.Is(RecallOptions.MaxRelationEdgeLines), Arg.Is(Now),
            Arg.Is<MemoryScope>(s => s.OwnerId == Owner), Arg.Any<CancellationToken>());
        Lines(Anchors.Single()).Should().Equal([.. FactRelationLines, "Marta Ruiz sister of Ines Costa", "Leo Gil works with Rui Pinto"]);
    }

    [Fact]
    public async Task Connections_have_their_own_cap_beside_the_fact_lines_cap()
    {
        _relationRows = [.. Enumerable.Range(1, 300).Select(i => T($"m{i}", "user", "met", $"Person Number{i}", 1))];
        _edges = [.. Enumerable.Range(1, 150).Select(i => R($"c{i}", $"Friend Number{i}", "KNOWS", $"Other Number{i}"))];

        await AskAsync(Edges);

        var lines = Lines(Anchors.Single());
        lines.Should().HaveCount(RecallOptions.MaxReferentLaneOwnerLines + RecallOptions.MaxRelationEdgeLines);
        lines[RecallOptions.MaxReferentLaneOwnerLines].Should().Be("Friend Number1 knows Other Number1");
        lines[^1].Should().Be("Friend Number100 knows Other Number100");
    }

    [Fact]
    public async Task A_picked_connection_with_linked_ends_brings_the_facts_bound_to_them()
    {
        _relationReply = """{"refs":[{"said":"my sister's sister-in-law","is":[4]}]}""";
        _bound["e-ines"] = [T("i1", "Ines", "teaches", "piano", 19)];

        await AskAsync(Edges);

        await _longTerm.DidNotReceiveWithAnyArgs().GetRecalledItemEntitiesAsync(default!, default!, default, default);
        await _longTerm.Received(1).GetPersonDetailsAsync(Arg.Is<IReadOnlyList<string>>(ids => ids.SequenceEqual(new[] { "e-ines" })),
            Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
        var lines = Lines(Reads.Single());
        lines.Should().ContainInOrder("Marta Ruiz sister of Ines Costa", "Ines teaches piano");
        lines.Should().NotContain(FactRelationLines[0], "a picked fact line is not offered as itself");
    }

    [Fact]
    public async Task A_picked_connection_without_linked_ends_brings_the_facts_of_a_name_one_person_holds()
    {
        _relationReply = """{"refs":[{"said":"my brother's colleague","is":[5]}]}""";
        _people = _people with { People = [.. _people.People, new PersonIdentity { EntityId = "e-rui", Surfaces = ["Rui Pinto"], Confirmed = false }] };
        _evidenceRows = [.. _evidenceRows, T("w1", "Rui Pinto", "lives in", "Porto", 20)];

        await AskAsync(Edges);

        await _longTerm.DidNotReceiveWithAnyArgs().GetPersonDetailsAsync(default!, default!, default, default, default);
        Lines(Reads.Single()).Should().ContainInOrder("Leo Gil works with Rui Pinto", "Rui Pinto lives in Porto").And.NotContain("Tomas Lee lives in Faro");
    }

    [Fact]
    public async Task A_picked_connection_whose_names_nobody_holds_alone_is_still_offered_itself()
    {
        _relationReply = """{"refs":[{"said":"my brother's colleague","is":[5]}]}""";

        await AskAsync(Edges);

        Lines(Reads.Single()).Should().Equal([.. PoolLines, "Leo Gil works with Rui Pinto"]);
    }

    [Fact]
    public async Task A_store_that_cannot_read_connections_or_a_failing_read_leave_the_anchors_fact_lines_alone()
    {
        _longTerm.GetOwnerRelationshipsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new NotSupportedException());
        await AskAsync(Edges);
        Lines(Anchors.Single()).Should().Equal(FactRelationLines);

        _requests.Clear();
        _longTerm.GetOwnerRelationshipsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("down"));
        await AskAsync(Edges);
        Lines(Anchors.Single()).Should().Equal(FactRelationLines);
    }

    [Fact]
    public void A_connection_reads_as_its_ends_and_its_relations_words_in_lower_case()
    {
        var line = MemoryContextAssembler.EdgeLine(R("e9", "Ana Ruiz", "WORKS_AT", "Atlas Labs"), Owner);
        Text(line).Should().Be("Ana Ruiz works at Atlas Labs");
        line.FactId.Should().Be("e9");
        line.OwnerId.Should().Be(Owner);
    }

    /// <summary>
    /// READERS-TOGETHER (<see cref="RecallOptions.ReadersTogether"/>): a judge that answers as the fixture's, records when each
    /// call starts and ends, and (when <paramref name="laneWaits"/>) holds the lane's reply until the anchor's request has come,
    /// at most five seconds.
    /// </summary>
    private sealed class Timeline(Func<IdentityAdjudicationRequest, string?> answer, bool laneWaits) : IIdentityAdjudicator
    {
        private readonly TaskCompletionSource _anchorAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly List<string> Events = [];
        public readonly List<IdentityAdjudicationRequest> Requests = [];

        private static string Name(IdentityAdjudicationRequest r) => r.SystemInstructions == ReferentLane.RelationAnchorInstructions ? "anchor"
            : r.SystemInstructions == ReferentLane.AnchorInstructions ? "lane" : "reader";

        public async Task<string?> GetDecisionAsync(IdentityAdjudicationRequest request, CancellationToken cancellationToken = default)
        {
            var name = Name(request);
            lock (Events) { Events.Add(name + ">"); Requests.Add(request); }
            if (name == "anchor") _anchorAsked.TrySetResult();
            if (name == "lane" && laneWaits)
                await Task.WhenAny(_anchorAsked.Task, Task.Delay(TimeSpan.FromSeconds(5), cancellationToken)).ConfigureAwait(false);
            else await Task.Yield();
            lock (Events) Events.Add(name + "<");
            return answer(request);
        }
    }

    [Fact]
    public async Task Off_the_anchor_is_asked_only_once_the_lane_has_its_reply_and_the_reader_after_both()
    {
        var judge = new Timeline(_answer, laneWaits: false);

        await AskAsync(On with { FactSelectionReferentLane = 10 }, judge: judge);

        judge.Events.Should().Equal("lane>", "lane<", "anchor>", "anchor<", "reader>", "reader<");
    }

    [Fact]
    public async Task Together_the_lane_and_the_anchor_are_asked_at_once_and_the_reader_is_asked_and_reads_as_one_at_a_time()
    {
        var alone = new Timeline(_answer, laneWaits: false);
        var before = await AskAsync(On with { FactSelectionReferentLane = 10 }, judge: alone);
        var together = new Timeline(_answer, laneWaits: true);

        var after = await AskAsync(On with { FactSelectionReferentLane = 10, ReadersTogether = true }, judge: together);

        together.Events.IndexOf("anchor>").Should().BeLessThan(together.Events.IndexOf("lane<"), "the anchor is asked while the lane's call runs");
        together.Events.TakeLast(2).Should().Equal("reader>", "reader<");
        together.Requests.Select(r => (r.SystemInstructions, r.DataJson, r.MaxOutputTokens)).OrderBy(r => r.SystemInstructions, StringComparer.Ordinal)
            .Should().Equal(alone.Requests.Select(r => (r.SystemInstructions, r.DataJson, r.MaxOutputTokens)).OrderBy(r => r.SystemInstructions, StringComparer.Ordinal));
        after.RelevantFacts.Items.Select(Text).Should().Equal(before.RelevantFacts.Items.Select(Text));
        // The anchor still leaves out what the lane brought: its evidence read is told the lane's facts are held.
        await _longTerm.Received(2).FindOwnerFactsMentioningAsync(Arg.Is<IReadOnlyCollection<string>>(n => !n.Contains("user")),
            Arg.Is(_queryEmbedding), Arg.Is<IReadOnlyCollection<string>>(x => x.SequenceEqual(new[] { "f1", "f2", "f3", "f4", "f5", "f6", "l1", "l7" })),
            Arg.Is(RelationAnchor.ReadLimit), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Readers_together_is_off_by_default()
    {
        RecallOptions.Default.ReadersTogether.Should().BeFalse();
    }
}
