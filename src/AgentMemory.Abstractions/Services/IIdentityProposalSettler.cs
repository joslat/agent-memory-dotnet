namespace AgentMemory.Abstractions.Services;

/// <summary>What one pass of <see cref="IIdentityProposalSettler"/> may do.</summary>
public sealed record IdentitySettlementRequest
{
    /// <summary>The owner whose open proposals are settled; null settles shared decisions only.</summary>
    public string? OwnerId { get; init; }

    /// <summary>At most this many identity adjudicator calls in the pass, 1 to 64.</summary>
    public int MaxAdjudications { get; init; } = 16;

    /// <summary>At most this many open decisions read from the review queue in the pass, 1 to 4,096.</summary>
    public int MaxDecisions { get; init; } = 1024;

    /// <summary>Continue the queue after this decision: the <see cref="IdentitySettlementReport.NextDecisionId"/> of the previous pass.</summary>
    public string? AfterDecisionId { get; init; }
}

/// <summary>What became of one open decision in a settlement pass.</summary>
public enum IdentitySettlementOutcome
{
    /// <summary>A review already touched the decision, so the pass leaves it to whoever reviewed it.</summary>
    Reviewed,
    /// <summary>Planned again, none of its open candidates is still offered for a contextual decision.</summary>
    NotAdjudicable,
    /// <summary>No candidate, and not the observation's own identity, has a source the decision was not already offered.</summary>
    NoNewEvidence,
    /// <summary>Asked; the adjudicator's reply resolved nothing.</summary>
    Uncertain,
    /// <summary>Asked; the adjudicator told them apart. A pass never rejects a proposal: that stays a person's call.</summary>
    Different,
    /// <summary>Asked; a quoted "same" that the type's policy or a guard holds for review.</summary>
    ReviewRequired,
    /// <summary>Asked; no valid reply (invalid, timed out or unavailable).</summary>
    Unanswered,
    /// <summary>Confirmed through the review path, on a quoted "same" or on the write path's own rules.</summary>
    Confirmed,
    /// <summary>The review path refused the confirmation (a deterministic veto, a stale version, a later confirmation into the observation).</summary>
    Refused
}

/// <summary>One decision's outcome in a settlement pass.</summary>
public sealed record IdentitySettlementItem
{
    /// <summary>The decision in the request's owner scope.</summary>
    public required string DecisionId { get; init; }
    /// <summary>What the pass did with it.</summary>
    public required IdentitySettlementOutcome Outcome { get; init; }
    /// <summary>The candidate confirmed, or the one the adjudicator named; null otherwise.</summary>
    public string? CandidateEntityId { get; init; }
}

/// <summary>The result of one settlement pass.</summary>
public sealed record IdentitySettlementReport
{
    /// <summary>Why the pass did nothing at all (for example identity off, or no adjudicator); null when it ran.</summary>
    public string? Unavailable { get; init; }
    /// <summary>Each decision the pass finished with, in queue order.</summary>
    public IReadOnlyList<IdentitySettlementItem> Items { get; init; } = Array.Empty<IdentitySettlementItem>();
    /// <summary>Identity adjudicator calls made.</summary>
    public int Calls { get; init; }
    /// <summary>Whether the pass stopped because its call budget was spent with decisions still to ask about.</summary>
    public bool BudgetSpent { get; init; }
    /// <summary>The last decision finished, to continue the queue after; null when the queue's end was reached.</summary>
    public string? NextDecisionId { get; init; }

    /// <summary>How many decisions ended with <paramref name="outcome"/>.</summary>
    public int Count(IdentitySettlementOutcome outcome) => Items.Count(item => item.Outcome == outcome);
}

/// <summary>
/// IBP-6: settles open identity proposals that gathered evidence since they were made, within a budget. One pass reads the
/// owner's review queue, skips what a review touched, plans each observation again against the current store with the
/// write path's rules, and asks the identity adjudicator only when a candidate, or the observation's own identity, has a
/// source the decision was not offered. A quoted "same" that the type's policy allows is applied through the review path
/// (version-checked, idempotent, every deterministic veto re-checked, kept in the history and revocable); nothing else is
/// changed. Nothing runs unless a host calls it; it never reads or confirms into shared memory for an owner.
/// </summary>
public interface IIdentityProposalSettler
{
    /// <summary>Run one bounded pass. Model calls happen outside any write transaction.</summary>
    Task<IdentitySettlementReport> SettleAsync(IdentitySettlementRequest request, CancellationToken cancellationToken = default);
}
