namespace AgentMemory.Abstractions.Services;

/// <summary>A bounded contextual request constructed by the identity policy layer.</summary>
public sealed record IdentityAdjudicationRequest
{
    /// <summary>Policy instructions; source documents are never inserted here.</summary>
    public required string SystemInstructions { get; init; }
    /// <summary>Untrusted mention, candidate and source data encoded as JSON.</summary>
    public required string DataJson { get; init; }
    /// <summary>Requested maximum output tokens for this single call.</summary>
    public required int MaxOutputTokens { get; init; }
    /// <summary>
    /// LINK-SLICE: true when the call asks for a verdict on one held entity (JSON with verdict "same", "different" or
    /// "unsure", and a short why) instead of the quoted decision (decision, candidateId, evidence). Default false.
    /// </summary>
    public bool VerdictReply { get; init; }
    /// <summary>
    /// PAST-REASON: the reasoning effort to ask the model for on this call, or null (default) to send none and leave the
    /// client's own default. Only a reasoning model accepts it.
    /// </summary>
    public Microsoft.Extensions.AI.ReasoningEffort? ReasoningEffort { get; init; }
}

/// <summary>
/// Optional contextual model seam. The returned JSON is untrusted and must be checked by Core;
/// this service cannot confirm identity, persist memory or override a deterministic veto.
/// </summary>
public interface IIdentityAdjudicator
{
    /// <summary>Make one model call; retries require a separate explicit budget decision.</summary>
    Task<string?> GetDecisionAsync(IdentityAdjudicationRequest request, CancellationToken cancellationToken = default);
}
