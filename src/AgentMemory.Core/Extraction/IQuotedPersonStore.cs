namespace AgentMemory.Core.Extraction;

/// <summary>Store support for checking the source and both names inside the ingestion transaction.</summary>
internal interface IQuotedPersonStore
{
    Task<bool> CanDistinguishAsync(string ownerId, string messageId, string text, string name, string existingId,
        CancellationToken cancellationToken = default);
}
