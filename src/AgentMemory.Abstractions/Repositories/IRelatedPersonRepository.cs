using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Abstractions.Repositories;

/// <summary>One directed fact already visible to the caller, with both expected people.</summary>
internal sealed record RelatedPersonRoute(string FactId, string SourceId, string TargetId);

/// <summary>Optional live read. The store verifies the complete route before returning subject facts.</summary>
internal interface IRelatedPersonRepository
{
    Task<IReadOnlyList<Fact>> ReadRelatedPersonAsync(RelatedPersonRoute route, string ownerId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken = default);
}
