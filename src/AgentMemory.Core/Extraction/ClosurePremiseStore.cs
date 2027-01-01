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
    /// runs only after the premise is written. When it reports nothing closed, the premise is removed again. With
    /// <see cref="ClosurePremiseRequest.HoldReopenable"/> a premise that is not <c>hard</c> is written as <c>held</c> with the
    /// <c>POSSIBLY_REPLACED_BY</c> mark, in the same unit, and <paramref name="close"/> is not run.
    /// </summary>
    Task<ClosurePremiseOutcome> CloseAsync(string ownerId, ClosurePremiseRequest request,
        Func<CancellationToken, Task<bool>> close, CancellationToken cancellationToken);
}

/// <summary>The close a premise is written for.</summary>
internal sealed record ClosurePremiseRequest(string ClosedFactId, string ClosingFactId, string Source, DateTimeOffset CreatedAtUtc)
{
    /// <summary>
    /// <c>ExtractionOptions.ClassAwareClose</c>: a close whose premise is not <c>hard</c> is held, not applied. The premise is stored
    /// with the kind <c>held</c> and the closed fact is marked <c>POSSIBLY_REPLACED_BY</c> the closing fact, in the same unit; the close
    /// passed in is not run. False: every close is applied as before.
    /// </summary>
    public bool HoldReopenable { get; init; }

    /// <summary>
    /// <c>ExtractionOptions.ClassAwareCloseAcrossIdentitiesOnly</c>, with <see cref="HoldReopenable"/>: only a premise whose two facts
    /// sit on different identities is held; every other close is applied as with <see cref="HoldReopenable"/> off.
    /// </summary>
    public bool HoldOnlyAcrossIdentities { get; init; }
}

/// <summary>
/// What a close and its premise came to. <see cref="Closed"/> is the repository's answer. <see cref="Failed"/>: the premise could not be
/// written, so the close was not applied. <see cref="Held"/>: the close was held (<see cref="ClosurePremiseRequest.HoldReopenable"/>),
/// so the fact stays live and nothing was closed.
/// </summary>
internal sealed record ClosurePremiseOutcome
{
    public required bool Closed { get; init; }
    public bool Failed { get; init; }
    /// <summary>The close was held: its premise and the <c>POSSIBLY_REPLACED_BY</c> mark were written and the fact stays live.</summary>
    public bool Held { get; init; }
    /// <summary><c>hard</c>, <c>reopenable</c>, or <c>held</c> (a held close) when a premise was written.</summary>
    public string? Kind { get; init; }
    /// <summary><c>same</c>, <c>different</c> or <c>unknown</c> when a premise was written.</summary>
    public string? SameIdentity { get; init; }
    public string? ClosedClass { get; init; }
    public string? ClosingClass { get; init; }
}
