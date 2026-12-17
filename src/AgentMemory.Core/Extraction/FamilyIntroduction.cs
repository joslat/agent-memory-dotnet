using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;

namespace AgentMemory.Core.Extraction;

internal interface IFamilyIntroductionStore
{
    Task<bool> IsFirstIntroductionAsync(string ownerId, string root, FamilyIntroduction proposal,
        CancellationToken cancellationToken = default);

    Task<FamilyReplay?> ReadFamilyReplayAsync(string ownerId, IReadOnlyList<string> roots,
        FamilyIntroduction? current, CancellationToken cancellationToken = default);
}

internal sealed record FamilyReplay(string AnchorId, string ActorId, string RelationId, string ActionId);

// Require a directed family relationship and an independently named action in one
// assertion. Neither endpoint can refer to an existing identity.
internal sealed record FamilyIntroduction(string Text, ExtractedFact Role, ExtractedFact Action,
    IReadOnlyList<IdentityDecisionWrite> Missing)
{
    internal const string Receipt = "identity_quoted_family_introduction";

    internal static FamilyIntroduction? Find(string text, IReadOnlyList<ExtractedFact> facts,
        IReadOnlyList<ExtractedEntity> mentions, double minimum)
    {
        if (text.Length is 0 or > 2048 || facts is not [var a, var b] || mentions.Count > 1 ||
            !Supported(a) || !Supported(b)) return null;
        var (role, action) = IdentityRelationCue.IsFamilyRole(a.Predicate) ? (a, b) : (b, a);
        if (!IdentityRelationCue.IsFamilyRole(role.Predicate) || role.Object != action.Subject ||
            !Name(role.Subject) || !Name(role.Object) ||
            QuotedRoleHolder.InstitutionName(role.Subject) || QuotedRoleHolder.InstitutionName(role.Object) ||
            !PersonQualifier.Action(action.Predicate, action.Object) ||
            PersonQualifier.UncertainAction(action.Predicate, action.Object)) return null;
        if (mentions is [var supplied] &&
            (supplied is not { Type: "PERSON", Reference: null, Aliases.Count: 0, Attributes.Count: 0 } ||
             supplied.Confidence < minimum || supplied.Name != role.Subject && supplied.Name != role.Object)) return null;
        // Never join two separate occurrences merely because they spell the
        // same name. Require one occurrence and the full, literal description.
        if (!Once(role.Subject) || !Once(role.Object)) return null;
        var named = PersonQualifier.DescribedIntroduction(text, action.Subject, action.Predicate, action.Object);
        if (named is null && PersonQualifier.TryPriorAssertion(text, action.Subject, action.Predicate, action.Object, out var introduction))
            named = introduction;
        return named == (role.Subject, role.Predicate) ? new(text, role, action, []) : null;

        static bool Name(string name) => PersonQualifier.FullName(name) && name.Split(' ').All(token =>
            token.ToLowerInvariant() is not ("my" or "his" or "her" or "their" or "your" or "our" or "its" or
                "this" or "that" or "the" or "an" or "another" or "other" or "some" or "any" or "each" or "every"));

        bool Once(string name)
        {
            int start = text.IndexOf(name, StringComparison.OrdinalIgnoreCase);
            return start >= 0 && start == text.LastIndexOf(name, StringComparison.OrdinalIgnoreCase);
        }
        bool Supported(ExtractedFact f) => f.SourceQuoteStart == 0 && f.SourceQuoteEnd == text.Length &&
            f.SourceRole is null or "user" && f.SourceTurn is null or 1 &&
            f.Confidence >= minimum && f.Confidence <= 1 && f.Replaces is null && f.ReplacesId is null && !f.ReplacementIsCorrection &&
            f.ValidFrom is null && f.ValidUntil is null && f.OccurredOn is null;
    }

    internal bool Accepts(IdentityDecisionWrite plan, string owner, string root)
    {
        var d = plan.Decision;
        return !plan.IncludeShared && d is { Status: IdentityDecisionKind.New, ConfirmedEntityId: null,
            PendingEntityIds.Count: 0, Observation: { Type: "PERSON", Aliases.Count: 0, SourceMessageIds: [var from] } person } &&
            (person.Name == Role.Subject || person.Name == Role.Object) && person.OwnerId == owner && from == root &&
            PersonQualifier.CurrentStatement(d.Context) is { } current && current.SourceId == root && current.Text == Text &&
            !d.Diagnostics.Contains("exact_lookup_incomplete") && !d.Diagnostics.Contains("identity_sources_omitted_budget");
    }
}

internal sealed partial class IdentityIngestion
{
    private readonly IdentityPlanner? _firstMentionPlanner;
    internal bool ObserveFamilyIntroductions => _firstMentionPlanner is not null && MaxMentions >= 2;
    internal bool CheckFamilyReplay => _configuration.ObserveQuotedFamilyIntroductions;

