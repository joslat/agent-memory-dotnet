namespace AgentMemory.Core.Extraction;

/// <summary>
/// Where what a close relied on is kept (<c>ClosurePremise</c>, design 53 sections 3.3 c and 4.4 F3). Internal: a storage provider that
/// keeps the identity proof schema implements it; one that does not leaves it unregistered.
/// </summary>
internal interface IClosurePremiseStore
{
    /// <summary>True when the store keeps premises; otherwise the close is applied as before and no premise is written.</summary>
    bool IsEnabled { get; }

    /// <summary>
    /// Writes the premise of one close and applies the close, as one unit: both commit, or neither does. The premise is read from the
    /// store as it is at this moment (the two facts' subject links, the decisions behind them, and what the close is about to
    /// overwrite), so the record is exactly what the close saw. <paramref name="close"/> is the repository's own close, unchanged; it
    /// runs only after the premise is written. When it reports nothing closed, the premise is removed again.
    /// </summary>
    Task<ClosurePremiseOutcome> CloseAsync(string ownerId, ClosurePremiseRequest request,
        Func<CancellationToken, Task<bool>> close, CancellationToken cancellationToken);
}

/// <summary>The close a premise is written for.</summary>
internal sealed record ClosurePremiseRequest(string ClosedFactId, string ClosingFactId, string Source, DateTimeOffset CreatedAtUtc);

/// <summary>
/// What a close and its premise came to. <see cref="Closed"/> is the repository's answer. <see cref="Failed"/>: the premise could not be
/// written, so the close was not applied.
/// </summary>
internal sealed record ClosurePremiseOutcome
{
    public required bool Closed { get; init; }
    public bool Failed { get; init; }
    /// <summary><c>hard</c> or <c>reopenable</c> when a premise was written.</summary>
    public string? Kind { get; init; }
    /// <summary><c>same</c>, <c>different</c> or <c>unknown</c> when a premise was written.</summary>
    public string? SameIdentity { get; init; }
    public string? ClosedClass { get; init; }
    public string? ClosingClass { get; init; }
}
