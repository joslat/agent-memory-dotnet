namespace AgentMemory.Core.Extraction;

/// <summary>
/// Where the said form of a person mention is kept (<c>IdentityMention</c>, design 53 section 3.3 a). Internal: a storage provider
/// that keeps the identity proof schema implements it; one that does not leaves it unregistered. Writes are idempotent (the same
/// mention is the same node) and join the transaction of the ingestion that makes them.
/// </summary>
internal interface IIdentityMentionStore
{
    /// <summary>True when the store keeps mentions; otherwise <see cref="SaveAsync"/> writes nothing.</summary>
    bool IsEnabled { get; }

    /// <summary>Writes the owner's mentions of one turn.</summary>
    Task SaveAsync(string ownerId, IReadOnlyList<SaidMentionWrite> mentions, CancellationToken cancellationToken);
}

/// <summary>One mention to keep: the name as said, the name as written, and what the mention is linked to.</summary>
internal sealed record SaidMentionWrite
{
    public required string MessageId { get; init; }
    public required string SessionId { get; init; }
    public required string Said { get; init; }
    public required string SaidCanonical { get; init; }
    public required string SaidForm { get; init; }
    public int? QuoteStart { get; init; }
    public int? QuoteEnd { get; init; }
    public bool SaidLocated { get; init; }
    public required string Written { get; init; }
    public bool WrittenDiffers { get; init; }
    /// <summary><c>user</c> or <c>assistant</c>.</summary>
    public required string SpeakerRole { get; init; }
    public DateTimeOffset? SaidAtUtc { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    /// <summary>The decision of the turn this mention was decided by.</summary>
    public string? DecisionId { get; init; }
    /// <summary>The facts whose subject or object end this mention is, with the end (<c>subject</c> or <c>object</c>).</summary>
    public IReadOnlyList<(string FactId, string Role)> FactEnds { get; init; } = [];
}

/// <summary>A person mention of a turn with the decision planned for it.</summary>
internal sealed record SaidFormInput(AgentMemory.Abstractions.Domain.IdentityDecisionWrite Plan, AgentMemory.Abstractions.Domain.ExtractedEntity Mention);

/// <summary>The turn's one message and its person mentions, kept for <see cref="IdentityIngestion.SaveSaidFormsAsync"/>.</summary>
internal sealed record SaidFormTurn(AgentMemory.Abstractions.Domain.Message Message, IReadOnlyList<SaidFormInput> Mentions);
