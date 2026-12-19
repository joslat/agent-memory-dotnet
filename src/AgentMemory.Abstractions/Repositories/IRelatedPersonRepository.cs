using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Abstractions.Repositories;

/// <summary>One visible directed fact. The target is the one confirmed person the fact's object names.</summary>
internal sealed record RelatedPersonRoute(string FactId, string SourceId, string TargetId);

/// <summary>Optional live read. The store verifies the complete route before returning subject facts.</summary>
internal interface IRelatedPersonRepository
{
    Task<IReadOnlyList<Fact>> ReadRelatedPersonAsync(RelatedPersonRoute route, string ownerId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken = default);
}
