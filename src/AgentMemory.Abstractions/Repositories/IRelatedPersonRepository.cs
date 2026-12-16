using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Abstractions.Repositories;

/// <summary>Known spellings can veto a related action, never establish it.</summary>
internal sealed record PersonActionScope(string Verb, IReadOnlyList<string> SourceKeys, IReadOnlyList<string> HolderKeys)
{
    internal IReadOnlyList<string> SubjectKeys { get; } = [.. SourceKeys, .. HolderKeys];
    internal bool CompleteActivities { get; init; }
}

/// <summary>One visible directed fact. A contested target is a set of possible IDs, never a preferred one.</summary>
internal sealed record RelatedPersonRoute(string FactId, string SourceId, string? TargetId,
    IReadOnlyList<string>? PossibleTargets = null, Fact? ExpectedRole = null,
    PersonActionScope? ActionScope = null)
{
    // Search, the person lookup and the final binding read can see different
    // versions of a fact with the same ID. Ignore embeddings and ranking data.
    internal static bool SameEvidence(Fact a, Fact b) =>
        a.FactId == b.FactId && a.OwnerId == b.OwnerId &&
        a.InvalidatedAtUtc is null && b.InvalidatedAtUtc is null &&
        a.Subject == b.Subject && a.Predicate == b.Predicate && a.Object == b.Object &&
        a.CreatedAtUtc == b.CreatedAtUtc && a.ValidFrom == b.ValidFrom &&
        a.ValidUntil == b.ValidUntil && a.OccurredOn == b.OccurredOn &&
        a.ValidFromPrecision == b.ValidFromPrecision && a.ValidUntilPrecision == b.ValidUntilPrecision &&
        a.OccurredOnPrecision == b.OccurredOnPrecision && a.Confidence == b.Confidence &&
        a.Metadata.GetTrustLevel() == b.Metadata.GetTrustLevel() &&
        a.SourceMessageIds.Count > 0 && a.SourceMessageIds.SequenceEqual(b.SourceMessageIds, StringComparer.Ordinal);
}

/// <summary>Optional live read. The store verifies the complete route before returning subject facts.</summary>
internal interface IRelatedPersonRepository
{
    // Recheck both ends of a role and the subject of each activity in one batch.
    const int MaxRankedPersonHits = 64;

    // Unknown predicates are never proof of a relationship. A stored
    // competing observation can still veto the exact ranked fact.
    Task<IReadOnlyList<string>> ReadContestedRoleIdsAsync(IReadOnlyList<string> ids, string ownerId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Fact>> ReadSettledPersonHitsAsync(IReadOnlyList<string> roleIds,
        IReadOnlyList<string> activityIds, string ownerId, DateTimeOffset nowUtc, CancellationToken cancellationToken = default);

    // Both endpoints and the activity must still belong to one explicit introduction.
    Task<IReadOnlyList<Fact>> ReadIntroducedActivitiesAsync(Fact role, string sourceId,
        IReadOnlyList<string> activityIds, string ownerId, DateTimeOffset nowUtc, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Fact>> ReadRelatedPersonAsync(RelatedPersonRoute route, string ownerId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken = default);
}
