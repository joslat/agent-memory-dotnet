using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;

namespace AgentMemory.Abstractions.Repositories;

/// <summary>Reads exact-owner, decision-owned relationships for a completed period using current knowledge.</summary>
internal interface IPeriodRelationshipRepository
{
    /// <summary>
    /// Returns visible relationships that overlap the inclusive period. An observation can have an
    /// unknown validity start. Its creation time is the knowledge clock, separate from validity.
    /// An implementation may return no evidence if the bounded candidate set is incomplete.
    /// </summary>
    Task<IReadOnlyList<RecalledRelationship>> ReadPeriodRelationshipsAsync(
        DateTimeOffset start, DateTimeOffset end, DateTimeOffset knownAt, int limit,
        MemoryScope scope, CancellationToken cancellationToken = default);
}
