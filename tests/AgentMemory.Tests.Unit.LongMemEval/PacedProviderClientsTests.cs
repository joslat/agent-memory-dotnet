using AgentMemory.Inference;
using AgentMemory.LongMemEval;
using AgentMemory.Scenarios;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Xunit;

namespace AgentMemory.Tests.Unit.LongMemEval;

/// <summary>
/// LME-PACE (28 Dec 2026): the harness sends every provider call through the machine-wide pace when, and only when,
/// one is given. Unpaced, a prepared pair at 12 concurrent extractions made about 125 large calls and their
/// embeddings in about 80 seconds, and the provider's firewall blocked the machine for half an hour (429, error 1015),
/// twice in one night.
/// </summary>
public sealed class PacedProviderClientsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lme-pace-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static InferenceProviderSettings Settings()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AI_INFERENCE_PROVIDER"] = "bitdeer",
            ["BITDEER_API_KEY"] = "test-key-not-real",
        };
        var resolution = InferenceProviderEnvironment.Resolve(name => map.GetValueOrDefault(name));
        resolution.Settings.Should().NotBeNull(resolution.Diagnostic);
        return resolution.Settings!;
    }

    private (ProviderPace Pace, List<TimeSpan> Waits) Pace(int perMinute)
    {
        var clock = new DateTimeOffset(2026, 12, 28, 1, 0, 0, TimeSpan.Zero);
        var waits = new List<TimeSpan>();
        var pace = new ProviderPace("longmemeval", new ProviderPace.Limits(PerMinute: perMinute), _folder,
            now: () => clock,
            delay: (wait, _) => { waits.Add(wait); clock += wait; return Task.CompletedTask; });
        return (pace, waits);
    }

    private int CallsCounted() =>
        Directory.EnumerateFiles(_folder, "calls-*.log")
            .SelectMany(File.ReadAllLines)
            .Count(line => line.EndsWith(" longmemeval", StringComparison.Ordinal));

    [Fact]
    public void WithoutAPaceNoClientIsWrapped()
    {
        var clients = HarnessClients.ForSettings(Settings());

        clients.CreateAnswerClient().GetService<PacedChatClient>().Should().BeNull();
        clients.CreateExtractionClient().GetService<PacedChatClient>().Should().BeNull();
        clients.CreateJudgeClient().GetService<PacedChatClient>().Should().BeNull();
        clients.CreateEmbeddings().GetService<PacedEmbeddingGenerator>().Should().BeNull();
    }

    [Fact]
    public void WithAPaceEveryRoleIsWrapped()
    {
        var clients = HarnessClients.ForSettings(Settings(), Pace(120).Pace);

        clients.CreateAnswerClient().GetService<PacedChatClient>().Should().NotBeNull();
        clients.CreateExtractionClient().GetService<PacedChatClient>().Should().NotBeNull();
        clients.CreateJudgeClient().GetService<PacedChatClient>().Should().NotBeNull();
        clients.CreateEmbeddings().GetService<PacedEmbeddingGenerator>().Should().NotBeNull();
    }

    [Fact]
    public async Task EachChatCallIsAdmittedAndCountedByThePace()
    {
        var (pace, waits) = Pace(perMinute: 1);
        var inner = new FixedChatClient();
        using var paced = new PacedChatClient(inner, pace);

        await paced.GetResponseAsync([new ChatMessage(ChatRole.User, "one")]);
        await paced.GetResponseAsync([new ChatMessage(ChatRole.User, "two")]);

        inner.Calls.Should().Be(2);
        CallsCounted().Should().Be(2);
        waits.Should().NotBeEmpty("the second call in the same minute must wait for the per-minute limit");
    }

    [Fact]
    public async Task EachEmbeddingCallIsAdmittedAndCountedByThePace()
    {
        var (pace, _) = Pace(perMinute: 120);
        var inner = new FixedEmbeddings();
        using var paced = new PacedEmbeddingGenerator(inner, pace);

        var result = await paced.GenerateAsync(["a", "b"]);

        result.Should().HaveCount(2);
        inner.Calls.Should().Be(1);
        CallsCounted().Should().Be(1);
    }

    private sealed class FixedChatClient : IChatClient
    {
        public int Calls { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    private sealed class FixedEmbeddings : IEmbeddingGenerator<string, Embedding<float>>
    {
        public int Calls { get; private set; }

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(
                values.Select(_ => new Embedding<float>(new float[] { 1f }))));
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
