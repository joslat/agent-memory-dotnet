using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Abstractions.Repositories;

/// <summary>Optional check of which stored facts an unresolved identity conflict contradicts.</summary>
internal interface IContestedFactRepository
{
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
