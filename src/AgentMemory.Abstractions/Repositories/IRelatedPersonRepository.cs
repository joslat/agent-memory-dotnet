using System.Text.Json;
using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Abstractions.Repositories;

// A ranked hit can fill the last slot before expansion. A group request
// must never fall back to the less restrictive single-action check.
// The chat excerpt check cannot infer a rejection from a directory lookup.
internal enum ReviewedActionCheck { Off, Single, GroupRequired, GroupVerified, Excerpt, AdditivePair }

/// <summary>Known spellings can veto a related action, never establish it.</summary>
internal sealed record PersonActionScope(string Verb, IReadOnlyList<string> SourceKeys, IReadOnlyList<string> HolderKeys)
{
    internal IReadOnlyList<string> SubjectKeys { get; } = [.. SourceKeys, .. HolderKeys];
    internal bool CompleteActivities { get; init; }
    // A nonempty result must certify both consecutive returns and their
    // distinct objects against the same introducing role and activity.
    internal bool RequireAdditivePair { get; init; }
    internal bool AllowFamilyDeclaration { get; init; }
    internal bool VerifyReviewedActions { get; init; }
}

/// <summary>One visible directed fact. A contested target is a set of possible IDs, never a preferred one.</summary>
internal sealed record RelatedPersonRoute(string FactId, string SourceId, string? TargetId,
    IReadOnlyList<string>? PossibleTargets = null, Fact? ExpectedRole = null,
    PersonActionScope? ActionScope = null)
{
    // Search, the person lookup and the final binding read can see different
    // versions of a fact with the same ID. Ignore embeddings and ranking data.
    internal static bool SameAnswerEvidence(Fact a, Fact b)
    {
        if (!SameEvidence(a, b) || !Range(a, out var first) || !Range(b, out var second)) return false;
        return first == second;
    }

    internal static bool QuotesWholeMessage(Fact fact, int length) =>
        Range(fact, out var span) && span == (0, length);

    private static bool Range(Fact fact, out (int Start, int End)? range)
    {
        range = null;
        var data = fact.Metadata;
        if (data.ContainsKey("subject_surface") || data.ContainsKey("object_surface")) return false;
        if (!data.ContainsKey("source_quote_start") && !data.ContainsKey("source_quote_end")) return true;
        if (Number(data.GetValueOrDefault("source_quote_start")) is not int from ||
            Number(data.GetValueOrDefault("source_quote_end")) is not int to || from < 0 || from >= to) return false;
        range = (from, to);
        return true;
    }

    // Neo4j materializes metadata independently on each read. Compare the
    // integer offsets, never the identity of the backing JSON document.
    private static int? Number(object? value) => value switch
    {
        int n => n,
        JsonElement { ValueKind: JsonValueKind.Number } j when j.TryGetInt32(out var n) => n,
        _ => null
    };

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

    // Discover one directed link behind a full detail page. The caller must
    // still prove the relationship and its activity together before use.
    Task<Fact?> FindBoundRoleAsync(string sourceId, string role, string ownerId, DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default);

    // Unknown predicates are never proof of a relationship. A stored
    // competing observation can still veto the exact ranked fact.
    Task<IReadOnlyList<string>> ReadContestedRoleIdsAsync(IReadOnlyList<string> ids, string ownerId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken = default);

    // A current relationship with a missing endpoint can veto an action
    // under its holder's name. It cannot authorize a traversal or a link.
    Task<IReadOnlyList<string>> ReadUnfiledRoleActionsAsync(IReadOnlyList<Fact> candidates, string source, string role,
        string ownerId, DateTimeOffset nowUtc, ReviewedActionCheck reviewCheck, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Fact>> ReadSettledPersonHitsAsync(IReadOnlyList<string> roleIds,
        IReadOnlyList<string> activityIds, string ownerId, DateTimeOffset nowUtc, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Fact>> ReadLivePersonHitsAsync(IReadOnlyList<string> roleIds,
        IReadOnlyList<string> activityIds, string ownerId, DateTimeOffset nowUtc, ReviewedActionCheck reviewCheck = ReviewedActionCheck.Off,
        (string FactId, string Verb)? directAction = null, CancellationToken cancellationToken = default);

    // Both endpoints and the activity must still belong to one explicit introduction.
    Task<IReadOnlyList<Fact>> ReadIntroducedActivitiesAsync(Fact role, string sourceId,
        IReadOnlyList<string> activityIds, string ownerId, DateTimeOffset nowUtc, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Fact>> ReadRelatedPersonAsync(RelatedPersonRoute route, string ownerId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken = default);
}
