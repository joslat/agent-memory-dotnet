using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services;

namespace AgentMemory.Core.Extraction;

/// <summary>Opt-in planning and atomic persistence; original observations never become target upserts.</summary>
internal sealed partial class IdentityIngestion
{
    private readonly IdentityConfiguration _configuration;
    private readonly IdentityPlanner? _planner;
    private readonly IIdentityDecisionRepository? _repository;
    private readonly IIdentityContextProvider? _hostContext;
    private readonly IdentityContextualAdjudication? _contextual;
    private readonly TimeProvider _clock;
    public bool Enabled => _configuration.Enabled;
    public int MaxMentions => _configuration.MaxMentionsPerIngestion;
    public bool ObserveQuotedRoleHolders => _configuration.ObserveQuotedRoleHolders &&
        _repository is IQuotedPersonStore && _hostContext is null &&
        !_configuration.PolicyFor("PERSON").JoinSoleExactNameCandidate;

    internal bool AcceptsRoleSource(IdentityDecisionKind status) =>
        status == IdentityDecisionKind.New ||
        status == IdentityDecisionKind.Confirmed && _configuration.ObserveRoleHoldersForConfirmedSources;

    public IdentityIngestion(IdentityConfiguration configuration, TimeProvider clock,
        IIdentityCandidateProvider? candidates = null, IIdentityDecisionRepository? repository = null,
        IEmbeddingOrchestrator? embeddings = null, IIdGenerator? ids = null, IIdentityContextProvider? hostContext = null,
        IIdentityAdjudicator? adjudicator = null, IIdentitySourceProvider? sources = null,
        // LINK-FACT-ENDS: read only when DecideStoredFactEnds is on (IdentityIngestion.FactEnds). R9-RECORD: read only for
        // unresolved-mention records, when a writer lists the turn's names (IdentityIngestion.Unresolved).
        Abstractions.Repositories.IEntityRepository? entities = null)
    {
        _configuration = configuration; _clock = clock;
        if (!Enabled) return;
        _entities = configuration.DecideStoredFactEnds ? entities : null;
        _fitting = entities;
        if (candidates is null || repository is not { IsEnabled: true, SupportsAtomicIngestion: true } || embeddings is null || ids is null)
            throw new InvalidOperationException("Evidence-based identity requires its enabled schema, bounded candidates and atomic ingestion storage.");
        _repository = repository;
        _hostContext = hostContext;
        _reader = adjudicator;
        if (adjudicator is not null && configuration.MaxAdjudicationsPerIngestion > 0)
            _contextual = new(adjudicator, configuration, clock, sources);
        _planner = new(candidates, embeddings, ids, clock, configuration);
        if ((configuration.ObserveQuotedFamilyIntroductions || configuration.ObserveQuotedFamilyDeclarations) &&
            repository is IFamilyIntroductionStore &&
            hostContext is null && !configuration.PolicyFor("PERSON").JoinSoleExactNameCandidate)
            _firstMentionPlanner = new(candidates, embeddings, ids, clock, configuration,
                useSemanticCandidates: false, useFuzzyCandidates: false);
    }

    public void AssertOwnsTransactionBoundary()
    {
        if (Enabled && _repository!.HasActiveWriteTransaction)
            throw new NotSupportedException("Evidence-based ingestion must start outside a caller-owned write transaction.");
    }

    internal IdentityAdjudicationBudget CreateAdjudicationBudget() => new(_configuration.MaxAdjudicationsPerIngestion);

