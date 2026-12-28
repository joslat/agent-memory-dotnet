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
/// ENTITIES-AFTER-PICKS (<see cref="RecallOptions.FactSelectionDropsEntities"/>, strategy BLOCK-CEILING, 28 December 2026): with
/// the fact selection reader on, once a readable reply has placed the reader's picks, the entities block leaves the context.
/// It goes last, so every model request is the one it was without the option. An unreadable reply, a failed reader, the reader
/// off, or the option off (default) keep the entities exactly as before.
/// </summary>
public sealed class FactSelectionDropsEntitiesTests
{
    private const string Question = "Who coaches Sandro's football team?";

    private readonly IShortTermMemoryService _shortTerm = Substitute.For<IShortTermMemoryService>();
    private readonly ILongTermMemoryService _longTerm = Substitute.For<ILongTermMemoryService>();
    private readonly IReasoningMemoryService _reasoning = Substitute.For<IReasoningMemoryService>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly IIdentityAdjudicator _reader = Substitute.For<IIdentityAdjudicator>();

    private static readonly IMemoryIsolationPolicy Policy =
        new DefaultMemoryIsolationPolicy(Options.Create(new MemoryOptions().Isolation), NullLogger<DefaultMemoryIsolationPolicy>.Instance);

    private static readonly DateTimeOffset At = new(2026, 12, 16, 6, 0, 0, TimeSpan.Zero);

    private static Fact F(int i) => new()
    {
        FactId = $"f{i}", Subject = $"Person {i}", Predicate = "plays", Object = $"game {i}", Confidence = 0.9, CreatedAtUtc = At,
    };

    private static Entity E(string id, string name) => new()
    {
        EntityId = id, Name = name, Type = "LOCATION", Confidence = 0.9, CreatedAtUtc = At,
    };

    private static readonly Fact[] Pool = [F(1), F(2), F(3), F(4), F(5), F(6)];
    private static readonly Entity[] Entities = [E("e1", "Football ground"), E("e2", "Team kit")];

