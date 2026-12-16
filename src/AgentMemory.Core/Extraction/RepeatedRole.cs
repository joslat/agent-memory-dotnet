using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Core.Extraction;

internal interface IRepeatedRoleStore : IQualifiedPersonStore
{
    Task CheckRoleReplayAsync(string ownerId, IReadOnlyList<string> sourceIds, ExtractedFact? unconfirmedRole,
        CancellationToken cancellationToken = default);

    Task<(IdentityDecision Decision, RecordedRole? Recorded)> SaveRepeatedRoleAsync(
        IdentityDecisionWrite request, PersonQualifier cue, string ownerId, CancellationToken cancellationToken = default);
}

// Stored inside the backend's versioned decision receipt. The enclosing proof
// supplies the exact directed role and its original fact and endpoint IDs.
// The decision supplies the actor, owner and both immutable user statements.
internal sealed record RoleAssertion(int Version, string SourceDecisionId, string MessageId,
    int QuoteStart, int QuoteEnd, double Confidence, double ActionConfidence);

internal sealed record RecordedRole(string FactId, string? ReplayedActivityId);

internal sealed record RepeatedRole(IdentityDecisionWrite Source, IdentityDecisionWrite Actor, PersonQualifier Cue,
    ExtractedFact Role, PreparedFact Activity)
{
    internal static RepeatedRole? Find(ExtractionStageResult extraction, PreparedEmbeddings prepared,
        string ownerId, int maxBytes)
    {
        if (extraction is not { AppliedOnce: null, QuotedHolder: null, DistinctPerson: null,
                IdentityRelationships.Count: 0, UnresolvedMentions.Count: 0, ConfirmedFactIds.Count: 0,
                ConfirmedPreferenceIds.Count: 0, FilteredPreferences.Count: 0, FilteredRelationships.Count: 0,
                RawFacts.Count: 2, FilteredFacts.Count: 2, RawEntities: [var actor, var source] } ||
            prepared.Facts is not [var first, var second] || prepared.Preferences.Count != 0 ||
            !extraction.RawFacts.SequenceEqual(extraction.FilteredFacts) ||
            !prepared.Facts.Select(f => f.Item).SequenceEqual(extraction.FilteredFacts) ||
            !Plain(first) || !Plain(second)) return null;

        var (role, activity) = first.Item.Subject == source.Name ? (first.Item, second) : (second.Item, first);
        if (role.Subject != source.Name || role.Object != actor.Name || activity.Item.Subject != actor.Name ||
            role.Subject == role.Object || role.SourceQuoteStart != 0 || role.SourceQuoteEnd is not int end) return null;

        // Only the activity requests a new binding. Verify the proposed
        // corroboration separately against the quoted role and both people.
        var single = extraction with { RawFacts = [activity.Item], FilteredFacts = [activity.Item] };
        if (PersonQualifier.WithImpliedSource(single, ownerId, maxBytes, repeated: true) is not { } pair ||
            pair.Cue.ByRole is not { } named || named.Source != role.Subject || named.Role != role.Predicate ||
            pair.Source.Decision.Context.Sources is not [var current] || end != current.Text.Length ||
            pair.Actor.Decision.Observation.OwnerId != ownerId ||
            pair.Actor.Decision.Observation.SourceMessageIds is not [var root] || root != current.SourceId ||
            pair.Source.Decision.Observation.SourceMessageIds is not [var other] || other != root ||
            pair.Source.ExpectedCandidates.Any(c => !c.EvidenceComplete)) return null;
        var assertion = new RoleAssertion(1, pair.Source.Decision.DecisionId, root, 0, end,
            role.Confidence, activity.Item.Confidence);
        return new(pair.Source, pair.Actor, pair.Cue with { Reassertion = assertion }, role, activity);
    }

    private static bool Plain(PreparedFact fact) => fact is { AdditionalClosings.Count: 0, Item:
        { Replaces: null, ReplacesId: null, ReplacementIsCorrection: false, AlsoReplacesIds.Count: 0,
          ValidFrom: null, ValidUntil: null, OccurredOn: null, SourceTurn: null, SourceRole: null or "user",
          Confidence: >= 0 and <= 1 } };
}
