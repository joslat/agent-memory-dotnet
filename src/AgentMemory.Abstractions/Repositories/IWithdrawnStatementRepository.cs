using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Abstractions.Repositories;

internal sealed record WithdrawnStatement(string MessageId, string Subject, string Predicate, string Object,
    IReadOnlyDictionary<string, object> Metadata, RetainedStatement? Retained = null)
{
    // No retained fact can also mean that several facts were closed.
    // Only the source lookup can distinguish that from a single claim.
    internal bool IsSoleClaim { get; init; }
    // Revision one still matches the live user text. This says nothing
    // about the current identity or the outcome of a later review.
    internal bool OriginalSubjectText { get; init; }
    internal bool VerifiedRepeat { get; init; }
    internal bool VerifiedRelativeClause { get; init; }
    // Two quotes can describe one occurrence while its identity is still disputed.
    internal ContestedStatement? Contested { get; init; }
}

// An empty withdrawal list is inconclusive. Only an intact source
// inspected by the backend can release an unchecked embedded activity.
internal sealed class CheckedWithdrawalPage(WithdrawnStatement[] statements, IReadOnlySet<string> clear)
    : System.Collections.ObjectModel.ReadOnlyCollection<WithdrawnStatement>(statements)
{
    internal IReadOnlySet<string> ClearSources { get; } = clear;
}

internal sealed record ContestedStatement(string Source, string Role, CompetingRoleClaim Claim);

/// <summary>One still-current fact supported only by the same message.</summary>
internal sealed record RetainedStatement(string Subject, string Predicate, string Object,
    IReadOnlyDictionary<string, object> Metadata);

/// <summary>Optional check of the facts extracted from an owner's recalled messages.</summary>
internal interface IWithdrawnStatementRepository
{
    Task<IReadOnlyList<WithdrawnStatement>> ReadWithdrawnStatementsAsync(
        IReadOnlyList<Message> messages, string ownerId, DateTimeOffset nowUtc, TimeSpan? timeout,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The messages that hold either side of an unresolved identity conflict: a live claim whose person still waits
    /// between candidates, and a live claim of such a candidate with the same predicate and another value.
    /// </summary>
    Task<IReadOnlySet<string>> ReadUnresolvedConflictsAsync(
        IReadOnlyList<Message> messages, string ownerId, TimeSpan? timeout, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

    /// <summary>
    /// The facts, of <paramref name="factIds"/>, that an unresolved conflict contradicts: a live claim whose person still
    /// waits with the fact's subject among its candidates, with the same predicate and another value, or a live claim
    /// paired with the fact as an unresolved update (a hedged edit the claim lifecycle declined). Null when the backend
    /// cannot tell.
    /// </summary>
    Task<IReadOnlySet<string>?> ReadContestedFactsAsync(
        IReadOnlyList<string> factIds, string ownerId, TimeSpan? timeout, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlySet<string>?>(null);
}
