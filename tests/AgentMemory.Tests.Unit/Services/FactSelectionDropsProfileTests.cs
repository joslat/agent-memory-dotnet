using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace AgentMemory.Tests.Unit.Services;

/// <summary>
/// PROFILE-YIELDS (<see cref="RecallOptions.FactSelectionDropsProfile"/>): once the fact selection reader has picked the facts
/// from a readable reply, recall leaves the profile block out. A reply it cannot read, a failed call or no reader keeps the
/// profile as before. Opt-in: off, the profile is shown whole and the reader's request is unchanged.
/// </summary>
public sealed class FactSelectionDropsProfileTests
{
    private const string Owner = "alice";
    private const string Question = "Where does Sandro live now?";
    private const string Profile = "Stable facts:\nSandro lives in Batumi\nKey entities:\nSandro (PERSON)";

    private readonly IShortTermMemoryService _chat = Substitute.For<IShortTermMemoryService>();
    private readonly ILongTermMemoryService _longTerm = Substitute.For<ILongTermMemoryService>();
    private readonly IReasoningMemoryService _reasoning = Substitute.For<IReasoningMemoryService>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly IWorkingMemoryService _profile = Substitute.For<IWorkingMemoryService>();
    private readonly IIdentityAdjudicator _reader = Substitute.For<IIdentityAdjudicator>();
    private readonly List<IdentityAdjudicationRequest> _requests = [];

    private static Fact F(int i) => new()
    {
        FactId = $"f{i}", Subject = $"Person {i}", Predicate = "plays", Object = $"game {i}", Confidence = 0.9,
        CreatedAtUtc = DateTimeOffset.UtcNow.AddDays(-3),
    };

    public FactSelectionDropsProfileTests()
    {
        Fact[] pool = [F(1), F(2), F(3), F(4), F(5), F(6)];
        _embeddings.EmbedQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new float[8]));
        _longTerm.SearchEntitiesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Entity>>([]));
        _longTerm.SearchPreferencesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Preference>>([]));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(pool.Take(call.ArgAt<int>(1)).ToArray()));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<ValidTimeMode>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(pool.Take(call.ArgAt<int>(2)).ToArray()));
        _reasoning.SearchSimilarTracesAsync(Arg.Any<float[]>(), Arg.Any<bool?>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ReasoningTrace>>([]));
        _profile.GetAsync(Owner, Arg.Any<CancellationToken>()).Returns(Task.FromResult<WorkingMemoryBlock?>(new WorkingMemoryBlock
        {
            OwnerId = Owner, Text = Profile, BuiltAtUtc = DateTimeOffset.UtcNow, ContentHash = "h",
        }));
    }

    private void ReaderSays(string reply) =>
        _reader.GetDecisionAsync(Arg.Do<IdentityAdjudicationRequest>(r => _requests.Add(r)), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>(reply));

    private static RecallOptions On => RecallOptions.Default with
    {
        FactSelectionReader = true, FactSelectionPicksOnly = true, FactRerankPool = 6, MaxFacts = 3,
        FactSelectionDropsProfile = true, Scope = MemoryScope.For(Owner, false),
    };

    private Task<MemoryContext> AskAsync(RecallOptions options) =>
        new MemoryContextAssembler(_chat, _longTerm, _reasoning, null, _embeddings, TimeProvider.System,
                Options.Create(new MemoryOptions()), NullLogger<MemoryContextAssembler>.Instance,
                new DefaultMemoryIsolationPolicy(Options.Create(new MemoryOptions().Isolation), NullLogger<DefaultMemoryIsolationPolicy>.Instance),
                rankingContext: null, truncationStrategies: null, rerankers: null, projectionFeatures: null, workingMemory: _profile,
                lineJudge: _reader)
            .AssembleContextAsync(new RecallRequest
            {
                SessionId = "ask", UserId = Owner, Query = Question, Question = Question, QueryEmbedding = new float[8], Options = options,
            }, CancellationToken.None);

    private IdentityAdjudicationRequest[] FactReads => _requests.Where(r => r.SystemInstructions == FactSelectionReader.Instructions).ToArray();

    [Fact]
    public void Dropping_the_profile_under_selection_is_off_by_default() =>
        RecallOptions.Default.FactSelectionDropsProfile.Should().BeFalse("PROFILE-YIELDS is opt-in until measured");

    [Fact]
    public async Task Off_the_profile_is_shown_whole_beside_the_readers_picks()
    {
        ReaderSays("""{"use":[2],"other":[]}""");

        var context = await AskAsync(On with { FactSelectionDropsProfile = false });

        context.WorkingMemoryBlock.Should().Be(Profile);
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2");
    }

    [Fact]
    public async Task On_a_readable_reply_leaves_the_profile_out_and_keeps_the_picks()
    {
        ReaderSays("""{"use":[2,4],"other":[]}""");

        var context = await AskAsync(On);

        context.WorkingMemoryBlock.Should().BeNull();
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2", "f4");
    }

    [Fact]
    public async Task On_the_readers_request_is_the_same_as_with_the_option_off()
    {
        ReaderSays("""{"use":[2],"other":[]}""");
        await AskAsync(On with { FactSelectionDropsProfile = false });
        await AskAsync(On);

        FactReads.Should().HaveCount(2);
        FactReads[1].DataJson.Should().Be(FactReads[0].DataJson);
    }

    [Fact]
    public async Task On_a_readable_reply_with_no_pick_also_leaves_the_profile_out()
    {
        ReaderSays("""{"use":[],"other":[]}""");

        var context = await AskAsync(On);

        context.WorkingMemoryBlock.Should().BeNull();
        context.RelevantFacts.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task On_a_reply_the_reader_cannot_read_keeps_the_profile()
    {
        ReaderSays("not json");

        var context = await AskAsync(On);

        context.WorkingMemoryBlock.Should().Be(Profile);
    }

    [Fact]
    public async Task On_a_failed_reader_call_keeps_the_profile()
    {
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<string?>(new InvalidOperationException("down")));

        var context = await AskAsync(On);

        context.WorkingMemoryBlock.Should().Be(Profile);
    }

    [Fact]
    public async Task On_without_the_selection_reader_the_profile_is_kept_and_no_reader_is_asked()
    {
        ReaderSays("""{"use":[2],"other":[]}""");

        var context = await AskAsync(On with { FactSelectionReader = false, FactSelectionPicksOnly = false });

        context.WorkingMemoryBlock.Should().Be(Profile);
        FactReads.Should().BeEmpty();
    }
}
