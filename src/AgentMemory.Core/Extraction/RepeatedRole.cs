using System.Text.Json.Serialization;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Resolution;

namespace AgentMemory.Core.Extraction;

internal interface IRepeatedRoleStore : IQualifiedPersonStore
{
    Task<RecordedRole?> CheckRoleReplayAsync(string ownerId, IReadOnlyList<string> sourceIds,
        ExtractedFact? unconfirmedRole, RoleCollision? collision, CancellationToken cancellationToken = default);

    Task<(IdentityDecision Decision, RecordedRole? Recorded)> SaveRepeatedRoleAsync(
        IdentityDecisionWrite request, PersonQualifier cue, string ownerId, CancellationToken cancellationToken = default);
}

// Stored inside the backend's versioned decision receipt. The enclosing proof
// supplies the exact directed role and its original fact and endpoint IDs.
// The decision supplies the actor, owner and both immutable user statements.
internal sealed record RoleAssertion(int Version, string SourceDecisionId, string MessageId,
    int QuoteStart, int QuoteEnd, double Confidence, double ActionConfidence)
{
    // Version 1 cites the whole statement twice. Keep its JSON unchanged.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ActionQuoteStart { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ActionQuoteEnd { get; init; }

    internal bool Covers(IdentitySourceFragment statement, string name, PersonQualifier.RoleReference named)
    {
        string text = statement.Text;
        if (statement.SourceId != MessageId || QuoteStart != 0 || text.Length is 0 or > 2048 ||
            PersonQualifier.NamedRole(text, name, named.Predicate, named.Value) != named) return false;
        if (Version == 1) return QuoteEnd == text.Length && ActionQuoteStart is null && ActionQuoteEnd is null;
        if (Version != 2 || ActionQuoteStart is not int from || ActionQuoteEnd != text.Length ||
            from <= 0 || from != text.IndexOf(name, StringComparison.Ordinal) ||
            from != text.LastIndexOf(name, StringComparison.OrdinalIgnoreCase) ||
            QuoteEnd != from + name.Length || QuoteEnd >= text.Length || !text.EndsWith('.')) return false;
        // The role and the literal terminal activity meet only at one full
        // name. Do not combine separate mentions or absorb a qualifier.
        var prefix = text[..from].Replace('’', '\'');
        var possessive = $"{named.Source}'s {named.Role}";
        var action = $" {named.Predicate} {named.Value}.";
        return prefix == possessive + " " && text[QuoteEnd..] == action ||
            prefix == possessive + ", " && text[QuoteEnd..] == "," + action;
    }

    internal bool MatchesActivity(Fact fact) =>
        SourceQuoteMetadata.MatchesRange(fact.Metadata, ActionQuoteStart ?? QuoteStart, ActionQuoteEnd ?? QuoteEnd);
}

internal sealed record RecordedRole(string PersistedId, string? ReplayedActivityId, RoleCollision? Competition = null);

internal sealed record RoleCollision(ExtractedFact Role, PreparedFact Activity,
    IdentityDecision Source, IdentityDecision Actor, IdentitySourceFragment Statement);

