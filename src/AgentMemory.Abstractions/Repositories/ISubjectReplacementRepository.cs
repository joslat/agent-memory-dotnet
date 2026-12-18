using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Abstractions.Repositories;

/// <summary>The two fact versions paired for a writer's update verdict.</summary>
internal sealed record SubjectReplacement(Fact Prior, Fact Current, bool IsCorrection)
{
    internal (string Prior, string Current)? Relationships { get; init; }
}

/// <summary>Verify both subjects and supersede under the same store locks.</summary>
internal interface ISubjectReplacementRepository
{
    // Only a store enforcing the explicit statement rule at commit
    // can decline an unmarked correction before asking the judge.
    bool RequiresExplicitSubjectCorrections => false;

    // Check eligibility before judging, releasing the locks before any
    // external call. The actual closure must repeat the check under lock.
    Task<bool> CanCorrectNamedRoleAsync(SubjectReplacement pair, string ownerId,
        CancellationToken cancellationToken = default);

    Task<bool> TryReplaceForSameSubjectAsync(SubjectReplacement pair, string ownerId, FactClosureReason? reason,
        DateTimeOffset? changedAtUtc, CancellationToken cancellationToken = default);
}