    public async Task<IdentityDecisionWrite> PlanAsync(ExtractedEntity mention, ExtractionWindow window,
        MemoryScope? scope, CancellationToken cancellationToken, IdentityAdjudicationBudget? budget = null,
        IReadOnlyList<ExtractedFact>? facts = null, bool firstMention = false, bool revisions = false,
        bool namedCorrection = false, bool relativeClause = false, bool allowContrast = false, bool readerOnly = false)
    {
        if (!Enabled) throw new InvalidOperationException("Evidence-based identity is disabled.");
        cancellationToken.ThrowIfCancellationRequested();
        AssertOwnsTransactionBoundary();
        // ER-REFUSE-TO-ASK: an offered reference is read only when the option is on; otherwise the mention is planned as one
        // without a reference, exactly as before the writer carried it.
        if (mention.Reference is { Offered: true } && !_configuration.OfferRefusedWriterReferences) mention = mention with { Reference = null };
        var owner = SharedScopes.WriteOwner(scope);
        var roots = window.Targets.Select(message => message.MessageId).Distinct(StringComparer.Ordinal).ToArray();
        var fragments = new List<IdentitySourceFragment>();
        var usedBytes = 0;
        var omitted = false;
        foreach (var message in window.Targets.Concat(window.Context).DistinctBy(message => message.MessageId))
        {
            var bytes = Encoding.UTF8.GetByteCount(message.Content ?? "");
            if (fragments.Count >= 32 || bytes > _configuration.MaxContextUtf8Bytes - usedBytes)
            { omitted = true; continue; }
            fragments.Add(new() { SourceId = message.MessageId, Text = message.Content ?? "", OriginIds = [message.MessageId] });
            usedBytes += bytes;
        }
        var now = _clock.GetUtcNow();
        var original = new Entity
        {
            EntityId = "preflight", Name = mention.Name, CanonicalName = mention.Name, Type = mention.Type,
            Subtype = mention.Subtype, Description = mention.Description, Confidence = mention.Confidence,
            Attributes = mention.Attributes, Aliases = mention.Aliases, OwnerId = owner,
            SourceMessageIds = roots, CreatedAtUtc = now
        };
        // Validate and freeze JSON data before the first candidate/embedding await. Host getters cannot run.
        var initial = IdentityDecisionPayload.Capture(new()
        {
            Decision = new()
            {
                DecisionId = "preflight", ObservationKey = "preflight", Observation = original,
                Policy = _configuration.PolicyFor(mention.Type), Status = IdentityDecisionKind.New,
                Context = new() { SourceMessageIds = roots, Sources = fragments }, CreatedAtUtc = now, UpdatedAtUtc = now
            }, IncludeShared = scope?.IncludeShared ?? false
        }, owner);
        if (_hostContext is not null)
        {
            var evidence = await _hostContext.GetContextAsync(IdentityHostContext.FreezeMention(initial.Decision.Observation),
                IdentityPlanner.FreezeContext(initial.Decision.Context),
                owner is null ? SharedScopes.SharedOnly : MemoryScope.For(owner, scope?.IncludeShared ?? false),
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            initial = IdentityHostContext.Apply(initial, evidence, owner);
        }
        original = initial.Decision.Observation;
        var key = ObservationKey(owner, roots, original.Name, original.Type, original.Subtype, original.Description,
            original.Attributes);
        original = original with { EntityId = "identity-observation-" + key };
        mention = mention with { Name = original.Name, Type = original.Type, Subtype = original.Subtype,
            Description = original.Description, Attributes = original.Attributes, Aliases = original.Aliases };
        var planner = firstMention ? _firstMentionPlanner : _planner;
        var plan = await planner!.PlanAsync(mention, initial.Decision.Context, scope, cancellationToken).ConfigureAwait(false);
        // A writer's checked stored-entity reference first: it needs no call; whatever it refuses reaches the adjudicator.
        (mention, plan) = await ResolveReferenceAsync(mention, plan, owner, cancellationToken).ConfigureAwait(false);
        // Check the whole current source, not just the writer's quote. An
        // explicit namesake must stay open across all automated review paths.
        // A confirmed identity backed by a verified key is already settled.
        if (plan.Result.Decision == IdentityDecisionKind.Pending && IdentityPolicy.IntroducesNamesake(mention, plan.Context))
        {
            plan = plan with
            {
                Result = plan.Result with { CanAdjudicate = false },
                Diagnostics = [.. plan.Diagnostics, "writer_reference_ambiguous"]
            };
        }
        else if (relativeClause && CheckRelativeClauses && plan.Result.Decision == IdentityDecisionKind.Pending &&
            mention is { Type: "PERSON", Reference: null, Attributes.Count: 0, Aliases.Count: 0 } &&
            facts is [var embedded] && embedded.Subject == mention.Name)
        {
            // Only the current stored relationship can establish this claim.
            plan = plan with { Result = plan.Result with { CanAdjudicate = false } };
        }
        else if (_configuration.ConfirmPeopleByPreviousRole && _configuration.ConfirmPeopleByPriorFact &&
            plan.Result.Decision == IdentityDecisionKind.Pending && mention.Type == "PERSON" &&
            window.Targets is [{ Role: "user", Content: { } referenceText }] && facts is [var activity] &&
            (PreviousPersonRole.Read(referenceText, mention.Name, activity.Predicate, activity.Object,
                allowResumption: _configuration.ConfirmPeopleByFamilyDeclaration && activity.Subject == mention.Name &&
                    activity.SourceQuoteStart == 0 && activity.SourceQuoteEnd == referenceText.Length &&
                    activity.ReplacesId is null && activity.Replaces is null) is not null ||
             (revisions || namedCorrection) && mention is { Reference: null, Attributes.Count: 0, Aliases.Count: 0 } &&
             activity is { SourceRole: "user", SourceTurn: null or 1, ReplacementIsCorrection: true, ReplacesId: { } prior,
                 Replaces: null, AlsoReplacesIds.Count: 0, ValidFrom: null, ValidUntil: null, OccurredOn: null, SourceQuoteStart: 0 } &&
             activity.Subject == mention.Name && activity.SourceQuoteEnd == referenceText.Length &&
             PreviousPersonRole.ReadCorrection(referenceText, mention.Name, activity.Predicate, activity.Object, prior,
                 allowContrast && revisions) is { } correction &&
             (correction.RepeatedSource is null ? revisions : namedCorrection)))
        {
            // Only the store can establish the antecedent in this conversation.
            plan = plan with { Result = plan.Result with { CanAdjudicate = false } };
        }
        else if (_configuration.DeferUncertainPersonReferences &&
            plan.Result.Decision == IdentityDecisionKind.Pending &&
            (mention.Reference is not null || _contextual is not null && plan.Result.CanAdjudicate &&
                (budget is null || budget.HasRemaining(_configuration.MaxAdjudicationsPerIngestion))) &&
            string.Equals(mention.Type, "PERSON", StringComparison.OrdinalIgnoreCase) &&
            plan.Context.Sources.Any(s => roots.Contains(s.SourceId, StringComparer.Ordinal) &&
                (PersonMentions.UncertainReference(s.Text, mention.Name) &&
                 !(namedCorrection && mention.Reference is { FullName: true, Implied: true } &&
                   window.Targets is [{ Content: { } exactTurn }] && exactTurn == s.Text &&
                   PreviousPersonRole.NamedLead(s.Text) is > 0 and var start &&
                   !PersonMentions.UncertainReference(s.Text[start..], mention.Name)) ||
                 facts is { Count: > 0 } && window.Targets is [{ Role: "user" }] &&
                 (PersonQualifier.ConflictingAction(s.Text, mention.Name, facts) ||
                  facts.Any(f => f.ReplacementIsCorrection && f.ReplacesId is not null && f.Subject == mention.Name) &&
                  PersonMentions.DisputedCorrection(s.Text, mention.Name)))))
        {
            // A writer can add a person without naming a stored candidate.
            // Contextual adjudication must respect the same uncertain source
            // on that path as on an explicit or implied reference.
            plan = plan with
            {
                Result = plan.Result with { CanAdjudicate = false },
                Diagnostics = [.. plan.Diagnostics, "writer_reference_uncertain_source"]
            };
        }
        else if (_configuration.DeferBarePersonActions && _contextual is not null && !firstMention &&
            _hostContext is null && owner is not null && scope?.IncludeShared != true &&
            plan.Result is { Decision: IdentityDecisionKind.Pending, CanAdjudicate: true } &&
            mention is { Type: "PERSON", Reference: null, Attributes.Count: 0, Aliases.Count: 0 } &&
            window.Targets is [{ Role: "user", Content: { } statement }] && facts is [var detail] &&
            PersonQualifier.BareAction(statement, mention.Name, detail))
        {
            // A candidate's history explains that person. The new statement
            // supplies no distinguishing evidence about which person acted.
            plan = plan with
            {
                Result = plan.Result with { CanAdjudicate = false },
                Diagnostics = [.. plan.Diagnostics, "person_action_needs_context"]
            };
        }
        // LINK-SLICE: a gated candidate is never confirmed on the writer's word; the reader decides it (IdentityIngestion.Gated).
        else if (mention.Reference is { Gated: true })
        {
            budget ??= CreateAdjudicationBudget();
            plan = await ReadGatedAsync(mention, plan, window, owner, budget, cancellationToken, readerOnly).ConfigureAwait(false);
        }
        else plan = IdentityWriterReference.Apply(mention, plan, _configuration.PolicyFor(mention.Type),
            _configuration.DeferUncertainPersonReferences);
        // ER-BIND-REMENTIONS: a reference the writer implied (a fact naming a stored entity by its stored name) is kept only
        // as a confirmation; the extraction stage drops it otherwise, so it never reaches the adjudicator.
        var implied = mention.Reference is { Implied: true };
        if (implied) plan = plan with { Diagnostics = [.. plan.Diagnostics, "writer_reference_implied"] };
        // ER-FULL-NAME: an implied reference from a shown person's full name said in the turn, counted under its own code.
        if (implied && mention.Reference is { FullName: true })
            plan = plan with { Diagnostics = [.. plan.Diagnostics, "writer_reference_full_name"] };
        // LINK-FACT-ENDS: a fact end the store looked up (not the writer's reference), counted under its own code.
        if (implied && mention.Reference is { FactEnd: true })
            plan = plan with { Diagnostics = [.. plan.Diagnostics, "identity_fact_end"] };
        if (_contextual is not null && !implied && !firstMention)
            plan = await _contextual.ApplyAsync(mention, plan, budget ?? CreateAdjudicationBudget(), cancellationToken,
                owner, scope?.IncludeShared ?? false).ConfigureAwait(false);
        // ER-REFUSE-TO-ASK, the harm check of 30 Nov: a join into the entity the writer offered can carry another review reason
        // (the turn's context nominated it too), so the reason code alone undercounts what the offer joined. Said here.
        if (plan.Result is { Decision: IdentityDecisionKind.Confirmed, ConfirmedEntityId: { } target } &&
            plan.Candidates.Any(candidate => candidate.Signals.WriterOffered && candidate.Entity.EntityId == target))
            plan = plan with { Diagnostics = [.. plan.Diagnostics, "writer_offered_joined"] };
        return IdentityDecisionPayload.Capture(initial with
        {
            Decision = initial.Decision with
            {
                DecisionId = "identity-decision-" + key, ObservationKey = key, Observation = original,
                // The context actually offered: current-turn roots plus any hydrated candidate sources (ILC-09).
                Context = plan.Context,
                Status = plan.Result.Decision, ConfirmedEntityId = plan.Result.ConfirmedEntityId,
                PendingEntityIds = plan.Result.PendingEntityIds,
                ContextualEvidence = plan.ContextualEvidence is { } contextual ? new()
                {
                    Verdict = contextual.Verdict switch
                    {
                        IdentityContextualVerdict.Same => IdentityAdjudicationVerdict.Same,
                        IdentityContextualVerdict.Different => IdentityAdjudicationVerdict.Different,
                        _ => IdentityAdjudicationVerdict.Uncertain
                    },
                    CandidateId = contextual.CandidateId,
                    Citations = contextual.Evidence.Select(quote => new IdentityAdjudicationCitation
                        { SourceId = quote.SourceId, Quote = quote.Quote }).ToArray()
                } : null,
                Diagnostics = omitted ? [.. plan.Diagnostics, "identity_sources_omitted_budget"] : plan.Diagnostics
            }, ExpectedCandidates = plan.Candidates
        }, owner);
    }

    private const string ObservationPrefix = "identity-observation-";
    private const string DecisionPrefix = "identity-decision-";

    /// <summary>
    /// Every observation is stored as an entity, so a writer can be shown one that a decision already confirmed into
    /// another identity; such an observation is no candidate itself. Its reference is resolved through that decision,
    /// read in the decision owner's scope: one bounded read, only for an unmatched reference on a decision still open.
    /// </summary>
    private async Task<(ExtractedEntity Mention, IdentityResolutionPlan Plan)> ResolveReferenceAsync(ExtractedEntity mention,
        IdentityResolutionPlan plan, string? owner, CancellationToken cancellationToken)
    {
        // ER-REFUSE-TO-ASK: an offered reference confirms nothing, and the backend resolved its entity for the planner; no read.
        if (mention.Reference is not { Offered: false } reference || plan.Result.Decision != IdentityDecisionKind.Pending ||
            !reference.EntityId.StartsWith(ObservationPrefix, StringComparison.Ordinal) ||
            plan.Candidates.Any(candidate => candidate.Entity.EntityId == reference.EntityId)) return (mention, plan);
        var decision = await _repository!.GetAsync(DecisionPrefix + reference.EntityId[ObservationPrefix.Length..], owner, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (decision is not { Status: IdentityDecisionKind.Confirmed, ConfirmedEntityId: { } target } ||
            !string.Equals(decision.Observation.EntityId, reference.EntityId, StringComparison.Ordinal)) return (mention, plan);
        return (mention with { Reference = reference with { EntityId = target } },
            plan with { Diagnostics = [.. plan.Diagnostics, "writer_reference_resolved"] });
    }

    // The full-name scan supplies a plain PERSON observation rooted in
    // this user message. Recover its original decision even for receipts
    // written before a later reference could be checked independently.
    internal static string FullNameDecisionId(string owner, string root, string name) =>
        "identity-decision-" + ObservationKey(owner, [root], name, "PERSON", null, null, []);

    private static string ObservationKey(string? owner, IEnumerable<string> roots, string name, string type,
        string? subtype, string? description, IEnumerable<KeyValuePair<string, object>> attributes) =>
        Convert.ToHexString(SHA256.HashData(IdentityDecisionPayload.Serialize(new
        {
            owner, roots = roots.Order(StringComparer.Ordinal).ToArray(), Name = name, Type = type,
            Subtype = subtype, Description = description,
            attributes = attributes.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new { pair.Key, Value = CanonicalHashValue(pair.Value) }).ToArray()
        }))).ToLowerInvariant();

    // Input is already frozen/validated bounded JSON. Only object ordering is normalized for the key;
    // arrays, strings, numbers and the stored original observation retain their exact data.
    private static object? CanonicalHashValue(object? value)
    {
        if (value is not JsonElement element) return value;
        return element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal)
                .ToDictionary(property => property.Name, property => CanonicalHashValue(property.Value), StringComparer.Ordinal),
            JsonValueKind.Array => element.EnumerateArray().Select(item => CanonicalHashValue(item)).ToArray(),
            _ => element.Clone()
        };
    }

    internal static IdentityDecisionWrite WithOccurrence(IdentityDecisionWrite plan, int occurrence)
    {
        if (occurrence < 1) throw new ArgumentOutOfRangeException(nameof(occurrence));
        var key = plan.Decision.ObservationKey + ":" + occurrence.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return plan with { Decision = plan.Decision with
        {
            ObservationKey = key, DecisionId = "identity-decision-" + key,
            Observation = plan.Decision.Observation with { EntityId = "identity-observation-" + key },
            Diagnostics = [.. plan.Decision.Diagnostics, "identity_ambiguous_repeated_mention"]
        } };
    }

    public Task<T> ExecuteAsync<T>(string? ownerId, bool includeShared, IReadOnlyList<string> sourceMessageIds,
        Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken) =>
        _repository!.ExecuteScopedAsync(ownerId, includeShared, sourceMessageIds, work, cancellationToken);

    // Keep an optional, first-mention observation outside the ordinary write
    // until the store sees the same user assertion and no name collision.
    private async Task<ExtractionStageResult> AdmitHolderAsync(ExtractionStageResult extraction,
        string? ownerId, CancellationToken cancellationToken = default)
    {
        if (!ObserveQuotedRoleHolders || _repository is not IQuotedPersonStore store || ownerId is null ||
            extraction.QuotedHolder is not { } proposal || extraction.IdentityPlans is not [var origin] ||
            !AcceptsRoleSource(origin.Decision.Status) ||
            extraction.SourceMessageIds is not [var root] ||
            extraction.FilteredFacts.Count is < 2 or > QuotedRoleHolder.MaxFacts) return extraction;
        var source = proposal.Decision.Context.Sources.SingleOrDefault(item => item.SourceId == root);
        var holder = proposal.Decision.Observation.Name;
        if (source is null || !await store.CanObserveAsync(ownerId, root, source.Text, origin.Decision.Observation.Name,
                holder, origin.Decision.ConfirmedEntityId, cancellationToken).ConfigureAwait(false)) return extraction;
        return extraction with
        {
            IdentityPlans = [origin, proposal],
            UnresolvedMentions = extraction.UnresolvedMentions.Where(item =>
                PersonMentions.Key(item.Said) != PersonMentions.Key(holder)).ToArray()
        };
    }

    public async Task<(ExtractionStageResult Extraction, EntityPersistenceResult Entities, RepeatedRole? Repeat,
        RecordedRole? Recorded, bool QualifiedRevision, bool SkipActivity)> PersistObservationsAsync(
        ExtractionStageResult extraction, PreparedEmbeddings prepared, string? ownerId, MemoryTrustLevel trust,
        List<IngestionItemOutcome> outcomes, bool revisions, bool explicitCorrections, CancellationToken cancellationToken)
    {
        bool allowRevision = revisions && prepared.Facts is [{ AdditionalClosings.Count: 0 }];
        bool allowAgreement = _configuration.PreservePriorFactOnAgreement && _configuration.DeferUncertainPersonReferences &&
            prepared.Facts is [{ AdditionalClosings.Count: 0 }];
        var beforeIntroduction = extraction;
        if (extraction.FamilyIntroduction is not null)
            extraction = await AdmitIntroductionAsync(extraction, prepared, ownerId, cancellationToken).ConfigureAwait(false);
        bool introduced = !ReferenceEquals(beforeIntroduction, extraction);
        if (extraction.LocalDeclaration is not null && (!introduced || extraction.FamilyIntroduction is not { Action: null }))
            throw new InvalidOperationException("The local declaration requires two fresh identities.");
        var checkHolder = extraction.QuotedHolder is not null && prepared.Facts.Count == extraction.FilteredFacts.Count &&
            prepared.Facts.Select(f => f.Item).SequenceEqual(extraction.FilteredFacts);
        if (checkHolder && extraction.IdentityPlans is [{ Decision.Status: IdentityDecisionKind.New }])
            extraction = await AdmitHolderAsync(extraction, ownerId, cancellationToken).ConfigureAwait(false);
        if (extraction.DistinctPerson is not null)
            extraction = await AdmitDistinctPersonAsync(extraction, prepared.Facts, ownerId, cancellationToken).ConfigureAwait(false);

        var repeat = _configuration.ConfirmPeopleByPriorFact && _configuration.PreserveRepeatedRoles &&
            _hostContext is null && _repository is IRepeatedRoleStore && ownerId is not null
            ? RepeatedRole.Find(extraction, prepared, ownerId, _configuration.MaxContextUtf8Bytes) : null;
        RecordedRole? recorded = null;
        var protectedActor = await ProtectedActivityActorAsync(extraction, prepared, ownerId, cancellationToken)
            .ConfigureAwait(false);
        string? preservedDecisionId = null;
        var saved = new List<(IdentityDecision Decision, Entity Entity)>();
        async Task SaveAsync(IdentityDecisionWrite plan, PersonQualifier? paired = null)
        {
            var observation = prepared.Entities.GetValueOrDefault(plan.Decision.Observation.EntityId) ?? plan.Decision.Observation;
            observation = observation with { Metadata = observation.Metadata.WithTrustLevel(
                PersistenceMetadata.MaxTrustLevel(observation.Metadata.GetTrustLevel(), trust)) };
            var request = plan with { Decision = plan.Decision with { Observation = observation } };
            bool preserve = protectedActor == plan.Decision.DecisionId;
            if (preserve)
                request = request with { Decision = request.Decision with
                {
                    Diagnostics = [.. request.Decision.Diagnostics, PreservedActivity]
                } };
            IdentityDecision decision;
            if (paired?.Reassertion is not null && _repository is IRepeatedRoleStore repeats && ownerId is not null)
                (decision, recorded) = await repeats.SaveRepeatedRoleAsync(request, paired, ownerId, cancellationToken)
                    .ConfigureAwait(false);
            else if (_configuration.ConfirmPeopleByPriorFact && _hostContext is null &&
                _repository is IQualifiedPersonStore store && ownerId is not null &&
                prepared.Facts is [var detail] && extraction.FilteredFacts is [var fact] && fact == detail.Item &&
                (paired ?? PersonQualifier.Find(extraction, request, ownerId, _configuration.MaxContextUtf8Bytes,
                    allowRevision, allowAgreement, _configuration.ConfirmPeopleByPreviousRole, CheckDeclarations,
                    allowContrast: explicitCorrections)) is { } cue)
            {
                // A reference to the preceding turn supplies only the actor.
                // Resolve the missing endpoint from the live declaration in
                // the store. A correction still needs independent evidence.
                if (cue.Previous is not null && CheckDeclarations &&
                    SingleWriterOperation(extraction, prepared) is { SourceRole: "user", SourceTurn: null or 1,
                        Replaces: null, AlsoReplacesIds.Count: 0 } operation &&
                    (cue.Previous.Prior is { } withdrawal
                        ? allowRevision && operation.ReplacementIsCorrection && operation.ReplacesId == withdrawal.FactId
                        : operation.ReplacesId is null && !operation.ReplacementIsCorrection) &&
                    (cue.Previous.Prior is not { UsesEarlierRole: true } || explicitCorrections) &&
                    PersonQualifier.CurrentStatement(request.Decision.Context)?.Text == extraction.SourceText)
                    cue = cue with { AllowFamilyDeclaration = true };
                if (preserve && paired is not null && cue is { AllowFamilyDeclaration: true, Revision: null,
                    Previous: null, AgreementTarget: null, ByRole: { Reciprocal: false, Previous: false } })
                    cue = cue with { SkipActivityWrite = true };
                decision = await store.SaveQualifiedPersonAsync(request, cue, ownerId, cancellationToken).ConfigureAwait(false);
            }
            else decision = await _repository!.SaveAsync(request, ownerId, cancellationToken).ConfigureAwait(false);
            // Replaying the same observation must not resurrect the activity
            // after its original fact was deleted or moved into history.
            if (preserve && !decision.Diagnostics.Contains(PreservedActivity))
                throw new InvalidOperationException("The existing observation has no receipt for the skipped activity.");
            if (decision.Diagnostics.Contains(PreservedActivity))
            {
                if (SingleWriterOperation(extraction, prepared) is not { Replaces: null, ReplacesId: null,
                        ReplacementIsCorrection: false, AlsoReplacesIds.Count: 0 } repeated ||
                    repeated.Subject != decision.Observation.Name ||
                    PersonQualifier.CurrentStatement(decision.Context)?.Text != extraction.SourceText)
                    throw new InvalidOperationException("The preserved activity requires its original statement.");
                preservedDecisionId = decision.DecisionId;
            }
            var entity = decision.Observation with { EntityId = decision.ConfirmedEntityId ?? decision.Observation.EntityId };
            saved.Add((decision, entity));
            PersistenceOutcomes.RecordSuccess(outcomes, MemoryItemKind.Entity, decision.Observation.Name, entity.EntityId,
                decision.Status == IdentityDecisionKind.Confirmed ? MemoryWriteEffect.AlreadyStored : MemoryWriteEffect.Unreported);
        }
        if (repeat is not null)
        {
            await SaveAsync(repeat.Source).ConfigureAwait(false);
            var source = saved[0].Decision;
            await SaveAsync(repeat.Actor, source is { Status: IdentityDecisionKind.Confirmed, Version: 1, LatestReview: null } &&
                source.ConfirmedEntityId == repeat.Cue.RequiredSourceId ? repeat.Cue : null).ConfigureAwait(false);
        }
        else if (_configuration.ConfirmPeopleByPriorFact && _hostContext is null && ownerId is not null &&
            _repository is IQualifiedPersonStore && prepared.Facts is [var preparedAction] &&
            extraction.FilteredFacts is [var selected] && selected == preparedAction.Item &&
            PersonQualifier.WithImpliedSource(extraction, ownerId, _configuration.MaxContextUtf8Bytes,
                allowRevision: allowRevision, allowAgreement: allowAgreement,
                allowCitedActor: explicitCorrections && allowRevision && CheckDeclarations &&
                    _configuration.DeferUncertainPersonReferences && extraction.IdentityRelationships.Count == 0 &&
                    prepared.Preferences.Count == 0 && SingleWriterOperation(extraction, prepared) is
                        { SourceRole: "user", SourceTurn: null or 1, Replaces: null, AlsoReplacesIds.Count: 0 },
                allowRelativeClause: extraction.RelativeClause && CheckRelativeClauses &&
                    SingleWriterOperation(extraction, prepared) is not null &&
                    extraction.IdentityRelationships.Count == 0 && prepared.Preferences.Count == 0,
                allowAddition: explicitCorrections && allowRevision && SingleWriterOperation(extraction, prepared) is
                    { ReplacementIsCorrection: true, ReplacesId: not null },
                allowReciprocal: _configuration.ConfirmPeopleByReciprocalRole &&
                    preparedAction.AdditionalClosings.Count == 0,
                allowResumption: CheckDeclarations && _configuration.ConfirmPeopleByPreviousRole &&
                    (selected.ReplacesId is null || allowRevision && extraction.NamedRoleCorrection) &&
                    selected.Replaces is null && preparedAction.AdditionalClosings.Count == 0)
                is { } pair)
        {
            // A proposed source may be downgraded during the write. Only its
            // committed identity can be checked against the prior relationship.
            await SaveAsync(pair.Source).ConfigureAwait(false);
            var source = saved[0].Decision;
            var cue = _configuration.ConfirmPeopleByFamilyDeclaration &&
                source is { Version: 1, LatestReview: null } &&
                pair.Cue is { AgreementTarget: null, ByRole: { Reciprocal: false, Previous: false } }
                    ? pair.Cue with { AllowFamilyDeclaration = true } : pair.Cue;
            await SaveAsync(pair.Actor, source.Status == IdentityDecisionKind.Confirmed &&
                source.ConfirmedEntityId == pair.Cue.RequiredSourceId &&
                (pair.Cue.AgreementTarget is null && pair.Cue.ByRole?.Reciprocal != true &&
                    pair.Cue.ByRole?.ClauseEnd is not > 0 && pair.Cue.Previous is null ||
                    source is { Version: 1, LatestReview: null }) ? cue : null).ConfigureAwait(false);
        }
        else
        {
            foreach (var plan in extraction.IdentityPlans.DistinctBy(plan => plan.Decision.ObservationKey))
                await SaveAsync(plan).ConfigureAwait(false);
            if (introduced && (saved.Count != 2 || saved.Any(item => item.Decision.Status != IdentityDecisionKind.New)))
                throw new InvalidOperationException("The identities changed during the quoted introduction.");
        }

        // Changing the writer output can change an observation's key or
        // bypass qualification entirely. Check the message before its
        // existing activity can be upserted by the ordinary path.
        if (_configuration.PreserveRepeatedRoles && _configuration.ConfirmPeopleByPriorFact &&
            ownerId is not null && _repository is IRepeatedRoleStore store && recorded?.ReplayedActivityId is null &&
            extraction.SourceMessageIds.Count != 0 && prepared.Facts.Count != 0)
        {
            var collision = recorded is null && _hostContext is null
                ? RepeatedRole.Collision(extraction, prepared, saved, ownerId) : null;
            var competing = await store.CheckRoleReplayAsync(ownerId, extraction.SourceMessageIds,
                recorded is null ? repeat?.Role : null, collision, preservedDecisionId, cancellationToken).ConfigureAwait(false);
            recorded ??= competing;
        }
        if (protectedActor is not null && preservedDecisionId is null)
            throw new InvalidOperationException("The original activity cannot be overwritten without a confirmed source.");

        // A planned confirmation can be downgraded during the write. Use the
        // committed decision inside this transaction before adding its new holder.
        if (checkHolder && extraction.IdentityPlans is [{ Decision.ConfirmedEntityId: { } expected }] &&
            saved is [{ Decision.Status: IdentityDecisionKind.Confirmed } actual] && actual.Decision.ConfirmedEntityId == expected)
        {
            extraction = await AdmitHolderAsync(extraction, ownerId, cancellationToken).ConfigureAwait(false);
            if (extraction.IdentityPlans is [_, var holder])
                await SaveAsync(holder).ConfigureAwait(false);
        }
        // A bare surface cannot disambiguate homonyms, even if a dictionary could choose one by order.
        var map = new Dictionary<string, Entity>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in saved.GroupBy(item => MemoryTripleCanonicalizer.CanonicalValue(item.Decision.Observation.Name), StringComparer.Ordinal))
            if (group.Count() == 1) map.Add(group.Single().Decision.Observation.Name, group.Single().Entity);
        return (extraction, new() { ByName = map, Count = saved.Select(item => item.Entity.EntityId).Distinct(StringComparer.Ordinal).Count() },
            repeat, recorded, allowRevision && saved.Any(s => s.Decision.Diagnostics.Contains(WriterRevision.Receipt)),
            preservedDecisionId is not null);
    }

    internal const string PreservedActivity = "person_activity_citation_preserved";
    internal const string QualifiedByRelativeClause = "person_qualified_by_relative_clause";
    internal bool CheckRelativeClauses => _configuration.ConfirmPeopleByPriorFact &&
        _configuration.ConfirmPeopleByRelativeClause && _hostContext is null &&
        _repository is IWriterRevisionStore and IQualifiedPersonStore;

    // A natural-key merge changes the source even when the new observation
    // stays pending. A plain repetition cannot replace the earlier evidence
    // of two independent actions. This check grants no identity authority.
    private async Task<string?> ProtectedActivityActorAsync(ExtractionStageResult input, PreparedEmbeddings prepared,
        string? ownerId, CancellationToken cancellationToken = default)
    {
        // Embedded activities must create a new fact or roll back the
        // complete write, even if the supporting role has just expired.
        if (input.RelativeClause || !_configuration.PreserveRepeatedRoles || !_configuration.ConfirmPeopleByPriorFact ||
            _hostContext is not null || _repository is not IRepeatedRoleStore store ||
            string.IsNullOrWhiteSpace(ownerId) || input.SourceText is not { Length: > 0 and <= 2048 } text ||
            input.SourceMessageIds is not [var root] || string.IsNullOrWhiteSpace(root) ||
            input.IdentityRelationships.Count != 0 || prepared.Preferences.Count != 0 ||
            SingleWriterOperation(input, prepared) is not
                { SourceRole: "user", SourceTurn: null or 1, SourceQuoteStart: 0, ReplacementIsCorrection: false,
                  Replaces: null, ReplacesId: null, AlsoReplacesIds.Count: 0,
                  ValidFrom: null, ValidUntil: null, OccurredOn: null } item ||
            item.SourceQuoteEnd != text.Length || PersonQualifier.IncludesModifier(item.Object) ||
            !PersonQualifier.FullName(item.Subject) || !PersonQualifier.Action(item.Predicate, item.Object) ||
            input.IdentityPlans.Where(p => p.Decision.Observation.Name == item.Subject).ToArray() is not [var actor] ||
            actor.IncludeShared || actor.Decision.Observation is not { Type: "PERSON", SourceMessageIds: [var source] } ||
            source != root || actor.Decision.Observation.OwnerId != ownerId ||
            PersonQualifier.CurrentStatement(actor.Decision.Context)?.Text != text) return null;
        // The fact merge key contains the spelling, not the resolved person.
        // Even an unambiguous assertion about a different person can collide
        // with an older citation while this observation is still pending.
        bool uncertain = _configuration.DeferUncertainPersonReferences &&
            (actor.Decision.Status == IdentityDecisionKind.Pending || PersonMentions.UncertainReference(text, item.Subject));
        if (!uncertain && (PersonQualifier.NamedRole(text, item.Subject, item.Predicate, item.Object) is not { } role ||
            text[role.SubjectEnd..] != $" {item.Predicate} {item.Object}.")) return null;
        return await store.HasBoundActivityAsync(ownerId, root, item, cancellationToken).ConfigureAwait(false)
            ? actor.Decision.DecisionId : null;
    }

    public async Task<IdentityDecision?> BindFactsAsync(IReadOnlyList<IdentityDecisionWrite> plans, FactPersistenceResult persisted,
        string? ownerId, string? correctionId, CancellationToken cancellationToken = default)
    {
        IdentityDecision? subject = null;
        foreach (var group in plans.DistinctBy(plan => plan.Decision.ObservationKey)
            .GroupBy(plan => MemoryTripleCanonicalizer.CanonicalValue(plan.Decision.Observation.Name), StringComparer.Ordinal))
        {
            if (group.Count() != 1) continue;
            var plan = group.Single(); var bindings = new List<IdentityFactBinding>();
            foreach (var fact in persisted.WrittenFacts.DistinctBy(fact => fact.FactId))
            {
                if (!fact.SourceMessageIds.Intersect(plan.Decision.Context.SourceMessageIds, StringComparer.Ordinal).Any()) continue;
                if (MemoryTripleCanonicalizer.CanonicalValue(fact.Subject) == group.Key)
                    bindings.Add(new() { FactId = fact.FactId, Role = IdentityFactRole.Subject });
                if (MemoryTripleCanonicalizer.CanonicalValue(fact.Object) == group.Key)
                    bindings.Add(new() { FactId = fact.FactId, Role = IdentityFactRole.Object });
            }
            if (bindings.Count > 0)
            {
                var bound = await _repository!.SaveAsync(plan with { Bindings = bindings }, ownerId, cancellationToken)
                    .ConfigureAwait(false);
                // The plan can be confirmed or downgraded during the write.
                // Only the stored subject of this correction can affect judging.
                if (correctionId is not null && bound?.DecisionId == plan.Decision.DecisionId &&
                    bindings.Any(b => b.FactId == correctionId && b.Role == IdentityFactRole.Subject))
                    subject = bound;
            }
        }
        // AREAS-P1-FILE: after the bindings, each fact filed under the turn's decision whose name it says; for the store only,
        // read by nothing the writer, the reader or recall asks today. Off by default.
        if (_configuration.FileFactsByNameWord && _repository is not null)
        {
            IReadOnlyList<IdentityNameFiling> filings;
            try
            {
                filings = NameFilings.Of(plans, persisted.WrittenFacts);
            }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                // A store-only extra never fails the turn's write (BoundedParse records the same failure class): this turn
                // files nothing, and everything else it writes stands.
                filings = [];
            }
            if (filings.Count > 0)
                await _repository.SaveNameFilingsAsync(filings, ownerId, cancellationToken).ConfigureAwait(false);
        }
        return subject;
    }
}
