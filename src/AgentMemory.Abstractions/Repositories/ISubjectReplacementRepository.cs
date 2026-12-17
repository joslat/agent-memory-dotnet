using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Abstractions.Repositories;

/// <summary>The two fact versions paired for a writer's update verdict.</summary>
internal sealed record SubjectReplacement(Fact Prior, Fact Current, bool IsCorrection);

/// <summary>Verify both subjects and supersede under the same store locks.</summary>
internal interface ISubjectReplacementRepository
{
    // Check eligibility before judging, releasing the locks before any
    // external call. The actual closure must repeat the check under lock.
    Task<bool> CanCorrectNamedRoleAsync(SubjectReplacement pair, string ownerId,
        CancellationToken cancellationToken = default);

    Task<bool> TryReplaceForSameSubjectAsync(SubjectReplacement pair, string ownerId, FactClosureReason? reason,
        DateTimeOffset? changedAtUtc, CancellationToken cancellationToken = default);
}
