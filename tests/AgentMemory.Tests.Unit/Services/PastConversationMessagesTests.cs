using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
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
/// EPISODES-STATUS (<see cref="RecallOptions.PastConversationMessages"/>): with the selection reader on and an owner, recall
/// searches the owner's other conversations, leaves out a message whose every recorded fact was closed, lets one reader
/// call choose among the rest and adds at most three picks to the relevant messages. Opt-in: off, recall is exactly as before.
/// </summary>
public sealed class PastConversationMessagesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 6, 0, 0, TimeSpan.Zero);
    private const string Question = "Where does Sandro live now?";
    private const string Owner = "alice";

    private readonly IShortTermMemoryService _chat = Substitute.For<IShortTermMemoryService, IOwnedMessageReader, IOwnerPastMessageSearch>();
    private readonly ILongTermMemoryService _longTerm = Substitute.For<ILongTermMemoryService>();
    private readonly IReasoningMemoryService _reasoning = Substitute.For<IReasoningMemoryService>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly TimeProvider _clock = Substitute.For<TimeProvider>();
    private readonly IIdentityAdjudicator _reader = Substitute.For<IIdentityAdjudicator>();
    private readonly List<IdentityAdjudicationRequest> _requests = [];

    private IOwnerPastMessageSearch Past => (IOwnerPastMessageSearch)_chat;

    private static Message M(int i, string session = "old") => new()
    {
        MessageId = $"m{i}", ConversationId = $"c-{session}", SessionId = session, Role = "user",
        Content = $"Message {i} about Sandro.", TimestampUtc = new DateTimeOffset(2026, 3, i, 10, 0, 0, TimeSpan.Zero),
    };

    public PastConversationMessagesTests()
    {
        _clock.GetUtcNow().Returns(Now);
        _embeddings.EmbedQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new float[8]));
        var owned = (IOwnedMessageReader)_chat;
        owned.GetOwnedRecentAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([]));
        owned.SearchOwnedMessagesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(),
                Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<(Message, double)>>([]));
        _longTerm.SearchEntitiesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Entity>>([]));
        _longTerm.SearchPreferencesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Preference>>([]));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Fact>>([]));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<ValidTimeMode>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Fact>>([]));
        _reasoning.SearchSimilarTracesAsync(Arg.Any<float[]>(), Arg.Any<bool?>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ReasoningTrace>>([]));
    }

    private void PastHolds(params (Message Message, bool Corrected)[] found) =>
        Past.SearchOwnerPastMessagesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(),
                Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<(Message, double, bool)>>(found.Select((f, i) => (f.Message, 0.9 - i * 0.01, f.Corrected)).ToArray()));

    private void ReaderSays(string reply) =>
        _reader.GetDecisionAsync(Arg.Do<IdentityAdjudicationRequest>(r => _requests.Add(r)), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>(reply));

    private static RecallOptions On => RecallOptions.Default with
    {
        FactSelectionReader = true, FactRerankPool = 6, MaxFacts = 3, PastConversationMessages = 10,
        Scope = MemoryScope.For(Owner, false),
    };

    private Task<MemoryContext> AskAsync(RecallOptions options, bool strict = true, bool withReader = true, string? owner = Owner,
        IIdentityAdjudicator? judge = null)
    {
        var memory = new MemoryOptions();
        if (strict) memory.Isolation.Mode = MemoryIsolationMode.StrictMultiTenant;
        return new MemoryContextAssembler(_chat, _longTerm, _reasoning, null, _embeddings, _clock,
                Options.Create(memory), NullLogger<MemoryContextAssembler>.Instance,
                new DefaultMemoryIsolationPolicy(Options.Create(memory.Isolation), NullLogger<DefaultMemoryIsolationPolicy>.Instance),
                rankingContext: null, truncationStrategies: null, rerankers: null, projectionFeatures: null,
                lineJudge: judge ?? (withReader ? _reader : null))
            .AssembleContextAsync(new RecallRequest
            {
                SessionId = "ask", UserId = owner, Query = Question, Question = Question, QueryEmbedding = new float[8], Options = options,
            }, CancellationToken.None);
    }

    private static IEnumerable<string> Ids(MemoryContext context) => context.RelevantMessages.Items.Select(m => m.MessageId);

    /// <summary>
    /// An adjudicator that takes one call at a time and refuses a second while the first runs, as
    /// <c>ChatIdentityAdjudicator</c> refuses past its in-flight limit (a host may bound it to one).
    /// </summary>
    private sealed class OneAtATime : IIdentityAdjudicator
    {
        private int _inFlight;
        public int Refused;
        public readonly List<string> Asked = [];

        public async Task<string?> GetDecisionAsync(IdentityAdjudicationRequest request, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _inFlight) > 1)
            {
                Interlocked.Decrement(ref _inFlight);
                Interlocked.Increment(ref Refused);
                throw new InvalidOperationException("The identity adjudicator has reached its in-flight call limit.");
            }
            try
            {
                lock (Asked) Asked.Add(request.SystemInstructions);
                await Task.Delay(40, cancellationToken).ConfigureAwait(false);
                return request.SystemInstructions == PastMessageReader.Instructions
                    ? """{"use":[1],"other":[]}"""
                    : """{"use":[2],"other":[]}""";
            }
            finally { Interlocked.Decrement(ref _inFlight); }
        }
    }

    private static Fact F(int i) => new()
    {
        FactId = $"f{i}", Subject = $"Person {i}", Predicate = "plays", Object = $"game {i}", Confidence = 0.9,
        CreatedAtUtc = Now.AddDays(-3),
    };

    [Fact]
    public async Task The_past_reader_never_runs_beside_the_fact_selection_reader_so_neither_is_refused()
    {
        Fact[] pool = [F(1), F(2), F(3), F(4), F(5), F(6)];
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(pool.Take(call.ArgAt<int>(1)).ToArray()));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<ValidTimeMode>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(pool.Take(call.ArgAt<int>(2)).ToArray()));
        PastHolds((M(1), false), (M(2), false));
        var judge = new OneAtATime();

        var context = await AskAsync(On, judge: judge);

        judge.Refused.Should().Be(0, "a refused fact selection reader would leave the facts in the search's order");
        judge.Asked.Should().Equal(FactSelectionReader.Instructions, PastMessageReader.Instructions);
        context.RelevantFacts.Items.Select(f => f.FactId).First().Should().Be("f2");
        Ids(context).Should().Equal("m1");
    }

    [Fact]
    public void Past_conversation_messages_are_off_by_default() =>
        RecallOptions.Default.PastConversationMessages.Should().Be(0, "EPISODES-STATUS is opt-in until measured");

    [Fact]
    public async Task Off_the_owner_wide_search_and_the_reader_are_never_called()
    {
        PastHolds((M(1), false));
        ReaderSays("""{"use":[1],"other":[]}""");

        var context = await AskAsync(On with { PastConversationMessages = 0 });

        Ids(context).Should().BeEmpty();
        await Past.DidNotReceiveWithAnyArgs().SearchOwnerPastMessagesAsync(default!, default!, default!, default, default, default, default);
        await _reader.DidNotReceiveWithAnyArgs().GetDecisionAsync(default!, default);
    }

    [Fact]
    public async Task On_the_reader_chooses_among_the_owners_past_messages_and_only_its_picks_join_the_relevant_messages()
    {
        PastHolds((M(1), false), (M(2), false), (M(3), false), (M(4), false));
        ReaderSays("""{"use":[3,1],"other":[]}""");

        var context = await AskAsync(On);

        Ids(context).Should().Equal("m3", "m1");
        await Past.Received(1).SearchOwnerPastMessagesAsync(Owner, "ask", Arg.Any<float[]>(), 10, Arg.Any<double>(), null, Arg.Any<CancellationToken>());
        var request = _requests.Should().ContainSingle().Which;
        request.SystemInstructions.Should().Be(PastMessageReader.Instructions);
        request.DataJson.Should().Contain(Question).And.Contain("[2026-03-01] [user]: Message 1 about Sandro.");
    }

    [Fact]
    public async Task A_message_whose_every_claim_was_corrected_is_never_shown_to_the_reader()
    {
        PastHolds((M(1), true), (M(2), false));
        ReaderSays("""{"use":[1],"other":[]}""");

        var context = await AskAsync(On);

        Ids(context).Should().Equal("m2");
        var request = _requests.Should().ContainSingle().Which;
        request.DataJson.Should().NotContain("Message 1").And.Contain("Message 2");
    }

    [Fact]
    public async Task Only_corrected_messages_found_means_no_reader_call()
    {
        PastHolds((M(1), true));
        ReaderSays("""{"use":[1],"other":[]}""");

        var context = await AskAsync(On);

        Ids(context).Should().BeEmpty();
        await _reader.DidNotReceiveWithAnyArgs().GetDecisionAsync(default!, default);
    }

    [Fact]
    public async Task At_most_three_picks_are_kept_and_never_one_named_as_about_another_one()
    {
        PastHolds((M(1), false), (M(2), false), (M(3), false), (M(4), false), (M(5), false));
        ReaderSays("""{"use":[1,2,3,4,5],"other":[2]}""");

        var context = await AskAsync(On);

        Ids(context).Should().Equal("m1", "m3", "m4");
    }

    /// <summary>PAST-KEPT (iteration 399): three picks by default, the cap there was before the option.</summary>
    [Fact]
    public void Past_messages_kept_is_three_by_default() =>
        RecallOptions.Default.PastMessagesKept.Should().Be(3, "PAST-KEPT is opt-in until measured");

    /// <summary>
    /// PAST-KEPT: set higher, that many of the reader's picks join, in its order, still never one named as about another
    /// one; the reader's request is the one it was.
    /// </summary>
    [Fact]
    public async Task With_past_messages_kept_set_that_many_picks_join_in_the_readers_order()
    {
        PastHolds((M(1), false), (M(2), false), (M(3), false), (M(4), false), (M(5), false), (M(6), false), (M(7), false), (M(8), false));
        ReaderSays("""{"use":[8,1,2,3,4,5,6,7],"other":[2]}""");

        var context = await AskAsync(On with { PastMessagesKept = 6 });
        var request = _requests.Should().ContainSingle().Which;

        Ids(context).Should().Equal("m8", "m1", "m3", "m4", "m5", "m6");
        _requests.Clear();
        await AskAsync(On);
        _requests.Should().ContainSingle().Which.DataJson.Should().Be(request.DataJson);
        request.SystemInstructions.Should().Be(_requests[0].SystemInstructions);
    }

    /// <summary>PAST-KEPT: a value below one keeps one pick, so the option can never turn the past messages off.</summary>
    [Fact]
    public async Task Past_messages_kept_below_one_keeps_one_pick()
    {
        PastHolds((M(1), false), (M(2), false));
        ReaderSays("""{"use":[2,1],"other":[]}""");

        var context = await AskAsync(On with { PastMessagesKept = 0 });

        Ids(context).Should().Equal("m2");
    }

    [Fact]
    public async Task Without_the_selection_reader_or_an_owner_nothing_is_searched()
    {
        PastHolds((M(1), false));
        ReaderSays("""{"use":[1],"other":[]}""");

        (await AskAsync(On with { FactSelectionReader = false })).RelevantMessages.Items.Should().BeEmpty();
        (await AskAsync(On, withReader: false)).RelevantMessages.Items.Should().BeEmpty();
        (await AskAsync(On with { Scope = null }, strict: false, owner: null)).RelevantMessages.Items.Should().BeEmpty();

        await Past.DidNotReceiveWithAnyArgs().SearchOwnerPastMessagesAsync(default!, default!, default!, default, default, default, default);
    }

    [Fact]
    public async Task Outside_strict_chat_the_owners_past_is_still_read_by_owner()
    {
        PastHolds((M(1), false), (M(2), false));
        ReaderSays("""{"use":[2],"other":[]}""");

        var context = await AskAsync(On with { Scope = null }, strict: false);

        Ids(context).Should().Equal("m2");
        await Past.Received(1).SearchOwnerPastMessagesAsync(Owner, "ask", Arg.Any<float[]>(), 10, Arg.Any<double>(), null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_unreadable_reply_adds_nothing()
    {
        PastHolds((M(1), false), (M(2), false));
        ReaderSays("I cannot tell.");

        (await AskAsync(On)).RelevantMessages.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task A_failing_reader_or_search_adds_nothing_and_recall_goes_on()
    {
        PastHolds((M(1), false));
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("down"));

        (await AskAsync(On)).RelevantMessages.Items.Should().BeEmpty();

        Past.SearchOwnerPastMessagesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(),
                Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("store down"));

        (await AskAsync(On)).RelevantMessages.Items.Should().BeEmpty();
    }

    private void ClosuresHold(params (Message Message, bool Corrected, bool PartlyCorrected)[] found) =>
        Past.SearchOwnerPastMessageClosuresAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(),
                Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<(Message, double, bool, bool)>>(
                found.Select((f, i) => (f.Message, 0.9 - i * 0.01, f.Corrected, f.PartlyCorrected)).ToArray()));

    /// <summary>STALE-SOURCE (iteration 392): off by default, and off the closure search is never made (byte-identical).</summary>
    [Fact]
    public async Task Partly_corrected_withholding_is_off_by_default_and_off_the_closure_search_is_never_made()
    {
        RecallOptions.Default.PastMessagesWithheldWhenPartlyCorrected.Should().BeFalse("STALE-SOURCE is opt-in until measured");
        PastHolds((M(1), false), (M(2), false));
        ClosuresHold((M(1), false, true), (M(2), false, false));
        ReaderSays("""{"use":[1,2],"other":[]}""");

        var context = await AskAsync(On);

        Ids(context).Should().Equal("m1", "m2");
        await Past.DidNotReceiveWithAnyArgs().SearchOwnerPastMessageClosuresAsync(default!, default!, default!, default, default, default, default);
    }

    /// <summary>
    /// STALE-SOURCE: on, a message with any closed recorded fact never reaches the reader, as a message whose every fact was
    /// closed never does; the others are offered in the search's order, and only the closure search is made.
    /// </summary>
    [Fact]
    public async Task On_a_partly_corrected_past_message_never_reaches_the_reader()
    {
        PastHolds((M(1), false), (M(2), false), (M(3), true), (M(4), false));
        ClosuresHold((M(1), false, true), (M(2), false, false), (M(3), true, true), (M(4), false, false));
        ReaderSays("""{"use":[1,2],"other":[]}""");

        var context = await AskAsync(On with { PastMessagesWithheldWhenPartlyCorrected = true });

        Ids(context).Should().Equal("m2", "m4");
        var request = _requests.Should().ContainSingle().Which;
        request.DataJson.Should().Contain("Message 2 about Sandro.").And.Contain("Message 4 about Sandro.")
            .And.NotContain("Message 1 about Sandro.").And.NotContain("Message 3 about Sandro.");
        await Past.Received(1).SearchOwnerPastMessageClosuresAsync(Owner, "ask", Arg.Any<float[]>(), 10, Arg.Any<double>(), null, Arg.Any<CancellationToken>());
        await Past.DidNotReceiveWithAnyArgs().SearchOwnerPastMessagesAsync(default!, default!, default!, default, default, default, default);
    }

    /// <summary>STALE-SOURCE: on, when every found message is withheld, the reader is not called and nothing is added.</summary>
    [Fact]
    public async Task On_with_every_message_partly_corrected_the_reader_is_not_called()
    {
        PastHolds((M(1), false), (M(2), true));
        ClosuresHold((M(1), false, true), (M(2), true, true));
        ReaderSays("""{"use":[1],"other":[]}""");

        var context = await AskAsync(On with { PastMessagesWithheldWhenPartlyCorrected = true });

        Ids(context).Should().BeEmpty();
        await _reader.DidNotReceiveWithAnyArgs().GetDecisionAsync(default!, default);
    }

    /// <summary>
    /// STALE-SOURCE: a search that only knows whether every fact was closed answers the closure search through the default:
    /// partly corrected is then exactly corrected, so nothing more is withheld than without the option.
    /// </summary>
    [Fact]
    public async Task The_default_closure_search_maps_corrected_to_partly_corrected()
    {
        IOwnerPastMessageSearch search = new OnlyCorrected();

        var found = await search.SearchOwnerPastMessageClosuresAsync(Owner, "ask", new float[8], 10, 0.5, null);

        found.Select(f => (f.Message.MessageId, f.Corrected, f.PartlyCorrected)).Should().Equal(("m1", false, false), ("m2", true, true));
    }

    private sealed class OnlyCorrected : IOwnerPastMessageSearch
    {
        public Task<IReadOnlyList<(Message Message, double Score, bool Corrected)>> SearchOwnerPastMessagesAsync(string ownerId,
            string currentSessionId, float[] queryEmbedding, int limit, double minScore, DateTimeOffset? asOfUtc,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<(Message, double, bool)>>([(M(1), 0.9, false), (M(2), 0.8, true)]);
    }

    [Fact]
    public void A_past_line_is_the_message_with_its_day_and_role()
    {
        PastMessageReader.Line(M(7)).Should().Be("[2026-03-07] [user]: Message 7 about Sandro.");
    }

    /// <summary>
    /// READERS-TOGETHER: answers as <see cref="OneAtATime"/> does, without its limit, and holds the fact selection reader's reply
    /// until the past reader's request has come (at most five seconds).
    /// </summary>
    private sealed class PastWhileReading : IIdentityAdjudicator
    {
        private readonly TaskCompletionSource _pastAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly List<string> Events = [];

        public async Task<string?> GetDecisionAsync(IdentityAdjudicationRequest request, CancellationToken cancellationToken = default)
        {
            var past = request.SystemInstructions == PastMessageReader.Instructions;
            lock (Events) Events.Add(past ? "past>" : "reader>");
            if (past) _pastAsked.TrySetResult();
            else await Task.WhenAny(_pastAsked.Task, Task.Delay(TimeSpan.FromSeconds(5), cancellationToken)).ConfigureAwait(false);
            lock (Events) Events.Add(past ? "past<" : "reader<");
            return past ? """{"use":[1],"other":[]}""" : """{"use":[2],"other":[]}""";
        }
    }

    [Fact]
    public async Task Together_the_past_reader_is_asked_while_the_fact_selection_reader_runs_and_keeps_what_it_kept_one_at_a_time()
    {
        Fact[] pool = [F(1), F(2), F(3), F(4), F(5), F(6)];
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(pool.Take(call.ArgAt<int>(1)).ToArray()));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<ValidTimeMode>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(pool.Take(call.ArgAt<int>(2)).ToArray()));
        PastHolds((M(1), false), (M(2), false));
        var before = await AskAsync(On, judge: new OneAtATime());
        var judge = new PastWhileReading();

        var after = await AskAsync(On with { ReadersTogether = true }, judge: judge);

        judge.Events.IndexOf("past>").Should().BeLessThan(judge.Events.IndexOf("reader<"), "the past reader is asked while the fact reader's call runs");
        after.RelevantFacts.Items.Select(f => f.FactId).Should().Equal(before.RelevantFacts.Items.Select(f => f.FactId));
        Ids(after).Should().Equal(Ids(before)).And.Equal("m1");
    }

    [Fact]
    public async Task Together_with_nothing_found_in_past_conversations_no_past_reader_is_asked()
    {
        Fact[] pool = [F(1), F(2), F(3), F(4), F(5), F(6)];
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(pool.Take(call.ArgAt<int>(1)).ToArray()));
        PastHolds();
        var judge = new OneAtATime();

        var context = await AskAsync(On with { ReadersTogether = true }, judge: judge);

        judge.Asked.Should().Equal(FactSelectionReader.Instructions);
        Ids(context).Should().BeEmpty();
    }
}
