using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;

namespace AgentMemory.Core.Services;

// A host can reserve explicit conversation turns for stored, private
// evidence. Read the bounded owner page once after the policy approves
// both directions. Never turn a failed check into a session-only read.
internal sealed class OwnedConversationReader(IOwnedMessageReader? reader, int turns, int maxMessages, TimeProvider clock)
{
    internal async Task<ExtractionRequest> ReadAsync(ExtractionRequest request, MemoryScope? scope,
        string? owner, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (reader is null || maxMessages <= 0 || request.ShareWithEveryone ||
            string.IsNullOrWhiteSpace(owner) || owner != request.UserId || SharedScopes.WriteOwner(scope) != owner ||
            string.IsNullOrWhiteSpace(request.SessionId) || request.Messages is not [{ } target] ||
            !string.Equals(target.Role, "user", StringComparison.OrdinalIgnoreCase) ||
            request.ContextMessages.Count > maxMessages)
            throw new InvalidOperationException("An owned conversation turn requires one stored user message and matching owner access.");

        var page = await reader.GetOwnedRecentAsync(owner, request.SessionId, maxMessages, null, cancellationToken)
            .ConfigureAwait(false);
        if (page.Count > maxMessages) throw new InvalidOperationException("The owner page exceeded its limit.");
        var known = new Dictionary<string, Message>(StringComparer.Ordinal);
        foreach (var item in page)
            if (item.SessionId != request.SessionId || item.InvalidatedAtUtc is not null ||
                string.IsNullOrWhiteSpace(item.ConversationId) || string.IsNullOrWhiteSpace(item.MessageId) ||
                !known.TryAdd(item.MessageId, item))
                throw new InvalidOperationException("The owned conversation page is inconsistent.");

        Message Stored(Message supplied)
        {
            if (supplied.InvalidatedAtUtc is not null || !known.TryGetValue(supplied.MessageId, out var saved) ||
                saved.SessionId != supplied.SessionId || saved.ConversationId != supplied.ConversationId ||
                saved.Role != supplied.Role || saved.Content != supplied.Content ||
                !saved.ToolCallIds.SequenceEqual(supplied.ToolCallIds, StringComparer.Ordinal))
                throw new InvalidOperationException("A conversation message does not match the live owner page.");
            return saved;
        }

        // Rehydrate even supplied messages. Their clocks and metadata are not authority.
        var current = Stored(target);
        // A database clock may lead the host by a few milliseconds. Never use
        // a future statement. Timers can return early. Bound both the number
        // of waits and the total requested delay, then require a fresh clock.
        var lead = current.TimestampUtc - clock.GetUtcNow();
        int remainingMs = 34;
        for (int attempt = 0; attempt < 2 && lead > TimeSpan.Zero && lead <= TimeSpan.FromMilliseconds(32); attempt++)
        {
            int delay = Math.Min(remainingMs, (int)Math.Ceiling(lead.TotalMilliseconds) + (attempt == 0 ? 1 : 4));
            await Task.Delay(TimeSpan.FromMilliseconds(delay), clock, cancellationToken).ConfigureAwait(false);
            remainingMs -= delay;
            lead = current.TimestampUtc - clock.GetUtcNow();
        }
        if (lead > TimeSpan.Zero)
            throw new InvalidOperationException("The stored conversation turn is dated in the future.");
        IReadOnlyList<Message> context;
        if (request.ContextMessages.Count == 0)
            context = page.Where(m => m.ConversationId == current.ConversationId && m.TimestampUtc < current.TimestampUtc)
                .OrderBy(m => m.TimestampUtc).ThenBy(m => m.MessageId, StringComparer.Ordinal)
                .TakeLast(turns).ToArray();
        else
        {
            var prior = request.ContextMessages.Select(Stored).ToArray();
            if (prior.Any(m => m.ConversationId != current.ConversationId || m.TimestampUtc >= current.TimestampUtc) ||
                prior.DistinctBy(m => m.MessageId, StringComparer.Ordinal).Count() != prior.Length ||
                !prior.SequenceEqual(prior.OrderBy(m => m.TimestampUtc)))
                throw new InvalidOperationException("Explicit context must contain distinct earlier messages in order.");
            context = prior;
        }
        return request with { Messages = [current], ContextMessages = context };
    }
}
