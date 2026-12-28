using System.Runtime.CompilerServices;
using AgentMemory.Scenarios;
using Microsoft.Extensions.AI;

namespace AgentMemory.LongMemEval;

/// <summary>
/// LME-PACE (28 Dec 2026): a chat client whose every call is first admitted by the machine-wide
/// <see cref="ProviderPace"/> (the scenario tool's, linked here). Unpaced, a prepared pair at 12 concurrent
/// extractions made about 125 large calls and their embeddings in about 80 seconds, and the provider's firewall
/// blocked the machine for half an hour (429, error 1015), twice in one night. Opt-in: the harness wraps its
/// clients only when <c>AGENTMEMORY_LME_PROVIDER_PACE=1</c>; otherwise nothing changes.
/// </summary>
internal sealed class PacedChatClient(IChatClient inner, ProviderPace pace) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var admitted = await pace.AdmitAsync(cancellationToken).ConfigureAwait(false);
        return await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var admitted = await pace.AdmitAsync(cancellationToken).ConfigureAwait(false);
        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken)
                           .ConfigureAwait(false))
            yield return update;
    }
}

/// <summary>LME-PACE: the embedding generator's twin of <see cref="PacedChatClient"/>; one admission per request.</summary>
internal sealed class PacedEmbeddingGenerator(IEmbeddingGenerator<string, Embedding<float>> inner, ProviderPace pace)
    : DelegatingEmbeddingGenerator<string, Embedding<float>>(inner)
{
    public override async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var admitted = await pace.AdmitAsync(cancellationToken).ConfigureAwait(false);
        return await base.GenerateAsync(values, options, cancellationToken).ConfigureAwait(false);
    }
}