    public FactSelectionDropsEntitiesTests()
    {
        _embeddings.EmbedQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new float[8]));
        _embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new float[8]));
        _shortTerm.GetRecentMessagesAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([]));
        _shortTerm.SearchMessagesAsync(Arg.Any<string?>(), Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([]));
        _longTerm.SearchEntitiesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Entity>>(Entities));
        _longTerm.SearchPreferencesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Preference>>([]));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(Pool.Take(call.ArgAt<int>(1)).ToArray()));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<ValidTimeMode>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(Pool.Take(call.ArgAt<int>(2)).ToArray()));
        _reasoning.SearchSimilarTracesAsync(Arg.Any<float[]>(), Arg.Any<bool?>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ReasoningTrace>>([]));
    }

    private MemoryContextAssembler Assembler() =>
        new(_shortTerm, _longTerm, _reasoning, null, _embeddings, TimeProvider.System,
            Options.Create(new MemoryOptions()), NullLogger<MemoryContextAssembler>.Instance, Policy,
            rankingContext: null, truncationStrategies: null, rerankers: null, projectionFeatures: null, workingMemory: null,
            lineJudge: _reader);

    private Task<MemoryContext> AskAsync(RecallOptions options) =>
        Assembler().AssembleContextAsync(new RecallRequest
        {
            SessionId = "s1", UserId = "owner-1", Query = Question, Question = Question, QueryEmbedding = new float[8], Options = options,
        }, CancellationToken.None);

    private void ReaderSays(string reply) =>
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>(reply));

    private static RecallOptions Reader(bool drops = true) => RecallOptions.Default with
    {
        MaxFacts = 4, FactRerankPool = 6, FactSelectionReader = true, FactSelectionPicksOnly = true, FactSelectionDropsEntities = drops,
        Scope = MemoryScope.For("owner-1", false),
    };

    [Fact]
    public void Off_by_default_and_on_in_the_evidence_selection_preset()
    {
        // ENTITIES-AFTER-PICKS joined the preset (28 Dec 2026): the library replay reproduced the free count on four stores.
        RecallOptions.Default.FactSelectionDropsEntities.Should().BeFalse();
        RecallOptions.Default.WithMeasuredSelection().FactSelectionDropsEntities.Should().BeTrue();
        MemoryOptions.CreateRecommended().Recall.FactSelectionDropsEntities.Should().BeFalse("Recommended does not take the preset");
    }

    [Fact]
    public async Task With_a_readable_reply_the_entities_leave_and_the_picks_stay()
    {
        ReaderSays("""{"use":[5,2],"other":[]}""");

        var context = await AskAsync(Reader());

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f5", "f2");
        context.RelevantEntities.Items.Should().BeEmpty();
        context.RelevantEntities.RankedItems.Should().BeEmpty();
    }

    [Fact]
    public async Task An_empty_readable_pick_also_leaves_the_entities_out()
    {
        ReaderSays("""{"use":[],"other":[]}""");

        var context = await AskAsync(Reader());

        context.RelevantFacts.Items.Should().BeEmpty();
        context.RelevantEntities.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Off_the_entities_stay_with_a_readable_reply()
    {
        ReaderSays("""{"use":[5,2],"other":[]}""");

        var context = await AskAsync(Reader(drops: false));

        context.RelevantEntities.Items.Select(e => e.EntityId).Should().Equal("e1", "e2");
    }

    [Fact]
    public async Task A_reply_it_cannot_read_keeps_the_entities()
    {
        ReaderSays("not json");

        var context = await AskAsync(Reader());

        context.RelevantFacts.Items.Should().HaveCount(4, "the search's own top is kept");
        context.RelevantEntities.Items.Select(e => e.EntityId).Should().Equal("e1", "e2");
    }

    [Fact]
    public async Task A_failing_reader_keeps_the_entities()
    {
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("down"));

        var context = await AskAsync(Reader());

        context.RelevantEntities.Items.Select(e => e.EntityId).Should().Equal("e1", "e2");
    }

    [Fact]
    public async Task With_the_reader_off_the_option_changes_nothing()
    {
        var context = await AskAsync(Reader() with { FactSelectionReader = false });

        context.RelevantEntities.Items.Select(e => e.EntityId).Should().Equal("e1", "e2");
        await _reader.DidNotReceiveWithAnyArgs().GetDecisionAsync(default!, default);
    }

    [Fact]
    public async Task Every_model_request_is_the_one_asked_without_the_option()
    {
        var asked = new List<IdentityAdjudicationRequest>();
        _reader.GetDecisionAsync(Arg.Do<IdentityAdjudicationRequest>(asked.Add), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>("""{"use":[5,2],"other":[]}"""));
        var judged = Reader() with { NamesakeLineJudge = true };

        await AskAsync(judged with { FactSelectionDropsEntities = false });
        var without = asked.ToArray();
        asked.Clear();
        var context = await AskAsync(judged);

        asked.Should().BeEquivalentTo(without, o => o.WithStrictOrdering());
        without.Should().NotBeEmpty();
        context.RelevantEntities.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task As_of_a_past_instant_a_readable_reply_also_leaves_the_entities_out()
    {
        ReaderSays("""{"use":[5,2],"other":[]}""");
        _longTerm.SearchEntitiesAsOfAsync(Arg.Any<float[]>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Entity>>(Entities));

        var context = await AskAsOfAsync(Reader());

        context.RelevantEntities.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task As_of_a_past_instant_the_entities_stay_when_off()
    {
        ReaderSays("""{"use":[5,2],"other":[]}""");
        _longTerm.SearchEntitiesAsOfAsync(Arg.Any<float[]>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Entity>>(Entities));

        var context = await AskAsOfAsync(Reader(drops: false));

        context.RelevantEntities.Items.Select(e => e.EntityId).Should().Equal("e1", "e2");
    }

    private Task<MemoryContext> AskAsOfAsync(RecallOptions options)
    {
        _shortTerm.GetRecentMessagesAsOfAsync(Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([]));
        _longTerm.SearchPreferencesAsOfAsync(Arg.Any<float[]>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Preference>>([]));
        _longTerm.SearchFactsAsOfAsync(Arg.Any<float[]>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(Pool.Take(call.ArgAt<int>(2)).ToArray()));
        _reasoning.SearchSimilarTracesAsOfAsync(Arg.Any<float[]>(), Arg.Any<DateTimeOffset>(), Arg.Any<bool?>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ReasoningTrace>>([]));
        return Assembler().AssembleContextAsOfAsync(new RecallRequest
        {
            SessionId = "s1", UserId = "owner-1", Query = Question, Question = Question, QueryEmbedding = new float[8], Options = options,
        }, At, At, CancellationToken.None);
    }
}
