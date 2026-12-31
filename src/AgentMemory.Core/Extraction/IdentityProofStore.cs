namespace AgentMemory.Core.Extraction;

/// <summary>
/// Where the record of an identity decision is kept (design 53, section 3.3 b): its proof class, basis, decider and the candidates it
/// was made against. Internal: a storage provider that keeps the identity proof schema implements it; one that does not leaves it
/// unregistered. A write joins the transaction of the ingestion that makes it.
/// </summary>
internal interface IIdentityProofStore
{
    /// <summary>True when the store keeps decision records; otherwise <see cref="SaveAsync"/> writes nothing.</summary>
    bool IsEnabled { get; }

    /// <summary>
    /// Writes the record of one decision revision. False when nothing was written (the decision is not the owner's, or a higher
    /// authority rank holds the current state); the candidates are then not written either.
    /// </summary>
    Task<bool> SaveAsync(string ownerId, IdentityProofWrite write, CancellationToken cancellationToken);
}

/// <summary>One candidate of a decision, or "a new person" (<see cref="CandidateEntityId"/> null). Null features were not computed.</summary>
internal sealed record IdentityHypothesisWrite(string Kind, string? CandidateEntityId, int Rank, bool Chosen, bool Eligible, string? IneligibleReason,
    IReadOnlyDictionary<string, object?> Features);

/// <summary>The record of one revision of one decision.</summary>
internal sealed record IdentityProofWrite
{
    public required string DecisionId { get; init; }
    public required int Revision { get; init; }
    public required AgentMemory.Core.Resolution.IdentityProofVerdict Verdict { get; init; }
    public string? SaidCanonical { get; init; }
    public required DateTimeOffset DecidedAtUtc { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public IReadOnlyList<IdentityHypothesisWrite> Hypotheses { get; init; } = [];
}
