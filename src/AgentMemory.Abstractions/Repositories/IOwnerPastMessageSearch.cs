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

    /// <summary>
    /// STALE-SOURCE (<see cref="Options.RecallOptions.PastMessagesWithheldWhenPartlyCorrected"/>): the same search, each match
    /// also saying whether at least one fact recorded from the message is closed (<c>PartlyCorrected</c>; by
    /// <paramref name="asOfUtc"/> when given). Such a message still states what a later message corrected. The default
    /// answers from <see cref="SearchOwnerPastMessagesAsync"/>, with <c>PartlyCorrected</c> exactly <c>Corrected</c>, so a
    /// search that does not know more withholds nothing more.
    /// </summary>
    async Task<IReadOnlyList<(Message Message, double Score, bool Corrected, bool PartlyCorrected)>> SearchOwnerPastMessageClosuresAsync(
        string ownerId, string currentSessionId, float[] queryEmbedding, int limit, double minScore,
        DateTimeOffset? asOfUtc, CancellationToken cancellationToken = default) =>
        (await SearchOwnerPastMessagesAsync(ownerId, currentSessionId, queryEmbedding, limit, minScore, asOfUtc, cancellationToken)
            .ConfigureAwait(false)).Select(m => (m.Message, m.Score, m.Corrected, m.Corrected)).ToArray();

    /// <summary>
    /// EVIDENCE-EDITOR: the ids of the owner's sessions, other than <paramref name="currentSessionId"/>, with a live message
    /// that says one of <paramref name="words"/> as a whole word (case-insensitive), the most recently spoken first, at
    /// most <paramref name="limit"/>. The default, for a backend that cannot search message text, finds none.
    /// </summary>
    Task<IReadOnlyList<string>> FindOwnerSessionsSayingAsync(string ownerId, string currentSessionId,
        IReadOnlyCollection<string> words, int limit, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

    /// <summary>
    /// HOP-RANK: the sessions <see cref="FindOwnerSessionsSayingAsync"/> finds, ranked by how well a message of the session
    /// that says one of <paramref name="words"/> also says <paramref name="rankWords"/> (a session counts by its best such
    /// message; sessions whose messages say none of them, the most recently spoken first), at most <paramref name="limit"/>.
    /// With no rank word, and by default for a backend that cannot rank message text, the most recently spoken first.
    /// </summary>
    Task<IReadOnlyList<string>> FindOwnerSessionsSayingRankedAsync(string ownerId, string currentSessionId,
        IReadOnlyCollection<string> words, IReadOnlyCollection<string> rankWords, int limit,
        CancellationToken cancellationToken = default) =>
        FindOwnerSessionsSayingAsync(ownerId, currentSessionId, words, limit, cancellationToken);
}
