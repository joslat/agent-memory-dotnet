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
/// FACT-SELECT (<see cref="RecallOptions.FactSelectionReader"/>): with a pool set and an identity adjudicator registered, the
/// fact search asks for the pool, one reader call picks the facts that help answer the question and names the facts about a
/// different one that shares a name, and recall keeps the picks, then fills to <see cref="RecallOptions.MaxFacts"/> in the
/// search's order without the named ones. Opt-in: off, or with no adjudicator, recall is exactly as before.
/// </summary>
public sealed class FactSelectionReaderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 6, 0, 0, TimeSpan.Zero);
    private const string Question = "Who coaches Sandro's football team?";

    private readonly IShortTermMemoryService _shortTerm = Substitute.For<IShortTermMemoryService>();
    private readonly ILongTermMemoryService _longTerm = Substitute.For<ILongTermMemoryService>();
    private readonly IReasoningMemoryService _reasoning = Substitute.For<IReasoningMemoryService>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly TimeProvider _clock = Substitute.For<TimeProvider>();
    private readonly IIdentityAdjudicator _reader = Substitute.For<IIdentityAdjudicator>();
    private readonly IPassageRelevanceScorer _scorer = Substitute.For<IPassageRelevanceScorer>();
    private readonly List<int> _asked = [];
    private readonly List<IdentityAdjudicationRequest> _requests = [];

    private static readonly IMemoryIsolationPolicy Policy =
        new DefaultMemoryIsolationPolicy(Options.Create(new MemoryIsolationOptions()), NullLogger<DefaultMemoryIsolationPolicy>.Instance);

    private static Fact F(int i) => new()
    {
        FactId = $"f{i}", Subject = $"Person {i}", Predicate = "plays", Object = $"game {i}", Confidence = 0.9,
        CreatedAtUtc = Now.AddDays(-3),
    };

    private static readonly Fact[] Pool = [F(1), F(2), F(3), F(4), F(5), F(6)];

    public FactSelectionReaderTests()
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
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Do<int>(n => _asked.Add(n)), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(Pool.Take(call.ArgAt<int>(1)).ToArray()));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<ValidTimeMode>(), Arg.Do<int>(n => _asked.Add(n)), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(Pool.Take(call.ArgAt<int>(2)).ToArray()));
        _reasoning.SearchSimilarTracesAsync(Arg.Any<float[]>(), Arg.Any<bool?>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ReasoningTrace>>([]));
    }

    private Task<MemoryContext> AskAsync(RecallOptions options, bool withReader = true, bool withScorer = false) =>
        new MemoryContextAssembler(_shortTerm, _longTerm, _reasoning, null, _embeddings, _clock,
                Options.Create(new MemoryOptions()), NullLogger<MemoryContextAssembler>.Instance, Policy,
                rankingContext: null, truncationStrategies: null, rerankers: null, projectionFeatures: null,
                lineJudge: withReader ? _reader : null, passageScorer: withScorer ? _scorer : null)
            .AssembleContextAsync(new RecallRequest
            {
                SessionId = "s1", Query = Question, Question = Question, QueryEmbedding = new float[8], Options = options,
            }, CancellationToken.None);

    private void ReaderSays(string reply) =>
        _reader.GetDecisionAsync(Arg.Do<IdentityAdjudicationRequest>(r => _requests.Add(r)), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>(reply));

    private static IEnumerable<string> Ids(MemoryContext context) => context.RelevantFacts.Items.Select(f => f.FactId);

    private static RecallOptions Selecting => RecallOptions.Default with { MaxFacts = 3, FactRerankPool = 6, FactSelectionReader = true };

    [Fact]
    public void The_reader_is_off_by_default() =>
        RecallOptions.Default.FactSelectionReader.Should().BeFalse("FACT-SELECT is opt-in until measured on a second set");

    [Fact]
    public async Task Off_the_pool_is_never_fetched_for_the_reader_and_it_is_never_called()
    {
        ReaderSays("""{"use":[5,2],"other":[4]}""");

        var context = await AskAsync(RecallOptions.Default with { MaxFacts = 3, FactRerankPool = 6 });

        _asked.Should().Equal(3);
        Ids(context).Should().Equal("f1", "f2", "f3");
        await _reader.DidNotReceiveWithAnyArgs().GetDecisionAsync(default!, default);
    }

    [Fact]
    public async Task On_the_reader_reads_the_pool_and_its_picks_come_first_then_the_search_order_without_the_other_ones()
    {
        ReaderSays("""{"use":[5,2],"other":[1]}""");

        var context = await AskAsync(Selecting);

        _asked.Should().Equal(6);
        Ids(context).Should().Equal("f5", "f2", "f3");
        var request = _requests.Should().ContainSingle().Which;
        request.SystemInstructions.Should().Be(FactSelectionReader.Instructions);
        request.DataJson.Should().Contain("Who coaches Sandro").And.Contain("Person 6 plays game 6");
        request.VerdictReply.Should().BeTrue();
    }

    [Fact]
    public void Complete_is_off_by_default() =>
        RecallOptions.Default.FactSelectionComplete.Should().BeFalse("READER-COMPLETE is opt-in until measured");

    [Fact]
    public async Task Complete_on_the_reader_gets_the_complete_text_and_off_the_text_is_unchanged()
    {
        ReaderSays("""{"use":[5,2],"other":[1]}""");

        await AskAsync(Selecting);
        await AskAsync(Selecting with { FactSelectionComplete = true });

        _requests.Should().HaveCount(2);
        _requests[0].SystemInstructions.Should().Be(FactSelectionReader.Instructions);
        _requests[1].SystemInstructions.Should().Be(FactSelectionReader.CompleteInstructions);
        _requests[1].DataJson.Should().Be(_requests[0].DataJson);
    }

    [Fact]
    public void The_complete_text_drops_only_the_brevity_sentence_and_adds_the_gathering_rule()
    {
        var complete = FactSelectionReader.CompleteInstructions;

        complete.Should().NotContain("Only a few lines fit");
        complete.Should().Contain("a count, a list, a history or what changed over time");
        complete.Replace(FactSelectionReader.GatheringRule, "", StringComparison.Ordinal)
            .Should().Be(FactSelectionReader.Instructions.Replace(FactSelectionReader.BrevitySentence, "", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_no_adjudicator_registered_recall_is_as_before()
    {
        var context = await AskAsync(Selecting, withReader: false);

        _asked.Should().Equal(3);
        Ids(context).Should().Equal("f1", "f2", "f3");
    }

    [Fact]
    public async Task A_reply_it_cannot_read_keeps_the_search_order()
    {
        ReaderSays("I think the coach is Person 5.");

        var context = await AskAsync(Selecting);

        Ids(context).Should().Equal("f1", "f2", "f3");
    }

    [Fact]
    public async Task A_failing_reader_keeps_the_search_order()
    {
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("model down"));

        var context = await AskAsync(Selecting);

        Ids(context).Should().Equal("f1", "f2", "f3");
    }

    [Fact]
    public async Task With_a_scorer_registered_too_the_reader_decides_and_the_scorer_is_not_called()
    {
        ReaderSays("""{"use":[6],"other":[]}""");

        var context = await AskAsync(Selecting, withScorer: true);

        Ids(context).Should().Equal("f6", "f1", "f2");
        await _scorer.DidNotReceiveWithAnyArgs().ScoreAsync(default!, default!, default);
    }

    [Fact]
    public void Read_takes_only_numbers_of_shown_lines_once_each()
    {
        var read = FactSelectionReader.Read("""note {"use":[3,"2",3,9,0],"other":[7,"1",2]} end""", 6)!.Value;

        read.Use.Should().Equal(3, 2);
        read.Other.Should().BeEquivalentTo([1, 2]);
    }

    [Fact]
    public void Read_without_a_use_list_is_unreadable()
    {
        FactSelectionReader.Read("""{"other":[1]}""", 6).Should().BeNull();
        FactSelectionReader.Read("", 6).Should().BeNull();
        FactSelectionReader.Read("{not json", 6).Should().BeNull();
    }

    // PICKS-ONLY (strategy iteration 376): the reader's picks, no padding from the search's order.
    private static RecallOptions PicksOnly => Selecting with { FactSelectionPicksOnly = true };

    [Fact]
    public void Picks_only_is_off_by_default() =>
        RecallOptions.Default.FactSelectionPicksOnly.Should().BeFalse("PICKS-ONLY is opt-in until measured");

    [Fact]
    public async Task Picks_only_keeps_the_readers_picks_without_padding_from_the_search_order()
    {
        ReaderSays("""{"use":[5,2],"other":[1]}""");

        var context = await AskAsync(PicksOnly);

        Ids(context).Should().Equal("f5", "f2");
    }

    [Fact]
    public async Task Picks_only_leaves_out_a_pick_the_reader_also_named_as_another_one_and_keeps_at_most_max_facts()
    {
        ReaderSays("""{"use":[6,1,4,3],"other":[1]}""");

        var context = await AskAsync(PicksOnly);

        Ids(context).Should().Equal("f6", "f4", "f3");
    }

    [Fact]
    public void The_pick_cap_is_off_by_default() =>
        RecallOptions.Default.FactSelectionPickCap.Should().Be(0, "PICK-CAP is opt-in until measured");

    [Fact]
    public async Task Picks_only_with_a_pick_cap_keeps_the_readers_picks_past_max_facts_up_to_the_cap()
    {
        // PICK-CAP (strategy REGISTER, 30 Dec): the reader picked 12 or 13 lines on v25s read D and the picks past MaxFacts
        // were dropped unseen, two needed history values among them.
        ReaderSays("""{"use":[6,5,4,3,2],"other":[]}""");

        Ids(await AskAsync(PicksOnly with { FactSelectionPickCap = 5 })).Should().Equal("f6", "f5", "f4", "f3", "f2");
        Ids(await AskAsync(PicksOnly with { FactSelectionPickCap = 4 })).Should().Equal("f6", "f5", "f4", "f3");
        Ids(await AskAsync(PicksOnly)).Should().Equal("f6", "f5", "f4");
    }

    [Fact]
    public async Task A_pick_cap_below_max_facts_or_without_picks_only_changes_nothing()
    {
        ReaderSays("""{"use":[6,5,4,3,2],"other":[]}""");

        Ids(await AskAsync(PicksOnly with { FactSelectionPickCap = 2 })).Should().Equal("f6", "f5", "f4");
        Ids(await AskAsync(Selecting with { FactSelectionPickCap = 5 })).Should().Equal("f6", "f5", "f4");
    }

    [Fact]
    public async Task Picks_only_with_an_empty_use_list_recalls_no_facts()
    {
        ReaderSays("""{"use":[],"other":[]}""");

        var context = await AskAsync(PicksOnly);

        Ids(context).Should().BeEmpty();
    }

    [Fact]
    public async Task Picks_only_with_a_reply_it_cannot_read_keeps_the_search_order()
    {
        ReaderSays("I think the coach is Person 5.");

        var context = await AskAsync(PicksOnly);

        Ids(context).Should().Equal("f1", "f2", "f3");
    }

    [Fact]
    public async Task Picks_only_without_the_reader_changes_nothing()
    {
        var context = await AskAsync(RecallOptions.Default with { MaxFacts = 3, FactRerankPool = 6, FactSelectionPicksOnly = true });

        Ids(context).Should().Equal("f1", "f2", "f3");
        await _reader.DidNotReceiveWithAnyArgs().GetDecisionAsync(default!, default);
    }

    [Fact]
    public void Choose_without_padding_keeps_only_the_picks_in_order()
    {
        FactSelectionReader.Choose(6, [4, 2], new HashSet<int> { 1 }, 3, pad: false).Should().Equal(3, 1);
        FactSelectionReader.Choose(6, [2, 5, 6, 1], new HashSet<int> { 2 }, 2, pad: false).Should().Equal(4, 5);
        FactSelectionReader.Choose(6, [], new HashSet<int>(), 3, pad: false).Should().BeEmpty();
    }

    [Fact]
    public void Choose_puts_picks_first_skips_other_ones_and_never_exceeds_keep()
    {
        FactSelectionReader.Choose(6, [4, 2], new HashSet<int> { 1 }, 3).Should().Equal(3, 1, 2);
        // A line both picked and named as about another one is left out: the doubt wins.
        FactSelectionReader.Choose(6, [2, 5], new HashSet<int> { 2 }, 2).Should().Equal(4, 0);
        // Naming every line leaves nothing to fill with.
        FactSelectionReader.Choose(3, [], new HashSet<int> { 1, 2, 3 }, 3).Should().BeEmpty();
    }
}
