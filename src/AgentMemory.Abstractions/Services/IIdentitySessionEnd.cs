namespace AgentMemory.Abstractions.Services;

/// <summary>
/// The identity work a host does when a conversation session ends: one call that runs the held-record pass
/// (<see cref="IHeldRecordPass"/>) for that session, then the new-person review (<see cref="INewPersonReviewPass"/>) for it, then
/// the copy join (<see cref="ICopyJoinPass"/>), each only when its option is on. Always registered; with every option off it
/// reads and writes nothing and returns every report null.
/// </summary>
public interface IIdentitySessionEnd
{
    /// <summary>
    /// Call once when a conversation session ends. Runs the held-record pass for <paramref name="sessionId"/> and
    /// <paramref name="ownerId"/>, then the copy join for the owner, so a record the held pass links is already filed when
    /// copies are joined. A pass that is off is skipped and its report is null. An error from a pass propagates (the copy
    /// join then does not run), and so does cancellation.
    /// </summary>
    Task<IdentitySessionEndReport> RunAsync(string ownerId, string sessionId, CancellationToken cancellationToken = default);
}

/// <summary>What one session end did: the report of each pass that ran, null for a pass that is off.</summary>
public sealed record IdentitySessionEndReport
{
    /// <summary>The held-record pass's report; null when that pass is off.</summary>
    public HeldRecordPassReport? HeldPass { get; init; }

    /// <summary>The copy join's report; null when that pass is off.</summary>
    public CopyJoinPassReport? CopyJoin { get; init; }

    /// <summary>The new-person review's report (after the held pass, before the copy join); null when that pass is off.</summary>
    public NewPersonReviewReport? NewPersonReview { get; init; }
}
