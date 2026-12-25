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
/// them, best first. Opt-in: unset, 0, or no scorer registered, the search asks for MaxFacts exactly as before.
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

    private readonly WarningLog _log = new();

    private Task<MemoryContext> AskAsync(RecallOptions options, bool withScorer = true, string question = Question) =>
        new MemoryContextAssembler(_shortTerm, _longTerm, _reasoning, null, _embeddings, _clock,
                Options.Create(new MemoryOptions()), _log, Policy,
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
    public async Task Unset_the_search_asks_for_MaxFacts_and_the_scorer_is_never_called_even_with_the_judge_on()
    {
        // Opt-in since the sealed run of 12 Dec (strategy 18-areas/08): the reranker missed the bar for a default.
        ScorerSays(0.1f, 0.9f, 0.2f, 0.8f, 0.3f, 0.7f);

        var context = await AskAsync(RecallOptions.Default with { MaxFacts = 3, NamesakeLineJudge = true });

        RecallOptions.Default.FactRerankPool.Should().BeNull();
        _asked.Should().Equal(3);
        Ids(context).Should().Equal("f1", "f2", "f3");
        await _scorer.DidNotReceiveWithAnyArgs().ScoreAsync(default!, default!, default);
    }

    [Fact]
    public async Task A_set_pool_is_honoured_with_or_without_the_judge()
    {
        ScorerSays(0.1f, 0.9f, 0.2f, 0.8f, 0.3f, 0.7f);

        var off = await AskAsync(RecallOptions.Default with { MaxFacts = 3, FactRerankPool = 6 });
        var on = await AskAsync(RecallOptions.Default with { MaxFacts = 3, FactRerankPool = 6, NamesakeLineJudge = true });

        _asked.Should().Equal(6, 6);
        Ids(off).Should().Equal("f2", "f4", "f6");
        Ids(on).Should().Equal("f2", "f4", "f6");
    }

    [Fact]
    public async Task A_question_with_a_date_takes_the_as_of_path_and_is_reranked_from_the_same_pool()
    {
        // AREAS-P3-WHY: 2 of 42 questions on the v6 recording took the as-of path and kept the vector search's top.
        var asked = new List<int>();
        _longTerm.SearchFactsAsOfAsync(Arg.Any<float[]>(), Arg.Any<DateTimeOffset>(), Arg.Do<int>(n => asked.Add(n)), Arg.Any<double>(),
                Arg.Any<MemoryScope?>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(Pool.Take(call.ArgAt<int>(2)).ToArray()));
        _shortTerm.GetRecentMessagesAsOfAsync(Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([]));
        ScorerSays(0.1f, 0.9f, 0.2f, 0.8f, 0.3f, 0.7f);
        var assembler = new MemoryContextAssembler(_shortTerm, _longTerm, _reasoning, null, _embeddings, _clock,
            Options.Create(new MemoryOptions()), _log, Policy, rankingContext: null, truncationStrategies: null, rerankers: null,
            projectionFeatures: null, passageScorer: _scorer);
        var request = new RecallRequest
        {
            SessionId = "s1", Query = Question, Question = Question, QueryEmbedding = new float[8],
            Options = RecallOptions.Default with { MaxFacts = 3, FactRerankPool = RecallOptions.DefaultFactRerankPool },
        };

        var context = await assembler.AssembleContextAsOfAsync(request, Now.AddDays(-1), Now.AddDays(-1), CancellationToken.None);

        asked.Should().Equal(RecallOptions.DefaultFactRerankPool);
        Ids(context).Should().Equal("f2", "f4", "f6");
    }

    [Fact]
    public async Task Unset_with_no_scorer_registered_the_search_asks_for_MaxFacts_and_nothing_is_logged()
    {
        MemoryContextAssembler.ResetNoScorerWarning();

        var context = await AskAsync(RecallOptions.Default with { MaxFacts = 3 }, withScorer: false);

        _asked.Should().Equal(3);
        Ids(context).Should().Equal("f1", "f2", "f3");
        _log.Warnings.Should().NotContain(w => w.Contains("FactRerankPool", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_selection_reader_with_no_adjudicator_names_it_and_keeps_the_search_top()
    {
        // Review 10 step 3: the evidence-selection preset without an identity adjudicator skipped the reader in silence, and the
        // only warning asked for a passage scorer, which the reader never consults.
        MemoryContextAssembler.ResetNoScorerWarning();

        var context = await AskAsync(Pooled with { FactSelectionReader = true }, withScorer: false);

        _asked.Should().Equal(3);
        Ids(context).Should().Equal("f1", "f2", "f3");
        _log.Warnings.Should().ContainSingle(w => w.Contains("FactSelectionReader", StringComparison.Ordinal)
            && w.Contains("IIdentityAdjudicator", StringComparison.Ordinal));
        _log.Warnings.Should().NotContain(w => w.Contains("IPassageRelevanceScorer", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_selection_reader_with_no_adjudicator_but_a_scorer_still_reranks_and_names_the_adjudicator()
    {
        ScorerSays(0.1f, 0.9f, 0.2f, 0.8f, 0.3f, 0.7f);

        var context = await AskAsync(Pooled with { FactSelectionReader = true });

        _asked.Should().Equal(6);
        Ids(context).Should().Equal("f2", "f4", "f6");
        _log.Warnings.Should().ContainSingle(w => w.Contains("FactSelectionReader", StringComparison.Ordinal)
            && w.Contains("IIdentityAdjudicator", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_evidence_selection_preset_with_no_adjudicator_names_it_and_asks_for_no_scorer()
    {
        MemoryContextAssembler.ResetNoScorerWarning();

        await AskAsync(MemoryOptions.CreateEvidenceSelection().Recall with { MaxFacts = 3 }, withScorer: false);

        _log.Warnings.Should().Contain(w => w.Contains("FactSelectionReader", StringComparison.Ordinal)
            && w.Contains("IIdentityAdjudicator", StringComparison.Ordinal));
        _log.Warnings.Should().NotContain(w => w.Contains("IPassageRelevanceScorer", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_pool_set_with_no_scorer_registered_logs_one_warning_a_process()
    {
        MemoryContextAssembler.ResetNoScorerWarning();

        await AskAsync(Pooled, withScorer: false);
        await AskAsync(Pooled, withScorer: false);

        _asked.Should().Equal(3, 3);
        _log.Warnings.Count(w => w.Contains("FactRerankPool", StringComparison.Ordinal)).Should().Be(1);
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

    // 36.3: with shared memory on its own budget, the search returns the owner's rows at the pool size and the shared rows
    // after them; only the owner's rows are scored and cut to MaxFacts, and the shared rows follow as without the option.
    private void SearchReturnsOwnAndShared()
    {
        Fact Own(int i) => F(i) with { OwnerId = "owner" };
        Fact Shared(string id) => F(9) with { FactId = id, Subject = "Shared", OwnerId = null };
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Do<int>(n => _asked.Add(n)), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(
                Enumerable.Range(1, call.ArgAt<int>(1)).Select(Own).Concat([Shared("s1"), Shared("s2")]).ToArray()));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<ValidTimeMode>(), Arg.Do<int>(n => _asked.Add(n)), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(
                Enumerable.Range(1, call.ArgAt<int>(2)).Select(Own).Concat([Shared("s1"), Shared("s2")]).ToArray()));
    }

    private static RecallOptions PooledWithShared => Pooled with { Scope = MemoryScope.For("owner", true) };

    [Fact]
    public async Task With_shared_memory_on_its_own_budget_only_the_owners_rows_are_scored_and_the_shared_rows_stay()
    {
        SearchReturnsOwnAndShared();
        IReadOnlyList<string>? passages = null;
        _scorer.ScoreAsync(Arg.Any<string>(), Arg.Do<IReadOnlyList<string>>(p => passages = p), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<float>>([0.1f, 0.9f, 0.2f, 0.8f, 0.3f, 0.7f]));

        var context = await AskAsync(PooledWithShared);

        passages.Should().HaveCount(6, "the shared rows are not scored against the owner's");
        Ids(context).Should().Equal("f2", "f4", "f6", "s1", "s2");
    }

    [Fact]
    public async Task With_shared_memory_a_failing_scorer_keeps_the_owners_top_and_the_shared_rows()
    {
        SearchReturnsOwnAndShared();
        _scorer.ScoreAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("model missing"));

        Ids(await AskAsync(PooledWithShared)).Should().Equal("f1", "f2", "f3", "s1", "s2");
    }

    private sealed class WarningLog : Microsoft.Extensions.Logging.ILogger<MemoryContextAssembler>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Warning)
                lock (Warnings) Warnings.Add(formatter(state, exception));
        }
    }
}
