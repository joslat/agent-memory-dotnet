using AgentMemory.Abstractions.Services;

namespace AgentMemory.Core.Resolution;

/// <summary>
/// The session-end call (<see cref="IIdentitySessionEnd"/>): the held-record pass, then the new-person review, then the copy
/// join, each only when it is registered (its option on and identity active). With all off it does nothing.
/// </summary>
internal sealed class IdentitySessionEnd : IIdentitySessionEnd
{
    private readonly IHeldRecordPass? _held;
    private readonly ICopyJoinPass? _copyJoin;
    private readonly INewPersonReviewPass? _newPerson;

    public IdentitySessionEnd(IHeldRecordPass? held, ICopyJoinPass? copyJoin, INewPersonReviewPass? newPerson = null)
    {
        _held = held;
        _copyJoin = copyJoin;
        _newPerson = newPerson;
    }

    public async Task<IdentitySessionEndReport> RunAsync(string ownerId, string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        var held = _held is null ? null : await _held.RunAsync(ownerId, sessionId, cancellationToken).ConfigureAwait(false);
        // After the held pass, so a record it links is already filed when the session's new people are reviewed; before the copy
        // join, so a new person the review joins is no longer a copy for it.
        var reviewed = _newPerson is null ? null : await _newPerson.RunAsync(ownerId, sessionId, cancellationToken).ConfigureAwait(false);
        var joined = _copyJoin is null ? null : await _copyJoin.RunAsync(ownerId, cancellationToken).ConfigureAwait(false);
        return new IdentitySessionEndReport { HeldPass = held, CopyJoin = joined, NewPersonReview = reviewed };
    }
}
