using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Abstractions.Repositories;

/// <summary>
/// Optional owner-wide chat search for <see cref="Options.RecallOptions.PastConversationMessages"/>: the owner's messages
/// from their other conversations, highest scoring first, with the strict reader's checks (<see cref="IOwnedMessageReader"/>):
/// only the owner's own conversations, never the current session, never a message another conversation also holds, never
/// an invalidated one. Each match says whether every fact recorded from the message has since been closed (superseded,
/// corrected or retracted): such a message only holds history. A missing capability adds no past messages.
/// </summary>
public interface IOwnerPastMessageSearch
{
    /// <summary>
    /// The owner's highest scoring visible messages outside <paramref name="currentSessionId"/>, at most
    /// <paramref name="limit"/>, scored as <see cref="IOwnedMessageReader.SearchOwnedMessagesAsync"/> scores them, optionally
    /// as of an earlier transaction instant. <c>Corrected</c>: at least one fact was recorded from the message and every
    /// one of them is closed (by <paramref name="asOfUtc"/> when given).
    /// </summary>
    Task<IReadOnlyList<(Message Message, double Score, bool Corrected)>> SearchOwnerPastMessagesAsync(
        string ownerId, string currentSessionId, float[] queryEmbedding, int limit, double minScore,
        DateTimeOffset? asOfUtc, CancellationToken cancellationToken = default);
}
