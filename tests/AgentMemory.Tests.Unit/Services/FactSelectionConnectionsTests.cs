using System.Text.Json;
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
/// CHAIN-POOL (<see cref="RecallOptions.FactSelectionConnections"/>): with the fact selection reader on and an owner, the
/// owner's live connections follow the facts in the reader's pool, and the connections it picks lead the relationships
/// section. A question about "my sister's husband" names nobody, so the connection between the two never reached recall.
/// Opt-in: off, the reader's request and the context are exactly as before.
/// </summary>
public sealed class FactSelectionConnectionsTests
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

    public FactSelectionConnectionsTests()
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


    private static Fact F(int i) => new()
    {
        FactId = $"f{i}", Subject = $"Person {i}", Predicate = "plays", Object = $"game {i}", Confidence = 0.9,
        CreatedAtUtc = Now.AddDays(-3),
    };

    private static RecalledRelationship C(int i, string source, string type, string target) => new()
    {
        SourceName = source, TargetName = target,
        Relationship = new Relationship
        {
            RelationshipId = $"r{i}", SourceEntityId = $"e-{source}", TargetEntityId = $"e-{target}", RelationshipType = type,
            Confidence = 0.9, OwnerId = Owner, CreatedAtUtc = Now.AddDays(-i),
        },
    };

    private void FactsHold(params Fact[] pool)
    {
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(pool.Take(call.ArgAt<int>(1)).ToArray()));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<ValidTimeMode>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(pool.Take(call.ArgAt<int>(2)).ToArray()));
    }

    private void OwnerConnects(params RecalledRelationship[] connections) =>
        _longTerm.GetOwnerRelationshipsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<RecalledRelationship>>(connections));

    private static string[] Lines(IdentityAdjudicationRequest request)
    {
        using var data = JsonDocument.Parse(request.DataJson);
        return data.RootElement.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("text").GetString()!).ToArray();
    }

    private static RecallOptions Picks => On with { PastConversationMessages = 0, FactSelectionPicksOnly = true };

    [Fact]
    public async Task Off_by_default_no_connections_are_read_and_the_reader_sees_the_facts_alone()
    {
        RecallOptions.Default.FactSelectionConnections.Should().Be(0);
        FactsHold(F(1), F(2), F(3), F(4), F(5), F(6));
        OwnerConnects(C(1, "Marta Ruiz", "HUSBAND", "Tomas Gil"));
        ReaderSays("""{"use":[2],"other":[]}""");

        var context = await AskAsync(Picks);

        await _longTerm.DidNotReceiveWithAnyArgs().GetOwnerRelationshipsAsync(default, default, default!, default);
        Lines(_requests.Should().ContainSingle().Which).Should().HaveCount(6);
        context.RelevantRelationships.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task On_the_owners_connections_follow_the_facts_in_the_readers_pool()
    {
        FactsHold(F(1), F(2), F(3), F(4), F(5), F(6));
        OwnerConnects(C(1, "Marta Ruiz", "HUSBAND", "Tomas Gil"), C(2, "Ana", "WORKS_WITH", "Marta Ruiz"));
        ReaderSays("""{"use":[2],"other":[]}""");

        await AskAsync(Picks with { FactSelectionConnections = 40 });

        await _longTerm.Received(1).GetOwnerRelationshipsAsync(40, Now, Arg.Is<MemoryScope>(s => s.OwnerId == Owner), Arg.Any<CancellationToken>());
        var lines = Lines(_requests.Should().ContainSingle().Which);
        lines.Should().HaveCount(8);
        lines[6..].Should().Equal("Marta Ruiz -[HUSBAND]-> Tomas Gil", "Ana -[WORKS_WITH]-> Marta Ruiz");
    }

    [Fact]
    public async Task A_picked_connection_leads_the_relationships_and_the_fact_picks_are_unchanged()
    {
        FactsHold(F(1), F(2), F(3), F(4), F(5), F(6));
        OwnerConnects(C(1, "Marta Ruiz", "HUSBAND", "Tomas Gil"), C(2, "Ana", "WORKS_WITH", "Marta Ruiz"));
        ReaderSays("""{"use":[2,7],"other":[]}""");

        var context = await AskAsync(Picks with { FactSelectionConnections = 40 });

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2");
        context.RelevantRelationships.Items.Select(r => r.Relationship.RelationshipId).Should().Equal("r1");
    }

    [Fact]
    public async Task A_picked_connection_identity_has_not_linked_reaches_the_relationships_by_the_writers_names()
    {
        FactsHold(F(1), F(2), F(3), F(4), F(5), F(6));
        var unlinked = C(1, "Marta Ruiz", "HUSBAND", "Tomas Gil");
        unlinked = unlinked with { Relationship = unlinked.Relationship with { SourceEntityId = "", TargetEntityId = "" } };
        OwnerConnects(unlinked, C(2, "Ana", "WORKS_WITH", "Marta Ruiz"));
        ReaderSays("""{"use":[7],"other":[]}""");

        var context = await AskAsync(Picks with { FactSelectionConnections = 40 });

        Lines(_requests.Should().ContainSingle().Which)[6].Should().Be("Marta Ruiz -[HUSBAND]-> Tomas Gil");
        context.RelevantRelationships.Items.Should().ContainSingle(r => r.Relationship.RelationshipId == "r1")
            .Which.SourceName.Should().Be("Marta Ruiz");
    }

    [Fact]
    public async Task A_connection_named_as_about_another_one_or_not_picked_is_not_added()
    {
        FactsHold(F(1), F(2), F(3), F(4), F(5), F(6));
        OwnerConnects(C(1, "Marta Ruiz", "HUSBAND", "Tomas Gil"), C(2, "Ana", "WORKS_WITH", "Marta Ruiz"));
        ReaderSays("""{"use":[1],"other":[7]}""");

        var context = await AskAsync(Picks with { FactSelectionConnections = 40 });

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f1");
        context.RelevantRelationships.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task A_failing_read_or_no_owner_leaves_the_reader_with_the_facts_alone_and_recall_goes_on()
    {
        FactsHold(F(1), F(2), F(3), F(4), F(5), F(6));
        _longTerm.GetOwnerRelationshipsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("store down"));
        ReaderSays("""{"use":[2],"other":[]}""");

        var context = await AskAsync(Picks with { FactSelectionConnections = 40 });

        Lines(_requests.Single()).Should().HaveCount(6);
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2");
        _requests.Clear();

        await AskAsync(Picks with { FactSelectionConnections = 40, Scope = null }, strict: false, owner: null);

        await _longTerm.Received(1).GetOwnerRelationshipsAsync(Arg.Any<int>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope>(), Arg.Any<CancellationToken>());
    }
}
