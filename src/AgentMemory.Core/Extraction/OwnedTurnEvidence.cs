using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Core.Extraction;

internal interface IOwnedConversationStore
{
    Task ValidateOwnedTurnAsync(OwnedTurnEvidence evidence, CancellationToken cancellationToken = default);
}

// A provider can run for much longer than the initial read. Keep stable
// input values for the store to check while it owns the write transaction.
internal sealed record OwnedTurnEvidence(string Owner, Message Target, IReadOnlyList<Message> Context)
{
    internal static OwnedTurnEvidence Capture(string owner, ExtractionRequest request)
    {
        static Message Snapshot(Message value) => value with { ToolCallIds = value.ToolCallIds.ToArray() };
        return new(owner, Snapshot(request.Messages.Single()), request.ContextMessages.Select(Snapshot).ToArray());
    }
}

internal sealed partial class IdentityIngestion
{
    internal async Task ValidateOwnedTurnAsync(OwnedTurnEvidence evidence, ExtractionStageResult input,
        string? owner, CancellationToken cancellationToken = default)
    {
        if (!Enabled || _repository is not IOwnedConversationStore store || owner != evidence.Owner ||
            input.IdentityIncludeSharedSources || input.IdentityPlans.Any(p => p.IncludeShared) ||
            input.SourceMessageIds is not [var id] || evidence.Target.MessageId != id)
            throw new InvalidOperationException("The private conversation evidence no longer matches the write.");
        await store.ValidateOwnedTurnAsync(evidence, cancellationToken).ConfigureAwait(false);
    }
}
