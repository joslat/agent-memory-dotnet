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
        Lazy<FamilyIntroduction?> input, bool checkDeclarations, bool verifyNames, CancellationToken cancellationToken = default);
}

internal sealed record FamilyReplay(string AnchorId, string ActorId, string RelationId, string? ActionId);

// A declaration names both people without an action. An introduction
// with an action must also name the actor. Neither route can join an identity.
internal sealed record FamilyIntroduction(string Text, ExtractedFact Role, ExtractedFact? Action,
    IReadOnlyList<IdentityDecisionWrite> Missing)
{
    internal const string Receipt = "identity_quoted_family_introduction";
    internal const string DeclarationReceipt = "identity_quoted_family_declaration";

    internal static bool UncertainClaim(string text, string subject, string predicate, string holder) =>
        IdentityRelationCue.IsFamilyRole(predicate) &&
        NameForVeto(subject) && NameForVeto(holder) &&
        PersonMentions.UncertainFamilyAssertion(text, subject, holder);

    // A denial can concern a name that the positive declaration reader
    // cannot prove. Relax only the shape check. Match the complete original
    // spelling in the user's text and never use this test to join people.
    private static bool NameForVeto(string name)
    {
        if (name.AsSpan().IndexOfAny('-', '\'', '’') < 0) return PersonQualifier.FullName(name);
        for (int i = 0; i < name.Length; i++)
        {
            if (name[i] is not ('-' or '\'' or '’')) continue;
            if (i == 0 || i + 1 == name.Length || !char.IsLetter(name[i - 1]) || !char.IsLetter(name[i + 1]))
                return false;
            if (name[i] != '-' && name[i + 1] is 's' or 'S' && (i + 2 == name.Length || name[i + 2] == ' '))
                return false;
        }
        return PersonQualifier.FullName(name.Replace("-", "", StringComparison.Ordinal)
            .Replace("'", "", StringComparison.Ordinal).Replace("’", "", StringComparison.Ordinal));
    }

    internal static FamilyIntroduction? Find(string text, IReadOnlyList<ExtractedFact> facts,
        IReadOnlyList<ExtractedEntity> mentions, double minimum, bool declaration = false)
    {
        if (text.Length is 0 or > 2048 || mentions.Count > 1 || facts.Count != (declaration ? 1 : 2) ||
            !facts.All(Supported)) return null;
        var role = facts[0];
        ExtractedFact? action = declaration ? null : facts[1];
        if (action is not null && !IdentityRelationCue.IsFamilyRole(role.Predicate)) (role, action) = (action, role);
        if (!IdentityRelationCue.IsFamilyRole(role.Predicate) ||
            !Name(role.Subject) || !Name(role.Object) ||
            QuotedRoleHolder.InstitutionName(role.Subject) || QuotedRoleHolder.InstitutionName(role.Object)) return null;
        if (mentions is [var supplied] &&
            (supplied is not { Type: "PERSON", Reference: null, Aliases.Count: 0, Attributes.Count: 0 } ||
             supplied.Confidence < minimum || supplied.Name != role.Subject && supplied.Name != role.Object)) return null;
        // Never join two separate occurrences merely because they spell the
        // same name. Require one occurrence and the full, literal description.
        if (!Once(role.Subject) || !Once(role.Object)) return null;
        if (action is null)
            return role.AlsoReplacesIds.Count == 0 &&
                PersonQualifier.DeclaresFamily(text, role.Subject, role.Predicate, role.Object)
                ? new(text, role, null, []) : null;
        if (role.Object != action.Subject || !PersonQualifier.Action(action.Predicate, action.Object) ||
            PersonQualifier.UncertainAction(action.Predicate, action.Object)) return null;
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
    internal bool CanReadFamilyDeclarations => ObserveFamilyIntroductions && _configuration.ObserveQuotedFamilyDeclarations;
    internal bool CheckFamilyAssertions => CanReadFamilyDeclarations && _configuration.DeferUncertainPersonReferences;
    internal bool CheckFamilyReplay =>
        _configuration.ObserveQuotedFamilyIntroductions || _configuration.ObserveQuotedFamilyDeclarations;

    internal FamilyIntroduction? FindIntroduction(string text, IReadOnlyList<ExtractedFact> facts,
        IReadOnlyList<ExtractedEntity> mentions, double minimum) => facts.Count switch
    {
        1 when _configuration.ObserveQuotedFamilyDeclarations =>
            FamilyIntroduction.Find(text, facts, mentions, minimum, declaration: true),
        2 when _configuration.ObserveQuotedFamilyIntroductions =>
            FamilyIntroduction.Find(text, facts, mentions, minimum),
        _ => null
    };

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
                Name = name, Type = "PERSON", Confidence = candidate.Action is { } action
                    ? Math.Min(candidate.Role.Confidence, action.Confidence) : candidate.Role.Confidence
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
        if (!CheckFamilyReplay || _repository is not IFamilyIntroductionStore store ||
            owner is null || input.SourceMessageIds.Count == 0 ||
            prepared.Facts.Count == 0 && !_configuration.ObserveQuotedFamilyDeclarations) return null;
        // A stored receipt chooses its proof even when the host now enables
        // only the other capture option. Parse only after finding a receipt.
        var proposed = new Lazy<FamilyIntroduction?>(() => input is { SourceMessageIds.Count: 1, WrittenByWriter: true, RawRelationships.Count: 0,
            RawPreferences.Count: 0, ConfirmedFactIds.Count: 0, ConfirmedPreferenceIds.Count: 0 } &&
            input.RawFacts.SequenceEqual(input.FilteredFacts) &&
            prepared.Facts.Select(f => f.Item).SequenceEqual(input.FilteredFacts)
                ? FamilyIntroduction.Find(input.SourceText, input.FilteredFacts, [], 0,
                    declaration: input.FilteredFacts.Count == 1) : null);
        var replay = await store.ReadFamilyReplayAsync(owner, input.SourceMessageIds, proposed,
            _configuration.ObserveQuotedFamilyDeclarations, input.LocalDeclaration is not null, cancellationToken).ConfigureAwait(false);
        if (replay is null) return null;
        var current = proposed.Value;
        if (current is null || input.RawEntities.Any(e => e.Type != "PERSON" ||
            e.Name != current.Role.Subject && e.Name != current.Role.Object))
            throw new InvalidOperationException("The original family introduction changed.");
        void Found(MemoryItemKind type, string key, string id) =>
            PersistenceOutcomes.RecordSuccess(outcomes, type, key, id, MemoryWriteEffect.AlreadyStored);
        Found(MemoryItemKind.Entity, current.Role.Subject, replay.AnchorId);
        Found(MemoryItemKind.Entity, current.Role.Object, replay.ActorId);
        Found(MemoryItemKind.Fact, FactNames.FactSourceKey(current.Role), replay.RelationId);
        if (current.Action is { } action && replay.ActionId is { } actionId)
            Found(MemoryItemKind.Fact, FactNames.FactSourceKey(action), actionId);
        else if (current.Action is not null || replay.ActionId is not null || !CleanDeclaration(input, prepared, replay))
            throw new InvalidOperationException("The original declaration changed.");
        return new() { EntityCount = 2, FactCount = current.Action is null ? 1 : 2, Outcomes = outcomes };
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
            FindIntroduction(proposal.Text, input.FilteredFacts, input.RawEntities, 0) is not { } current ||
            current.Action is null && !CleanDeclaration(input, prepared) ||
            current.Role != proposal.Role || current.Action != proposal.Action) return input;
        IdentityDecisionWrite[] plans = [.. input.IdentityPlans, .. proposal.Missing];
        if (plans is not [var a, var b] || a.Decision.Observation.Name == b.Decision.Observation.Name ||
            plans.Any(p => !proposal.Accepts(p, owner, root)) ||
            !await store.IsFirstIntroductionAsync(owner, root, proposal, cancellationToken).ConfigureAwait(false)) return input;
        // Keep a receipt at both ends, including any person supplied by the
        // writer. A missing endpoint must invalidate a retry.
        if (current.Action is null)
            plans = plans.Select(p => p with { Decision = p.Decision with
            {
                Diagnostics = [.. p.Decision.Diagnostics.Append(FamilyIntroduction.Receipt)
                    .Append(FamilyIntroduction.DeclarationReceipt).Distinct(StringComparer.Ordinal)]
            } }).ToArray();
        return input with
        {
            IdentityPlans = plans,
            UnresolvedMentions = input.UnresolvedMentions.Where(m => !proposal.Missing.Any(p =>
                PersonMentions.Key(p.Decision.Observation.Name) == PersonMentions.Key(m.Said))).ToArray()
        };
    }

    private static bool CleanDeclaration(ExtractionStageResult input, PreparedEmbeddings prepared,
        FamilyReplay? replay = null) =>
        input is { WrittenByWriter: true, RawRelationships.Count: 0, RawPreferences.Count: 0,
            ConfirmedFactIds.Count: 0, ConfirmedPreferenceIds.Count: 0, IdentityIncludeSharedSources: false } &&
        prepared.Facts is [{ AdditionalClosings.Count: 0 }] &&
        input.RawEntities.All(e => e is { Type: "PERSON", Aliases.Count: 0, Attributes.Count: 0 } &&
            (e.Reference is null || replay is not null && e.Reference is { Implied: true, Offered: false } r &&
                r.EntityId == (e.Name == input.FilteredFacts[0].Subject ? replay.AnchorId : replay.ActorId))) &&
        input.RawEntities.Count == input.RawEntities.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count();
}
