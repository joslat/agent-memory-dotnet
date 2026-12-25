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
/// PROFILE-GATE (<see cref="RecallOptions.FactSelectionProfileMinPicks"/>, review 10 step 2c): with the fact selection reader
/// on, once a readable reply has put at least that many facts in the context, the profile block (the owner's compiled working
/// memory) is left out. Fewer facts, an unreadable reply, a failed reader, the reader off, or the option at 0 (default) keep the
/// profile exactly as before.
/// </summary>
public sealed class FactSelectionProfileGateTests
{
    private const string Question = "Who coaches Sandro's football team?";
    private const string Profile = "Stable facts:\nworks at Acme";

    private readonly IShortTermMemoryService _shortTerm = Substitute.For<IShortTermMemoryService>();
    private readonly ILongTermMemoryService _longTerm = Substitute.For<ILongTermMemoryService>();
    private readonly IReasoningMemoryService _reasoning = Substitute.For<IReasoningMemoryService>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly IWorkingMemoryService _block = Substitute.For<IWorkingMemoryService>();
    private readonly IIdentityAdjudicator _reader = Substitute.For<IIdentityAdjudicator>();

    private static readonly IMemoryIsolationPolicy Policy =
        new DefaultMemoryIsolationPolicy(Options.Create(new MemoryOptions().Isolation), NullLogger<DefaultMemoryIsolationPolicy>.Instance);

    private static Fact F(int i) => new()
    {
        FactId = $"f{i}", Subject = $"Person {i}", Predicate = "plays", Object = $"game {i}", Confidence = 0.9,
        CreatedAtUtc = new DateTimeOffset(2026, 12, 16, 6, 0, 0, TimeSpan.Zero),
    };

    private static readonly Fact[] Pool = [F(1), F(2), F(3), F(4), F(5), F(6)];

    public FactSelectionProfileGateTests()
    {
        _embeddings.EmbedQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new float[8]));
        _embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new float[8]));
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
        _block.GetAsync("owner-1", Arg.Any<CancellationToken>()).Returns(Task.FromResult<WorkingMemoryBlock?>(new WorkingMemoryBlock
        {
            OwnerId = "owner-1", Text = Profile, BuiltAtUtc = DateTimeOffset.UtcNow, ContentHash = "h",
        }));
    }

    private Task<MemoryContext> AskAsync(RecallOptions options) =>
        new MemoryContextAssembler(_shortTerm, _longTerm, _reasoning, null, _embeddings, TimeProvider.System,
                Options.Create(new MemoryOptions()), NullLogger<MemoryContextAssembler>.Instance, Policy,
                rankingContext: null, truncationStrategies: null, rerankers: null, projectionFeatures: null, workingMemory: _block,
                lineJudge: _reader)
            .AssembleContextAsync(new RecallRequest
            {
                SessionId = "s1", UserId = "owner-1", Query = Question, Question = Question, QueryEmbedding = new float[8], Options = options,
            }, CancellationToken.None);

    private void ReaderSays(string reply) =>
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>(reply));

    private static RecallOptions Gated(int minPicks, bool picksOnly = true) => RecallOptions.Default with
    {
        MaxFacts = 4, FactRerankPool = 6, FactSelectionReader = true, FactSelectionPicksOnly = picksOnly, FactSelectionProfileMinPicks = minPicks,
        Scope = MemoryScope.For("owner-1", false),
    };

    [Fact]
    public void Off_by_default()
    {
        RecallOptions.Default.FactSelectionProfileMinPicks.Should().Be(0);
        RecallOptions.Default.WithMeasuredSelection().FactSelectionProfileMinPicks.Should().Be(0);
    }

    [Fact]
    public async Task With_as_many_picks_as_the_gate_the_profile_is_left_out_and_the_picks_stay()
    {
        ReaderSays("""{"use":[5,2,4],"other":[]}""");

        var context = await AskAsync(Gated(3));

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f5", "f2", "f4");
        context.WorkingMemoryBlock.Should().BeNull();
    }

    [Fact]
    public async Task With_fewer_picks_than_the_gate_the_profile_stays()
    {
        ReaderSays("""{"use":[5,2],"other":[]}""");

        var context = await AskAsync(Gated(3));

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f5", "f2");
        context.WorkingMemoryBlock.Should().Be(Profile);
    }

    [Fact]
    public async Task An_empty_pick_keeps_the_profile()
    {
        ReaderSays("""{"use":[],"other":[]}""");

        var context = await AskAsync(Gated(1));

        context.RelevantFacts.Items.Should().BeEmpty();
        context.WorkingMemoryBlock.Should().Be(Profile);
    }

    [Fact]
    public async Task A_reply_it_cannot_read_keeps_the_profile_even_with_many_facts()
    {
        ReaderSays("not json");

        var context = await AskAsync(Gated(3));

        context.RelevantFacts.Items.Should().HaveCount(4, "the search's own top is kept");
        context.WorkingMemoryBlock.Should().Be(Profile);
    }

    [Fact]
    public async Task A_failing_reader_keeps_the_profile()
    {
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("down"));

        var context = await AskAsync(Gated(3));

        context.WorkingMemoryBlock.Should().Be(Profile);
    }

    [Fact]
    public async Task With_padding_only_the_readers_own_picks_count_not_the_fill()
    {
        ReaderSays("""{"use":[5],"other":[]}""");

        var context = await AskAsync(Gated(3, picksOnly: false));

        context.RelevantFacts.Items.Should().HaveCount(4, "one pick, then the search's order");
        context.WorkingMemoryBlock.Should().Be(Profile);
    }

    [Fact]
    public async Task With_padding_enough_own_picks_leave_the_profile_out()
    {
        ReaderSays("""{"use":[5,2,4],"other":[]}""");

        var context = await AskAsync(Gated(3, picksOnly: false));

        context.RelevantFacts.Items.Should().HaveCount(4);
        context.WorkingMemoryBlock.Should().BeNull();
    }

    [Fact]
    public async Task At_zero_the_profile_stays_with_many_picks()
    {
        ReaderSays("""{"use":[5,2,4],"other":[]}""");

        var context = await AskAsync(Gated(0));

        context.WorkingMemoryBlock.Should().Be(Profile);
    }

    [Fact]
    public async Task With_the_reader_off_the_gate_changes_nothing()
    {
        var context = await AskAsync(Gated(1) with { FactSelectionReader = false });

        context.RelevantFacts.Items.Should().NotBeEmpty();
        context.WorkingMemoryBlock.Should().Be(Profile);
        await _reader.DidNotReceiveWithAnyArgs().GetDecisionAsync(default!, default);
    }
}
