namespace AgentMemory.Neo4j.Services;

/// <summary>
/// An opt-in diagnostic that counts how many times a store breaks each of five identity invariants. It reads the graph only and
/// returns counts and fixed codes, never text from a conversation. Nothing registers it by default
/// (<c>AddNeo4jAgentMemory</c> does not); call <c>AddIdentityContractCheck()</c> to use it.
/// It changes no behaviour, query or stored datum.
/// <list type="bullet">
/// <item><description><b>I1</b> what was said is kept as said.</description></item>
/// <item><description><b>I2</b> every link has a proof class; a presumed link is never stored as proved.</description></item>
/// <item><description><b>I3</b> no close without its premise; a moved premise reopens.</description></item>
/// <item><description><b>I4</b> a host key or a user's answer overrules every model, on every lane.</description></item>
/// <item><description><b>I5</b> every person fact's subject is bound or held, never silently neither.</description></item>
/// </list>
/// Each result says whether the invariant can be counted by a store written today (<see cref="IdentityInvariantCountability"/>),
/// and why not when it cannot be counted in full. A count of zero for an invariant that is only partly countable does not
/// show that the invariant holds.
/// </summary>
public interface IIdentityContractCheck
{
    /// <summary>Counts the violations of the five invariants for one owner, or for the whole store when <paramref name="ownerId"/> is null or blank.</summary>
    /// <param name="ownerId">The owner to check; null or blank checks every owner.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    Task<IdentityContractReport> RunAsync(string? ownerId, CancellationToken cancellationToken = default);
}

/// <summary>How much of an invariant a store written today lets the check count.</summary>
public enum IdentityInvariantCountability
{
    /// <summary>The whole invariant is counted.</summary>
    Full,
    /// <summary>Part of the invariant is counted; <see cref="IdentityInvariantResult.ReasonCode"/> names what is missing.</summary>
    Partial,
    /// <summary>Nothing is counted yet; <see cref="IdentityInvariantResult.Violations"/> is null and <see cref="IdentityInvariantResult.ReasonCode"/> names what is missing.</summary>
    None
}

/// <summary>What the check found for one invariant: counts and codes only.</summary>
public sealed record IdentityInvariantResult
{
    /// <summary>The invariant: <c>I1</c> to <c>I5</c>.</summary>
    public required string Id { get; init; }
    /// <summary>How much of the invariant is counted.</summary>
    public required IdentityInvariantCountability Countability { get; init; }
    /// <summary>Why the invariant is not counted in full (a fixed code such as <c>needs_authority_rank</c>); null when it is.</summary>
    public string? ReasonCode { get; init; }
    /// <summary>How many violations were counted; null when <see cref="Countability"/> is <see cref="IdentityInvariantCountability.None"/>.</summary>
    public long? Violations { get; init; }
    /// <summary>The counts the violations are made of, by fixed name (for example <c>named</c>, <c>bound</c>, <c>held</c>, <c>neither</c> for I5).</summary>
    public IReadOnlyDictionary<string, long> Counts { get; init; } = new Dictionary<string, long>();
}

/// <summary>The five invariants' results for one owner (or the whole store).</summary>
public sealed record IdentityContractReport
{
    /// <summary>The owner checked; null when the whole store was.</summary>
    public string? OwnerId { get; init; }
    /// <summary>When the check ran.</summary>
    public DateTimeOffset CheckedAtUtc { get; init; }
    /// <summary>The results, in order I1 to I5.</summary>
    public required IReadOnlyList<IdentityInvariantResult> Invariants { get; init; }

    /// <summary>The result of one invariant (<c>I1</c> to <c>I5</c>).</summary>
    public IdentityInvariantResult this[string id] => Invariants.Single(result => result.Id == id);

    /// <summary>The violations counted over every invariant that could be counted.</summary>
    public long TotalViolations => Invariants.Sum(result => result.Violations ?? 0);
}
