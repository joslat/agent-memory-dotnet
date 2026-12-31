using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Services;
using AgentMemory.Core.Services.Projection;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace AgentMemory.Tests.Unit.Services;

/// <summary>
/// HISTORY-NOTES (<see cref="RecallOptions.FactSelectionHistoryNotes"/>): the fact reader is shown each pooled line with the
/// supersession note the prompt will give it. Found on 31 Dec 2026 (strategy REGISTER): on "What car did Róisín Lally drive
/// before the new one?" the line "Róisín Lally drives a Mazda now" ranked first in the pool and was left out, because the
/// reader saw no sign it held the old value; the note "(previously a Toyota)" was rendered only on the lines it kept.
/// </summary>
public sealed class FactSelectionHistoryNotesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 6, 0, 0, TimeSpan.Zero);
    private const string Question = "What car did Person 2 drive before the new one?";

    private readonly IShortTermMemoryService _shortTerm = Substitute.For<IShortTermMemoryService>();
    private readonly ILongTermMemoryService _longTerm = Substitute.For<ILongTermMemoryService>();
    private readonly IReasoningMemoryService _reasoning = Substitute.For<IReasoningMemoryService>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly TimeProvider _clock = Substitute.For<TimeProvider>();
    private readonly IIdentityAdjudicator _reader = Substitute.For<IIdentityAdjudicator>();
    private readonly IFactRepository _facts = Substitute.For<IFactRepository>();
    private readonly List<IdentityAdjudicationRequest> _requests = [];
    private readonly List<IReadOnlyList<string>> _historyReads = [];

    private static readonly IMemoryIsolationPolicy Policy =
        new DefaultMemoryIsolationPolicy(Options.Create(new MemoryIsolationOptions()), NullLogger<DefaultMemoryIsolationPolicy>.Instance);

    private static Fact F(int i) => new()
    {
        FactId = $"f{i}", Subject = $"Person {i}", Predicate = "drives", Object = $"car {i}", Confidence = 0.9,
        CreatedAtUtc = Now.AddDays(-3),
    };

    private static readonly Fact[] Pool = [F(1), F(2), F(3), F(4), F(5), F(6)];

    public FactSelectionHistoryNotesTests()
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
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(Pool.Take(call.ArgAt<int>(1)).ToArray()));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<ValidTimeMode>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(Pool.Take(call.ArgAt<int>(2)).ToArray()));
        _reasoning.SearchSimilarTracesAsync(Arg.Any<float[]>(), Arg.Any<bool?>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ReasoningTrace>>([]));
        // Person 2 used to drive car 0; nothing else has a history.
        _facts.GetSupersessionPredecessorsAsync(Arg.Do<IReadOnlyList<string>>(ids => _historyReads.Add([.. ids])), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<SupersededFact>>>(
                new Dictionary<string, IReadOnlyList<SupersededFact>>(StringComparer.Ordinal)
                {
                    ["f2"] = [new SupersededFact("car 0", Now.AddDays(-10), null)],
                }));
        _reader.GetDecisionAsync(Arg.Do<IdentityAdjudicationRequest>(r => _requests.Add(r)), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>("""{"use":[2],"other":[]}"""));
    }

    private static RecallOptions Selecting(bool notes, bool supersessions = true) => RecallOptions.Default with
    {
        MaxFacts = 3, FactRerankPool = 6, FactSelectionReader = true, FactSelectionHistoryNotes = notes,
        Projection = MemoryProjectionOptions.Default with { ResolveSupersessions = supersessions },
    };

    private Task<MemoryContext> AskAsync(RecallOptions options) =>
        new MemoryContextAssembler(_shortTerm, _longTerm, _reasoning, null, _embeddings, _clock,
                Options.Create(new MemoryOptions()), NullLogger<MemoryContextAssembler>.Instance, Policy,
                rankingContext: null, truncationStrategies: null, rerankers: null,
                projectionFeatures: [new SupersessionProjectionFeature(_facts)], lineJudge: _reader)
            .AssembleContextAsync(new RecallRequest
            {
                SessionId = "s1", Query = Question, Question = Question, QueryEmbedding = new float[8], Options = options,
            }, CancellationToken.None);

    private string ReaderData() => _requests.Should().ContainSingle().Which.DataJson;

    [Fact]
    public void History_notes_are_off_by_default() =>
        RecallOptions.Default.FactSelectionHistoryNotes.Should().BeFalse("HISTORY-NOTES is opt-in until measured");

    [Fact]
    public async Task On_the_reader_is_shown_the_line_with_its_supersession_note_and_the_other_lines_as_before()
    {
        await AskAsync(Selecting(notes: true));

        var data = ReaderData();
        data.Should().Contain("Person 2 drives car 2 (since 2026-12-21; previously car 0)");
        data.Should().Contain("\"Person 1 drives car 1\"").And.Contain("\"Person 6 drives car 6\"");
        _historyReads.Should().ContainEquivalentOf(new[] { "f1", "f2", "f3", "f4", "f5", "f6" },
            "one batched read covers the whole pool the reader is shown");
    }

    [Fact]
    public async Task Off_the_reader_lines_are_bare_and_the_pool_history_is_never_read()
    {
        await AskAsync(Selecting(notes: false));

        ReaderData().Should().NotContain("previously");
        _historyReads.Should().NotContain(ids => ids.Count == 6, "off, only the projection reads, for the kept facts");
    }

    [Fact]
    public async Task With_the_supersession_projection_off_the_reader_is_shown_no_note_and_nothing_is_read()
    {
        // The prompt shows no note then, so neither does the reader.
        await AskAsync(Selecting(notes: true, supersessions: false));

        ReaderData().Should().NotContain("previously");
        _historyReads.Should().BeEmpty();
    }

    [Fact]
    public async Task A_failed_history_read_leaves_the_lines_bare_and_the_reader_still_chooses()
    {
        // Only the reader's read of the whole pool fails; the projection's later read of the kept fact still answers.
        _facts.GetSupersessionPredecessorsAsync(Arg.Is<IReadOnlyList<string>>(ids => ids.Count == 6), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("history read failed"));

        var context = await AskAsync(Selecting(notes: true) with { FactSelectionPicksOnly = true });

        ReaderData().Should().NotContain("previously");
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2");
    }

    [Fact]
    public async Task The_pick_is_the_same_fact_and_the_prompt_gives_it_the_same_note()
    {
        var context = await AskAsync(Selecting(notes: true) with { FactSelectionPicksOnly = true });

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2");
        context.Projection!.Annotations["f2"].SupersessionNote.Should().Be("(since 2026-12-21; previously car 0)");
    }
}
