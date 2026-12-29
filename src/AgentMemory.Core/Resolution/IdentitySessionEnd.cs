using AgentMemory.Abstractions.Services;

namespace AgentMemory.Core.Resolution;

/// <summary>
/// The session-end call (<see cref="IIdentitySessionEnd"/>): the held-record pass, then the copy join, each only when it is
/// registered (its option on and identity active). With both off it does nothing.
/// </summary>
internal sealed class IdentitySessionEnd : IIdentitySessionEnd
{
    private readonly IHeldRecordPass? _held;
    private readonly ICopyJoinPass? _copyJoin;

    public IdentitySessionEnd(IHeldRecordPass? held, ICopyJoinPass? copyJoin)
    {
        _held = held;
        _copyJoin = copyJoin;
    }

    public async Task<IdentitySessionEndReport> RunAsync(string ownerId, string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        var held = _held is null ? null : await _held.RunAsync(ownerId, sessionId, cancellationToken).ConfigureAwait(false);
        // After the held pass, so a record it links is already filed when copies are joined.
        var joined = _copyJoin is null ? null : await _copyJoin.RunAsync(ownerId, cancellationToken).ConfigureAwait(false);
        return new IdentitySessionEndReport { HeldPass = held, CopyJoin = joined };
    }
}
