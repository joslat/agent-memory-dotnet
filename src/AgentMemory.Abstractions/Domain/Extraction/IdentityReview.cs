namespace AgentMemory.Abstractions.Domain;

/// <summary>Explicit host-authorized identity review, separate from model candidate similarity.</summary>
public enum IdentityReviewAction
{
    /// <summary>Confirm a scoped existing target after fresh domain checks.</summary>
    Confirm,
    /// <summary>Reject a currently pending candidate for this stable observation.</summary>
    Reject,
    /// <summary>Withdraw a confirmation and return support to the original observation.</summary>
    Revoke
}

/// <summary>One version-checked, idempotent review request. The host authorizes the actor.</summary>
public sealed record IdentityReviewRequest
{
    /// <summary>Decision in the exact owner scope.</summary>
    public required string DecisionId { get; init; }
    /// <summary>Stable operation key; retry the identical request to discover its committed outcome.</summary>
    public required string OperationId { get; init; }
    /// <summary>Current version the reviewer actually inspected.</summary>
    public required long ExpectedVersion { get; init; }
    /// <summary>Review action; deterministic incompatibilities still veto confirmation.</summary>
    public required IdentityReviewAction Action { get; init; }
    /// <summary>Existing candidate for confirm/reject; absent for revoke.</summary>
    public string? CandidateEntityId { get; init; }
    /// <summary>Host-authorized human/service identity, recorded for audit.</summary>
    public required string Actor { get; init; }
    /// <summary>Explicit review reason, retained independently of original observations.</summary>
    public required string Reason { get; init; }
    /// <summary>
    /// Opt-in: when this review commits a revision that gives the decision a different confirmed target from the one a
    /// close relied on (<c>ConfirmedEntityId</c> at the revision the close's premise names), or none (a revoke), the close is undone
    /// in the review's own transaction. Only standing <c>reopenable</c> premises whose closed fact was live before the close move:
    /// the closed fact gets back what the close overwrote, the close's <c>SUPERSEDED_BY</c> edge goes, and the premise is marked
    /// <c>reopened</c> with the time, the actor and the operation id. The closing fact stays live. When the same value is live again
    /// in its open period (it was said again), or another close still stands on the fact, the fact stays closed and the premise
    /// records why (<c>reopened_note</c>). Needs closure premises (<c>ExtractionOptions.ClosurePremises</c>); without any, nothing is
    /// reopened. Part of the retry fingerprint only when true: the same operation key sent again with this changed is a different
    /// request. Off (default): the review writes exactly what it wrote before.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReopenRelyingCloses { get; init; }
}

/// <summary>Backend-generated immutable receipt for the operation that created a revision.</summary>
public sealed record IdentityReviewEntry
{
    /// <summary>Operation key supplied by the reviewer.</summary>
    public required string OperationId { get; init; }
    /// <summary>Backend-computed owner/request fingerprint; changing a retried request is rejected.</summary>
    public required string RequestHash { get; init; }
    /// <summary>The explicit review action.</summary>
    public required IdentityReviewAction Action { get; init; }
    /// <summary>The candidate considered, absent for revoke.</summary>
    public string? CandidateEntityId { get; init; }
    /// <summary>Host-authorized actor.</summary>
    public required string Actor { get; init; }
    /// <summary>Recorded review reason.</summary>
    public required string Reason { get; init; }
    /// <summary>Version the operation replaced.</summary>
    public required long PreviousVersion { get; init; }
    /// <summary>Committed revision created by this operation.</summary>
    public required long Version { get; init; }
    /// <summary>Backend clock time of review.</summary>
    public required DateTimeOffset PerformedAtUtc { get; init; }
}

/// <summary>Current state and the immutable operation outcome, including a later idempotent retry.</summary>
public sealed record IdentityReviewResult
{
    /// <summary>Current decision; it may include later reviews than the retried operation.</summary>
    public required IdentityDecision CurrentDecision { get; init; }
    /// <summary>The exact revision committed by this operation.</summary>
    public required IdentityDecision AppliedRevision { get; init; }
    /// <summary>True when the same operation had already committed, without another revision or rewire.</summary>
    public required bool AlreadyApplied { get; init; }
    /// <summary>
    /// Why the review changed nothing, or null when it was applied: <c>authority_rank</c> when its actor ranks below the decision's
    /// current authority (<c>IdentityProofOptions.RefuseLowerRank</c>). Then <see cref="CurrentDecision"/> and <see cref="AppliedRevision"/>
    /// are both the unchanged current decision.
    /// </summary>
    public string? RefusedCode { get; init; }
    /// <summary>
    /// How many closes this review reopened (<see cref="IdentityReviewRequest.ReopenRelyingCloses"/>): premises it marked reopened whose
    /// closed fact is live again. Zero when the switch is off, for a retry, and when nothing relied on the moved link.
    /// </summary>
    public int ClosesReopened { get; init; }
}
