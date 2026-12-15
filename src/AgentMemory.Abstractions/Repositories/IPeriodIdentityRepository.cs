using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;

namespace AgentMemory.Abstractions.Repositories;

/// <summary>One bound endpoint and its original names. Pending rows can only signal ambiguity.</summary>
internal sealed record PeriodIdentityFact(
    Fact Fact, string EntityId, string Kind, IReadOnlyList<string> Names, IdentityFactRole Role, bool Pending);

/// <summary>Owner-private historical evidence. A full page is insufficient to disambiguate identities.</summary>
internal interface IPeriodIdentityRepository
{
    /// <summary>
    /// Null means the decision set could not be verified. An empty complete page allows a
    /// settled relationship with no filed facts, while an incomplete page authorizes no links.
    /// </summary>
    Task<IReadOnlyList<PeriodIdentityFact>?> ReadPeriodIdentitiesAsync(
        DateTimeOffset start, DateTimeOffset end, DateTimeOffset knownAt, bool eventsOnly, int limit,
        MemoryScope scope, CancellationToken cancellationToken = default);
}
