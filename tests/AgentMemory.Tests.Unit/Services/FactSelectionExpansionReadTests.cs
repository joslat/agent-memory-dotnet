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
/// ONE-DECISION (<see cref="RecallOptions.FactSelectionExpansionRead"/>): with the fact selection reader picking alone, the facts
/// identity expansion adds are not appended after the picks; the reader reads its pool again with those facts after it, and
/// the facts are its picks. Expansion adding nothing, a reply it cannot read or the option off: exactly as before.
/// </summary>
public sealed class FactSelectionExpansionReadTests
{
    private const string Owner = "alice";
    private const string Question = "Where does Sandro live now?";

    private readonly IShortTermMemoryService _chat = Substitute.For<IShortTermMemoryService>();
    private readonly ILongTermMemoryService _longTerm = Substitute.For<ILongTermMemoryService>();
    private readonly IReasoningMemoryService _reasoning = Substitute.For<IReasoningMemoryService>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly IIdentityAdjudicator _reader = Substitute.For<IIdentityAdjudicator>();
    private readonly List<IdentityAdjudicationRequest> _requests = [];
    private IReadOnlyList<Fact> _expansion = [];

    private static Fact F(int i) => new()
    {
        FactId = $"f{i}", Subject = $"Person {i}", Predicate = "plays", Object = $"game {i}", Confidence = 0.9,
        CreatedAtUtc = DateTimeOffset.UtcNow.AddDays(-3),
    };

    private Fact[] _pool = [F(1), F(2), F(3), F(4), F(5), F(6)];