internal sealed record RepeatedRole(IdentityDecisionWrite Source, IdentityDecisionWrite Actor, PersonQualifier Cue,
    ExtractedFact Role, PreparedFact Activity)
{
    private static (ExtractedFact Role, PreparedFact Activity)? Pair(ExtractionStageResult extraction, PreparedEmbeddings prepared)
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
            role.Subject == role.Object) return null;
        return (role, activity);
    }

    internal static RepeatedRole? Find(ExtractionStageResult extraction, PreparedEmbeddings prepared,
        string ownerId, int maxBytes)
    {
        if (Pair(extraction, prepared) is not { } items || items.Role.SourceQuoteStart != 0 ||
            items.Role.SourceQuoteEnd is not int end || items.Activity.Item.SourceQuoteStart is not int from ||
            items.Activity.Item.SourceQuoteEnd is not int stop || extraction.IdentityPlans is not [_, var source] ||
            extraction.SourceMessageIds is not [var root]) return null;
        var (role, activity) = items;
        var assertion = new RoleAssertion(from == 0 ? 1 : 2, source.Decision.DecisionId, root, 0, end,
            role.Confidence, activity.Item.Confidence);
        if (from != 0) assertion = assertion with { ActionQuoteStart = from, ActionQuoteEnd = stop };

        // Only the activity requests a new binding. Verify the proposed
        // corroboration separately against the quoted role and both people.
        var single = extraction with { RawFacts = [activity.Item], FilteredFacts = [activity.Item] };
        if (PersonQualifier.WithImpliedSource(single, ownerId, maxBytes, assertion) is not { } pair ||
            pair.Cue.ByRole is not { } named || named.Source != role.Subject || named.Role != role.Predicate ||
            PersonQualifier.CurrentStatement(pair.Source.Decision.Context) is not { } current ||
            !assertion.Covers(current, role.Object, named) ||
            pair.Actor.Decision.Observation.OwnerId != ownerId ||
            pair.Actor.Decision.Observation.SourceMessageIds is not [var target] || target != current.SourceId ||
            pair.Source.Decision.Observation.SourceMessageIds is not [var other] || other != root ||
            pair.Source.ExpectedCandidates.Any(c => !c.EvidenceComplete)) return null;
        return new(pair.Source, pair.Actor, pair.Cue with { Reassertion = assertion }, role, activity);
    }

    // Detect a possible collision even if a citation is incomplete. Only
    // the store knows whether an exact role already exists. In that case
    // it must check both quotes before accepting either operation.
    internal static RoleCollision? Collision(ExtractionStageResult extraction, PreparedEmbeddings prepared,
        IReadOnlyList<(IdentityDecision Decision, Entity Entity)> saved, string ownerId)
    {
        if (extraction is not { Path: ExtractionPath.Writer, WrittenByWriter: true, SourceMessageIds: [var root],
                RawRelationships.Count: 0, RawPreferences.Count: 0, IdentityIncludeSharedSources: false,
                IdentityPlans.Count: 2 } || extraction.IdentityPlans.Any(p => p.IncludeShared ||
                p.ExpectedCandidates.Any(c => !c.EvidenceComplete)) || saved.Count != 2 ||
            Pair(extraction, prepared) is not { } pair) return null;
        var (role, activity) = pair;
        if (!PersonQualifier.FullName(role.Subject) || !PersonQualifier.FullName(role.Object) ||
            !IdentityRelationCue.CanDescribeKnownPerson(role.Predicate) ||
            !PersonQualifier.Action(activity.Item.Predicate, activity.Item.Object)) return null;
        var (source, actor) = saved[0].Decision.Observation.Name == role.Subject
            ? (saved[0].Decision, saved[1].Decision) : (saved[1].Decision, saved[0].Decision);
        if (source is not { Status: IdentityDecisionKind.Confirmed, ConfirmedEntityId: not null } ||
            actor.Status is not (IdentityDecisionKind.Pending or IdentityDecisionKind.New) ||
            source.Observation.Name != role.Subject || actor.Observation.Name != role.Object ||
            !Evidence(source) || !Evidence(actor) || source.DecisionId == actor.DecisionId ||
            PersonQualifier.CurrentStatement(actor.Context) is not { } statement ||
            PersonQualifier.CurrentStatement(source.Context) is not { } origin ||
            statement.SourceId != root || origin.SourceId != root) return null;
        if (statement.Text.Length is 0 or > 2048 || statement.Text != origin.Text ||
            !statement.Text.Contains(role.Subject, StringComparison.Ordinal) ||
            !statement.Text.Contains(role.Object, StringComparison.Ordinal) ||
            !statement.Text.Contains(role.Predicate, StringComparison.OrdinalIgnoreCase) ||
            !statement.Text.Contains(activity.Item.Predicate + " " + activity.Item.Object, StringComparison.Ordinal))
            return null;
        return new(role, activity, source, actor, statement);

        bool Evidence(IdentityDecision d) => d is { Version: 1, LatestReview: null, Observation.Type: "PERSON",
            Observation.SourceMessageIds: [var observation] } && d.Observation.OwnerId == ownerId && observation == root;
    }

    private static bool Plain(PreparedFact fact) => fact is { AdditionalClosings.Count: 0, Item:
        { Replaces: null, ReplacesId: null, ReplacementIsCorrection: false, AlsoReplacesIds.Count: 0,
          ValidFrom: null, ValidUntil: null, OccurredOn: null, SourceTurn: null, SourceRole: null or "user",
          Confidence: >= 0 and <= 1 } };
}