    internal async Task<FamilyIntroduction?> PlanIntroductionAsync(FamilyIntroduction candidate,
        IReadOnlyList<IdentityDecisionWrite> supplied, ExtractionWindow window, MemoryScope scope,
        CancellationToken cancellationToken = default)
    {
        string owner = scope.OwnerId!;
        string root = window.Targets.Single().MessageId;
        if (supplied.Any(plan => !candidate.Accepts(plan, owner, root))) return null;
        List<IdentityDecisionWrite> missing = [];
        foreach (var name in new[] { candidate.Role.Subject, candidate.Role.Object })
        {
            if (supplied.Any(p => p.Decision.Observation.Name == name)) continue;
            var mention = new ExtractedEntity
            {
                Name = name, Type = "PERSON", Confidence = Math.Min(candidate.Role.Confidence, candidate.Action.Confidence)
            };
            var plan = await PlanAsync(mention, window, scope, cancellationToken, firstMention: true).ConfigureAwait(false);
            if (!candidate.Accepts(plan, owner, root) || plan.ExpectedCandidates.Count != 0) return null;
            missing.Add(plan with { Decision = plan.Decision with
            {
                Diagnostics = [.. plan.Decision.Diagnostics, FamilyIntroduction.Receipt]
            } });
        }
        return candidate with { Missing = missing.AsReadOnly() };
    }

    // Detect a retry by its original source even after re-extraction loses an
    // entity, quote or fact. Rewriting either triple would revive a withdrawal.
    internal async Task<PersistenceResult?> ReplayIntroductionAsync(ExtractionStageResult input, PreparedEmbeddings prepared,
        string? owner, List<IngestionItemOutcome> outcomes, CancellationToken cancellationToken = default)
    {
        if (!_configuration.ObserveQuotedFamilyIntroductions || _repository is not IFamilyIntroductionStore store ||
            owner is null || input.SourceMessageIds.Count == 0 || prepared.Facts.Count == 0) return null;
        var current = input is { SourceMessageIds.Count: 1, WrittenByWriter: true, RawRelationships.Count: 0,
            RawPreferences.Count: 0, ConfirmedFactIds.Count: 0, ConfirmedPreferenceIds.Count: 0 } &&
            input.RawFacts.SequenceEqual(input.FilteredFacts) &&
            prepared.Facts.Select(f => f.Item).SequenceEqual(input.FilteredFacts)
                ? FamilyIntroduction.Find(input.SourceText, input.FilteredFacts, [], 0) : null;
        var replay = await store.ReadFamilyReplayAsync(owner, input.SourceMessageIds, current, cancellationToken)
            .ConfigureAwait(false);
        if (replay is null) return null;
        if (current is null || input.RawEntities.Any(e => e.Type != "PERSON" ||
            e.Name != current.Role.Subject && e.Name != current.Role.Object))
            throw new InvalidOperationException("The original family introduction changed.");
        void Found(MemoryItemKind type, string key, string id) =>
            PersistenceOutcomes.RecordSuccess(outcomes, type, key, id, MemoryWriteEffect.AlreadyStored);
        Found(MemoryItemKind.Entity, current.Role.Subject, replay.AnchorId);
        Found(MemoryItemKind.Entity, current.Role.Object, replay.ActorId);
        Found(MemoryItemKind.Fact, FactNames.FactSourceKey(current.Role), replay.RelationId);
        Found(MemoryItemKind.Fact, FactNames.FactSourceKey(current.Action), replay.ActionId);
        return new() { EntityCount = 2, FactCount = 2, Outcomes = outcomes };
    }

    private async Task<ExtractionStageResult> AdmitIntroductionAsync(ExtractionStageResult input, PreparedEmbeddings prepared,
        string? owner, CancellationToken cancellationToken)
    {
        if (!ObserveFamilyIntroductions || _repository is not IFamilyIntroductionStore store || owner is null ||
            input is not { SourceMessageIds: [var root], FamilyIntroduction: { } proposal, QuotedHolder: null,
                DistinctPerson: null, IdentityIncludeSharedSources: false } ||
            input.SourceText != proposal.Text || input.IdentityPlans.Count != input.RawEntities.Count ||
            !input.RawFacts.SequenceEqual(input.FilteredFacts) ||
            !prepared.Facts.Select(f => f.Item).SequenceEqual(input.FilteredFacts) ||
            FamilyIntroduction.Find(proposal.Text, input.FilteredFacts, input.RawEntities, 0) is not { } current ||
            current.Role != proposal.Role || current.Action != proposal.Action) return input;
        IdentityDecisionWrite[] plans = [.. input.IdentityPlans, .. proposal.Missing];
        if (plans is not [var a, var b] || a.Decision.Observation.Name == b.Decision.Observation.Name ||
            plans.Any(p => !proposal.Accepts(p, owner, root)) ||
            !await store.IsFirstIntroductionAsync(owner, root, proposal, cancellationToken).ConfigureAwait(false)) return input;
        return input with
        {
            IdentityPlans = plans,
            UnresolvedMentions = input.UnresolvedMentions.Where(m => !proposal.Missing.Any(p =>
                PersonMentions.Key(p.Decision.Observation.Name) == PersonMentions.Key(m.Said))).ToArray()
        };
    }
}