    public FactSelectionExpansionReadTests()
    {
        _embeddings.EmbedQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new float[8]));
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
        _reasoning.SearchSimilarTracesAsync(Arg.Any<float[]>(), Arg.Any<bool?>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ReasoningTrace>>([]));
    }

    private void ReaderSays(params string[] replies) =>
        _reader.GetDecisionAsync(Arg.Do<IdentityAdjudicationRequest>(r => _requests.Add(r)), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>(replies[0]), replies.Skip(1).Select(r => Task.FromResult<string?>(r)).ToArray());

    private static RecallOptions On => RecallOptions.Default with
    {
        FactSelectionReader = true, FactSelectionPicksOnly = true, FactRerankPool = 6, MaxFacts = 3,
        ExpandFactsByIdentity = true, FactSelectionExpansionRead = true, Scope = MemoryScope.For(Owner, false),
    };

    private Task<MemoryContext> AskAsync(RecallOptions options) =>
        new MemoryContextAssembler(_chat, _longTerm, _reasoning, null, _embeddings, TimeProvider.System,
                Options.Create(new MemoryOptions()), NullLogger<MemoryContextAssembler>.Instance,
                new DefaultMemoryIsolationPolicy(Options.Create(new MemoryOptions().Isolation), NullLogger<DefaultMemoryIsolationPolicy>.Instance),
                rankingContext: null, truncationStrategies: null, rerankers: null, projectionFeatures: null, workingMemory: null,
                lineJudge: _reader)
            .AssembleContextAsync(new RecallRequest
            {
                SessionId = "ask", UserId = Owner, Query = Question, Question = Question, QueryEmbedding = new float[8], Options = options,
            }, CancellationToken.None);

    private IdentityAdjudicationRequest[] FactReads => _requests.Where(r => r.SystemInstructions == FactSelectionReader.Instructions).ToArray();

    private static int Lines(IdentityAdjudicationRequest r) =>
        System.Text.Json.JsonDocument.Parse(r.DataJson).RootElement.GetProperty("lines").GetArrayLength();

    [Fact]
    public void Reading_the_expansion_is_off_by_default() =>
        RecallOptions.Default.FactSelectionExpansionRead.Should().BeFalse("ONE-DECISION is opt-in until measured");

    [Fact]
    public async Task Off_the_expanded_facts_follow_the_picks_after_one_read()
    {
        _expansion = [F(7), F(5)];
        ReaderSays("""{"use":[2],"other":[]}""");

        var context = await AskAsync(On with { FactSelectionExpansionRead = false });

        FactReads.Should().HaveCount(1);
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2", "f7", "f5");
    }

    [Fact]
    public async Task On_the_reader_reads_its_pool_again_with_the_new_expanded_facts_and_the_facts_are_its_picks()
    {
        _expansion = [F(7), F(5)];
        ReaderSays("""{"use":[2],"other":[]}""", """{"use":[2,7],"other":[]}""");

        var context = await AskAsync(On);

        FactReads.Should().HaveCount(2);
        Lines(FactReads[0]).Should().Be(6);
        Lines(FactReads[1]).Should().Be(7, "the pool, then the one expanded fact it did not hold (f5 is already in it)");
        FactReads[1].DataJson.Should().Contain("game 7");
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2", "f7");
    }

    [Fact]
    public async Task On_an_expanded_fact_the_reader_does_not_pick_is_left_out()
    {
        _expansion = [F(7)];
        ReaderSays("""{"use":[2],"other":[]}""", """{"use":[2],"other":[7]}""");

        var context = await AskAsync(On);

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2");
    }

    [Fact]
    public async Task On_with_nothing_expanded_there_is_one_read_as_before()
    {
        _expansion = [];
        ReaderSays("""{"use":[2,4],"other":[]}""");

        var context = await AskAsync(On);

        FactReads.Should().HaveCount(1);
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2", "f4");
    }

    [Fact]
    public async Task On_an_unreadable_second_reply_keeps_the_picks_and_the_expanded_facts_as_before()
    {
        _expansion = [F(7), F(5)];
        ReaderSays("""{"use":[2],"other":[]}""", "not json");

        var context = await AskAsync(On);

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2", "f7", "f5");
    }

    [Fact]
    public async Task On_a_failed_second_call_keeps_the_picks_and_the_expanded_facts_as_before()
    {
        _expansion = [F(7)];
        var calls = 0;
        _reader.GetDecisionAsync(Arg.Do<IdentityAdjudicationRequest>(r => _requests.Add(r)), Arg.Any<CancellationToken>())
            .Returns(_ => ++calls == 1 ? Task.FromResult<string?>("""{"use":[2],"other":[]}""") : throw new InvalidOperationException("down"));

        var context = await AskAsync(On);

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2", "f7");
    }

    [Fact]
    public async Task On_without_picks_only_the_expansion_is_appended_after_one_read()
    {
        _expansion = [F(7)];
        ReaderSays("""{"use":[2],"other":[]}""");

        var context = await AskAsync(On with { FactSelectionPicksOnly = false });

        FactReads.Should().HaveCount(1);
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Contain("f7");
    }

    [Fact]
    public async Task On_another_owners_expanded_fact_is_not_shown_to_the_reader_and_follows_its_picks()
    {
        Fact Mine(int i) => F(i) with { OwnerId = Owner };
        _pool = [Mine(1), Mine(2), Mine(3), Mine(4), Mine(5), Mine(6)];
        _expansion = [F(7) with { OwnerId = "bob" }, Mine(8)];
        ReaderSays("""{"use":[2],"other":[]}""", """{"use":[2,7],"other":[]}""");

        var context = await AskAsync(On with { Scope = MemoryScope.For(Owner, true) });

        FactReads.Should().HaveCount(2);
        Lines(FactReads[1]).Should().Be(7, "the owner's pool and the owner's one new fact; bob's fact is not the owner's to read");
        FactReads[1].DataJson.Should().NotContain("game 7");
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2", "f8", "f7");
    }

    [Fact]
    public async Task On_the_first_read_is_the_same_request_as_with_the_option_off()
    {
        _expansion = [F(7)];
        ReaderSays("""{"use":[2],"other":[]}""");
        await AskAsync(On with { FactSelectionExpansionRead = false });
        var off = FactReads[0].DataJson;
        _requests.Clear();
        ReaderSays("""{"use":[2],"other":[]}""", """{"use":[2],"other":[]}""");
        await AskAsync(On);

        FactReads[0].DataJson.Should().Be(off);
    }
}
