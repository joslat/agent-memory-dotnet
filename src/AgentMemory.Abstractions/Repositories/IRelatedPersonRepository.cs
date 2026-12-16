using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Abstractions.Repositories;

/// <summary>One visible directed fact. A contested target is a set of possible IDs, never a preferred one.</summary>
internal sealed record RelatedPersonRoute(string FactId, string SourceId, string? TargetId,
    IReadOnlyList<string>? PossibleTargets = null);

/// <summary>Optional live read. The store verifies the complete route before returning subject facts.</summary>
internal interface IRelatedPersonRepository
{
    Task<IReadOnlyList<Fact>> ReadRelatedPersonAsync(RelatedPersonRoute route, string ownerId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken = default);
}
