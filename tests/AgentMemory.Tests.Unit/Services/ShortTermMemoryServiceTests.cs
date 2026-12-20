using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Services;
using NSubstitute;

namespace AgentMemory.Tests.Unit.Services;

public sealed class ShortTermMemoryServiceTests
{
    private readonly IConversationRepository _conversationRepo;
    private readonly IMessageRepository _messageRepo;
    private readonly IReasoningTraceRepository _reasoningTraceRepo;
    private readonly IEmbeddingOrchestrator _embeddingOrchestrator;
    private readonly TimeProvider _clock;
    private readonly IIdGenerator _idGenerator;
    private readonly DateTimeOffset _fixedTime = new(2025, 1, 15, 12, 0, 0, TimeSpan.Zero);

    public ShortTermMemoryServiceTests()
    {
        _conversationRepo = Substitute.For<IConversationRepository>();
        _messageRepo = Substitute.For<IMessageRepository>();
        _reasoningTraceRepo = Substitute.For<IReasoningTraceRepository>();
        _embeddingOrchestrator = Substitute.For<IEmbeddingOrchestrator>();
        _clock = Substitute.For<TimeProvider>();
        _idGenerator = Substitute.For<IIdGenerator>();

        _clock.GetUtcNow().Returns(_fixedTime);
        _idGenerator.GenerateId().Returns("generated-id-1", "generated-id-2", "generated-id-3");
        _embeddingOrchestrator
            .EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new float[1536]));

        _embeddingOrchestrator
            .EmbedBatchAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<float[]>>(
                call.Arg<IReadOnlyList<string>>()
                    .Select((_, index) => new[] { (float)(index + 1) }).ToArray()));

        _conversationRepo
            .UpsertAsync(Arg.Any<Conversation>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult(ci.Arg<Conversation>()));

        _messageRepo
            .AddAsync(Arg.Any<Message>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult(ci.Arg<Message>()));

        _messageRepo
            .AddBatchAsync(Arg.Any<IEnumerable<Message>>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult<IReadOnlyList<Message>>(ci.Arg<IEnumerable<Message>>().ToList()));
    }

    [Fact]
    public async Task InvalidateMessageAsync_ForgetsThroughTheRepository()
    {
        _messageRepo.InvalidateAsync("m-1", Arg.Any<CancellationToken>()).Returns(true);

        var forgotten = await CreateSut().InvalidateMessageAsync("m-1");

        forgotten.Should().BeTrue();
        await _messageRepo.Received(1).InvalidateAsync("m-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InvalidateMessageAsync_RejectsAnEmptyId()
    {
        var act = () => CreateSut().InvalidateMessageAsync(" ");

        await act.Should().ThrowAsync<ArgumentException>();
    }

    /// <summary>STALE-SOURCE (iteration 392): the closure search goes to the repository's, capped as the past search is.</summary>
    [Fact]
    public async Task SearchOwnerPastMessageClosuresAsync_PassesThroughToTheRepositorysClosureSearch()
    {
        var repo = Substitute.For<IMessageRepository, IOwnerPastMessageSearch>();
        var message = new Message { MessageId = "m1", ConversationId = "c1", SessionId = "old", Role = "user", Content = "x", TimestampUtc = _fixedTime };
        ((IOwnerPastMessageSearch)repo).SearchOwnerPastMessageClosuresAsync("alice", "ask", Arg.Any<float[]>(), 100, 0.5, null, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<(Message, double, bool, bool)>>([(message, 0.9, false, true)]));
        IOwnerPastMessageSearch sut = new ShortTermMemoryService(_conversationRepo, repo, _reasoningTraceRepo, _embeddingOrchestrator, _clock,
            _idGenerator, Options.Create(new ShortTermMemoryOptions()), NullLogger<ShortTermMemoryService>.Instance);

        var found = await sut.SearchOwnerPastMessageClosuresAsync("alice", "ask", new float[4], 500, 0.5, null);

        found.Should().ContainSingle().Which.PartlyCorrected.Should().BeTrue();
        await ((IOwnerPastMessageSearch)repo).DidNotReceiveWithAnyArgs().SearchOwnerPastMessagesAsync(default!, default!, default!, default, default, default, default);
    }

    /// <summary>STALE-SOURCE: a repository without the owner-wide search gives no matches, as the past search does.</summary>
    [Fact]
    public async Task SearchOwnerPastMessageClosuresAsync_WithoutTheCapabilityFindsNothing()
    {
        IOwnerPastMessageSearch sut = CreateSut();

        (await sut.SearchOwnerPastMessageClosuresAsync("alice", "ask", new float[4], 10, 0.5, null)).Should().BeEmpty();
    }

    private ShortTermMemoryService CreateSut(IOptions<ShortTermMemoryOptions>? options = null) =>
        new(_conversationRepo, _messageRepo, _reasoningTraceRepo, _embeddingOrchestrator, _clock, _idGenerator,
            options ?? Options.Create(new ShortTermMemoryOptions()),
            NullLogger<ShortTermMemoryService>.Instance);

    [Fact]
    public async Task AddConversationAsync_CreatesConversationWithGeneratedId()
    {
        var sut = CreateSut();

        var result = await sut.AddConversationAsync("conv-1", "session-1");

        result.ConversationId.Should().Be("conv-1");
        result.SessionId.Should().Be("session-1");
    }

    [Fact]
    public async Task AddConversationAsync_SetsTimestampsFromClock()
    {
        var sut = CreateSut();

        var result = await sut.AddConversationAsync("conv-1", "session-1");

        result.CreatedAtUtc.Should().Be(_fixedTime);
        result.UpdatedAtUtc.Should().Be(_fixedTime);
    }

    [Fact]
    public async Task AddConversationAsync_UpsertsDelegatesToRepository()
    {
        var sut = CreateSut();

        await sut.AddConversationAsync("conv-1", "session-1");

        await _conversationRepo
            .Received(1)
            .UpsertAsync(Arg.Is<Conversation>(c => c.ConversationId == "conv-1"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddMessageAsync_GeneratesEmbeddingWhenEnabled()
    {
        var sut = CreateSut(Options.Create(new ShortTermMemoryOptions { GenerateEmbeddings = true }));
        var message = CreateMessage("msg-1", withEmbedding: false);

        await sut.AddMessageAsync(message);

        await _embeddingOrchestrator
            .Received(1)
            .EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddMessageAsync_SkipsEmbeddingWhenDisabled()
    {
        var sut = CreateSut(Options.Create(new ShortTermMemoryOptions { GenerateEmbeddings = false }));
        var message = CreateMessage("msg-1", withEmbedding: false);

        await sut.AddMessageAsync(message);

        await _embeddingOrchestrator
            .DidNotReceive()
            .EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddMessageAsync_SkipsEmbeddingWhenAlreadyProvided()
    {
        var sut = CreateSut(Options.Create(new ShortTermMemoryOptions { GenerateEmbeddings = true }));
        var message = CreateMessage("msg-1", withEmbedding: true);

        await sut.AddMessageAsync(message);

        await _embeddingOrchestrator
            .DidNotReceive()
            .EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddMessageAsync_DelegatesToRepository()
    {
        var sut = CreateSut();
        var message = CreateMessage("msg-1");

        await sut.AddMessageAsync(message);

        await _messageRepo.Received(1).AddAsync(Arg.Any<Message>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddMessagesAsync_UsesOneAlignedBatchEmbeddingByDefault()
    {
        var sut = CreateSut(Options.Create(new ShortTermMemoryOptions { GenerateEmbeddings = true }));
        var messages = new[]
        {
            CreateMessage("msg-1", withEmbedding: false),
            CreateMessage("msg-2", withEmbedding: false),
            CreateMessage("msg-3", withEmbedding: false),
        };

        await sut.AddMessagesAsync(messages);

        await _embeddingOrchestrator
            .Received(1)
            .EmbedBatchAsync(
                Arg.Is<IReadOnlyList<string>>(texts =>
                    texts.SequenceEqual(messages.Select(message => message.Content))),
                Arg.Any<CancellationToken>());
        await _embeddingOrchestrator
            .DidNotReceive()
            .EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddMessagesAsync_BatchEmbeddingOptionOff_PreservesLegacyCalls()
    {
        var sut = CreateSut(Options.Create(new ShortTermMemoryOptions
        {
            GenerateEmbeddings = true,
            UseBatchEmbeddingRequests = false,
        }));
        var messages = new[]
        {
            CreateMessage("msg-1"),
            CreateMessage("msg-2"),
            CreateMessage("msg-3"),
        };

        await sut.AddMessagesAsync(messages);

        await _embeddingOrchestrator.Received(3).EmbedAsync(
            Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _embeddingOrchestrator.DidNotReceive().EmbedBatchAsync(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddMessagesAsync_BatchEmbedding_PreservesProvidedVectorsAndInputOrder()
    {
        var provided = new[] { 42f };
        var messages = new[]
        {
            CreateMessage("msg-1", withEmbedding: false),
            CreateMessage("msg-2", withEmbedding: false) with { Embedding = provided },
            CreateMessage("msg-3", withEmbedding: false),
        };
        IReadOnlyList<Message>? persisted = null;
        _messageRepo
            .AddBatchAsync(Arg.Any<IEnumerable<Message>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                persisted = call.Arg<IEnumerable<Message>>().ToList();
                return Task.FromResult(persisted);
            });
        var sut = CreateSut(Options.Create(new ShortTermMemoryOptions { GenerateEmbeddings = true }));

        await sut.AddMessagesAsync(messages);

        await _embeddingOrchestrator.Received(1).EmbedBatchAsync(
            Arg.Is<IReadOnlyList<string>>(texts =>
                texts.SequenceEqual(new[] { messages[0].Content, messages[2].Content })),
            Arg.Any<CancellationToken>());
        persisted.Should().NotBeNull();
        persisted!.Select(message => message.MessageId).Should().Equal("msg-1", "msg-2", "msg-3");
        persisted[0].Embedding.Should().Equal(1f);
        persisted[1].Embedding.Should().BeSameAs(provided);
        persisted[2].Embedding.Should().Equal(2f);
    }

    [Fact]
    public async Task AddMessagesAsync_DisabledEmbeddings_MakesNoEmbeddingCalls()
    {
        var sut = CreateSut(Options.Create(new ShortTermMemoryOptions { GenerateEmbeddings = false }));
        var messages = new[] { CreateMessage("msg-1"), CreateMessage("msg-2") };

        await sut.AddMessagesAsync(messages);

        await _embeddingOrchestrator.DidNotReceive().EmbedBatchAsync(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());
        await _embeddingOrchestrator.DidNotReceive().EmbedAsync(
            Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetRecentMessagesAsync_DelegatesToRepository()
    {
        _messageRepo
            .GetRecentBySessionAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>(Array.Empty<Message>()));
        var sut = CreateSut();

        await sut.GetRecentMessagesAsync("session-1", 5);

        await _messageRepo
            .Received(1)
            .GetRecentBySessionAsync("session-1", Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetRecentMessagesAsync_NullLimit_UsesConfiguredDefault()
    {
        _messageRepo
            .GetRecentBySessionAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>(Array.Empty<Message>()));
        var sut = CreateSut(Options.Create(new ShortTermMemoryOptions { DefaultRecentMessageLimit = 25, MaxMessagesPerQuery = 100 }));

        await sut.GetRecentMessagesAsync("session-1"); // no explicit limit

        await _messageRepo
            .Received(1)
            .GetRecentBySessionAsync("session-1", 25, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetRecentMessagesAsync_CapsAtMaxMessagesPerQuery()
    {
        const int maxPerQuery = 50;
        _messageRepo
            .GetRecentBySessionAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>(Array.Empty<Message>()));
        var sut = CreateSut(Options.Create(new ShortTermMemoryOptions { MaxMessagesPerQuery = maxPerQuery }));

        await sut.GetRecentMessagesAsync("session-1", 9999);

        await _messageRepo
            .Received(1)
            .GetRecentBySessionAsync("session-1", maxPerQuery, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetAllSessionMessagesAsync_DelegatesToUncappedRepoFetch()
    {
        // cycle-3: whole-session extraction must bypass the MaxMessagesPerQuery cap. This method routes to
        // the uncapped GetAllBySessionAsync, never the capped GetRecentBySessionAsync.
        _messageRepo
            .GetAllBySessionAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>(Array.Empty<Message>()));
        var sut = CreateSut(Options.Create(new ShortTermMemoryOptions { MaxMessagesPerQuery = 10 }));

        await sut.GetAllSessionMessagesAsync("session-1");

        await _messageRepo.Received(1).GetAllBySessionAsync("session-1", Arg.Any<CancellationToken>());
        await _messageRepo.DidNotReceive().GetRecentBySessionAsync(
            Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SearchMessagesAsync_DelegatesToRepositoryAndStripsScores()
    {
        var message = CreateMessage("msg-1");
        _messageRepo
            .SearchByVectorAsync(
                Arg.Any<float[]>(), Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<double>(),
                Arg.Any<IReadOnlyDictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<(Message, double)>>(new[] { (message, 0.95) }));
        var sut = CreateSut();

        var result = await sut.SearchMessagesAsync("session-1", new float[1536]);

        result.Should().ContainSingle();
        result[0].Should().Be(message);
    }

    [Fact]
    public async Task ClearSessionAsync_DeletesMessages_Conversations_AndReasoningTraces()
    {
        _messageRepo
            .DeleteBySessionAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        _conversationRepo
            .DeleteBySessionAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        _reasoningTraceRepo
            .DeleteBySessionAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        var sut = CreateSut();

        await sut.ClearSessionAsync("session-1");

        await _messageRepo.Received(1).DeleteBySessionAsync("session-1", Arg.Any<CancellationToken>());
        await _conversationRepo.Received(1).DeleteBySessionAsync("session-1", Arg.Any<CancellationToken>());
        await _reasoningTraceRepo.Received(1).DeleteBySessionAsync("session-1", (string?)null, Arg.Any<CancellationToken>());
        await _conversationRepo.DidNotReceive().GetBySessionAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _conversationRepo.DidNotReceive().DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    private static Message CreateMessage(string id, bool withEmbedding = false) => new()
    {
        MessageId = id,
        ConversationId = "conv-1",
        SessionId = "session-1",
        Role = "user",
        Content = $"Content for {id}",
        TimestampUtc = DateTimeOffset.UtcNow,
        Embedding = withEmbedding ? new float[1536] : null
    };

    private static Conversation CreateConversation(string conversationId, string sessionId) => new()
    {
        ConversationId = conversationId,
        SessionId = sessionId,
        CreatedAtUtc = DateTimeOffset.UtcNow,
        UpdatedAtUtc = DateTimeOffset.UtcNow
    };
}
