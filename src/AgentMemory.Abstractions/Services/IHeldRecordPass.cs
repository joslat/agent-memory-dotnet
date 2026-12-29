namespace AgentMemory.Abstractions.Services;

/// <summary>
/// The held-record pass (design 41, opt-in through <c>IdentityResolutionOptions.HeldRecordPass</c>): at the end of a
/// conversation session, decides the unresolved-mention records the session left held and links a pick to the stored entity
/// it refers to. A link is an identity decision confirmed by review, with the record's facts bound to the pick; the record
/// stays as its proof. Not registered unless switched on and identity runs.
/// </summary>
public interface IHeldRecordPass
{
    /// <summary>
    /// Decides the records of <paramref name="sessionId"/> (those whose first source message belongs to that session) for
    /// <paramref name="ownerId"/>, sequentially and in message order. A record already decided by an earlier run is skipped,
    /// so a re-run is safe. A reader that fails or times out leaves its record held; cancellation propagates.
    /// </summary>
    Task<HeldRecordPassReport> RunAsync(string ownerId, string sessionId, CancellationToken cancellationToken = default);
}

/// <summary>What one run of the held-record pass did: a count per outcome.</summary>
public sealed record HeldRecordPassReport
{
    /// <summary>Records put to the decider.</summary>
    public int Asked { get; init; }

    /// <summary>Records linked to a pick (a decision confirmed by review).</summary>
    public int Linked { get; init; }

    /// <summary>Decided as none of the candidates.</summary>
    public int None { get; init; }

    /// <summary>Decided as impossible to tell.</summary>
    public int CannotTell { get; init; }

    /// <summary>A pick the reader was not sure of (with sure picks only).</summary>
    public int Unsure { get; init; }

    /// <summary>A pick that is not a listed candidate.</summary>
    public int OffList { get; init; }

    /// <summary>A pick whose decision or review was refused by the identity checks.</summary>
    public int Refused { get; init; }

    /// <summary>A reader that failed, timed out or gave a malformed reply: nothing was written.</summary>
    public int ReaderFailed { get; init; }

    /// <summary>Records left with no candidate (none first mentioned earlier, live and the owner's), or whose message is unknown.</summary>
    public int NoCandidate { get; init; }

    /// <summary>Records an earlier run had already decided.</summary>
    public int SkippedExisting { get; init; }

    /// <summary>Records with fewer candidates than <c>HeldRecordPassOptions.MinCandidates</c>.</summary>
    public int BelowMinCandidates { get; init; }
}
