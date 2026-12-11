using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace AgentMemory.Tests.Unit.Services;

/// <summary>
/// AREAS-P3-RERANK (<see cref="RecallOptions.FactRerankPool"/>): with a passage scorer registered, the fact search asks for
/// a deeper pool, the scorer reads each fact with the question, and recall keeps <see cref="RecallOptions.MaxFacts"/> of
/// them, best first. Off by default, and then the search asks for MaxFacts exactly as before.
/// </summary>
public sealed class FactRerankPoolTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);
    private const string Question = "What did Ana's sister bring to the picnic?";

    private readonly IShortTermMemoryService _shortTerm = Substitute.For<IShortTermMemoryService>();
    private readonly ILongTermMemoryService _longTerm = Substitute.For<ILongTermMemoryService>();
    private readonly IReasoningMemoryService _reasoning = Substitute.For<IReasoningMemoryService>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly TimeProvider _clock = Substitute.For<TimeProvider>();
    private readonly IPassageRelevanceScorer _scorer = Substitute.For<IPassageRelevanceScorer>();
    private readonly List<int> _asked = [];

    private static readonly IMemoryIsolationPolicy Policy =
        new DefaultMemoryIsolationPolicy(Options.Create(new MemoryIsolationOptions()), NullLogger<DefaultMemoryIsolationPolicy>.Instance);

    private static Fact F(int i) => new()
    {
        FactId = $"f{i}", Subject = $"Person {i}", Predicate = "brought", Object = $"dish {i}", Confidence = 0.9,
        CreatedAtUtc = Now.AddDays(-3),
    };

    private static readonly Fact[] Pool = [F(1), F(2), F(3), F(4), F(5), F(6)];

    public FactRerankPoolTests()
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

    private Task<MemoryContext> AskAsync(RecallOptions options, bool withScorer = true, string question = Question) =>
        new MemoryContextAssembler(_shortTerm, _longTerm, _reasoning, null, _embeddings, _clock,
                Options.Create(new MemoryOptions()), NullLogger<MemoryContextAssembler>.Instance, Policy,
                rankingContext: null, truncationStrategies: null, rerankers: null, projectionFeatures: null,
                passageScorer: withScorer ? _scorer : null)
            .AssembleContextAsync(new RecallRequest
            {
                SessionId = "s1", Query = question, Question = question, QueryEmbedding = new float[8], Options = options,
            }, CancellationToken.None);

    private void ScorerSays(params float[] scores) =>
        _scorer.ScoreAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<float>>(scores));

    private static IEnumerable<string> Ids(MemoryContext context) => context.RelevantFacts.Items.Select(f => f.FactId);

    private static RecallOptions Pooled => RecallOptions.Default with { MaxFacts = 3, FactRerankPool = 6 };

    [Fact]
    public async Task Off_by_default_the_search_asks_for_MaxFacts_and_the_scorer_is_never_called()
    {
        ScorerSays(0.1f, 0.9f, 0.2f);

        var context = await AskAsync(RecallOptions.Default with { MaxFacts = 3 });

        _asked.Should().Equal(3);
        Ids(context).Should().Equal("f1", "f2", "f3");
        await _scorer.DidNotReceiveWithAnyArgs().ScoreAsync(default!, default!, default);
    }

    [Fact]
    public async Task With_the_option_the_search_asks_for_the_pool_and_recall_keeps_MaxFacts_best_first()
    {
        IReadOnlyList<string>? passages = null;
        string? asked = null;
        _scorer.ScoreAsync(Arg.Do<string>(q => asked = q), Arg.Do<IReadOnlyList<string>>(p => passages = p), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<float>>([0.1f, 0.9f, 0.2f, 0.8f, 0.3f, 0.7f]));

        var context = await AskAsync(Pooled);

        _asked.Should().Equal(6);
        asked.Should().Be(Question);
        passages.Should().Equal(Pool.Select(f => $"{f.Subject} {f.Predicate} {f.Object}"));
        Ids(context).Should().Equal("f2", "f4", "f6");
    }

    [Fact]
    public async Task Ties_keep_the_search_order()
    {
        ScorerSays(0.5f, 0.5f, 0.5f, 0.5f, 0.9f, 0.5f);

        Ids(await AskAsync(Pooled)).Should().Equal("f5", "f1", "f2");
    }

    [Fact]
    public async Task With_no_scorer_registered_the_option_changes_nothing()
    {
        var context = await AskAsync(Pooled, withScorer: false);

        _asked.Should().Equal(3);
        Ids(context).Should().Equal("f1", "f2", "f3");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task A_pool_not_above_MaxFacts_changes_nothing(int pool)
    {
        ScorerSays(0.1f, 0.9f, 0.2f);

        var context = await AskAsync(RecallOptions.Default with { MaxFacts = 3, FactRerankPool = pool });

        _asked.Should().Equal(3);
        Ids(context).Should().Equal("f1", "f2", "f3");
        await _scorer.DidNotReceiveWithAnyArgs().ScoreAsync(default!, default!, default);
    }

    [Fact]
    public async Task A_scorer_that_fails_keeps_the_searchs_own_top_MaxFacts()
    {
        _scorer.ScoreAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("model missing"));

        Ids(await AskAsync(Pooled)).Should().Equal("f1", "f2", "f3");
    }

    [Fact]
    public async Task A_scorer_that_answers_with_the_wrong_count_keeps_the_searchs_own_top_MaxFacts()
    {
        ScorerSays(0.9f, 0.1f);

        Ids(await AskAsync(Pooled)).Should().Equal("f1", "f2", "f3");
    }

    [Fact]
    public async Task With_predicate_expansion_on_the_search_asks_for_MaxFacts()
    {
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Do<int>(n => _asked.Add(n)), Arg.Any<double>(), Arg.Any<MemoryScope?>(),
                Arg.Any<bool>(), Arg.Any<int>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(Pool.Take(call.ArgAt<int>(1)).ToArray()));
        ScorerSays(0.1f, 0.9f, 0.2f);

        await AskAsync(Pooled with { ExpandFactsByPredicate = true });

        _asked.Should().Equal(3);
        await _scorer.DidNotReceiveWithAnyArgs().ScoreAsync(default!, default!, default);
    }
}
