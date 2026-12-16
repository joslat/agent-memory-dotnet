using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Abstractions.Repositories;

/// <summary>
/// Optional strict recall capability for a message repository or a custom short-term service.
/// Only return messages of the exact owner and session. Check their conversation before ranking
/// or limiting. Omit unowned, mismatched and disputed messages, including when facts may be shared.
/// A missing capability leaves the two chat sections empty in strict mode.
/// </summary>
public interface IOwnedMessageReader
{
    /// <summary>Newest visible messages, optionally as of an earlier transaction instant.</summary>
    Task<IReadOnlyList<Message>> GetOwnedRecentAsync(string ownerId, string sessionId, int limit,
        DateTimeOffset? asOfUtc, CancellationToken cancellationToken = default);

    /// <summary>Highest scoring visible messages with their original scores, with the same ownership checks.</summary>
    Task<IReadOnlyList<(Message Message, double Score)>> SearchOwnedMessagesAsync(string ownerId, string sessionId,
        float[] queryEmbedding, int limit, double minScore, DateTimeOffset? asOfUtc,
        CancellationToken cancellationToken = default);
}
