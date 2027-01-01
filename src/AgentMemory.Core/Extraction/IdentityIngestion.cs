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
    private readonly IIdentityTraceSink? _trace;
    public bool Enabled => _configuration.Enabled;
    internal bool Traces => _trace is not null;
    public int MaxMentions => _configuration.MaxMentionsPerIngestion;
    public IdentityIngestion(IdentityConfiguration configuration, TimeProvider clock,
        IIdentityCandidateProvider? candidates = null, IIdentityDecisionRepository? repository = null,
        IEmbeddingOrchestrator? embeddings = null, IIdGenerator? ids = null, IIdentityContextProvider? hostContext = null,
        IIdentityAdjudicator? adjudicator = null, IIdentitySourceProvider? sources = null,
        // LINK-FACT-ENDS: read only when DecideStoredFactEnds is on (IdentityIngestion.FactEnds). R9-RECORD: read only for
        // unresolved-mention records, when a writer lists the turn's names (IdentityIngestion.Unresolved).
        Abstractions.Repositories.IEntityRepository? entities = null,
        // TRACE-2a: opt-in write-time identity trace; null leaves every path exactly as it was.
        IIdentityTraceSink? trace = null,
        // B-STORE-1 (IdentityResolutionOptions.Proof, opt-in): where the said form of each person mention is kept.
        IIdentityMentionStore? mentions = null,
        // B-IDENT-1 (IdentityResolutionOptions.Proof, opt-in): where the record of each decision (class, basis, decider, candidates) is kept.
        IIdentityProofStore? proofs = null)
    {
        _configuration = configuration; _clock = clock; _trace = trace;
        if (!Enabled) return;
        _entities = configuration.DecideStoredFactEnds || configuration.BindStoredFactEnds ? entities : null;
        _fitting = entities;
        if (candidates is null || repository is not { IsEnabled: true, SupportsAtomicIngestion: true } || embeddings is null || ids is null)
            throw new InvalidOperationException("Evidence-based identity requires its enabled schema, bounded candidates and atomic ingestion storage.");
        _repository = repository;
        if (configuration.Proof.Enabled)
            _mentions = mentions is { IsEnabled: true }
                ? mentions
                : throw new InvalidOperationException("IdentityProof.Enabled requires a store that keeps identity mentions (the identity-evidence extension).");
        // The decision record is written beside the said form: without a store for it the switch is still on and only the mentions are kept.
        _proofs = configuration.Proof.Enabled && proofs is { IsEnabled: true } ? proofs : null;
        _hostContext = hostContext;
        _reader = adjudicator;
        if (adjudicator is not null && configuration.MaxAdjudicationsPerIngestion > 0)
            _contextual = new(adjudicator, configuration, clock, sources);
        _planner = new(candidates, embeddings, ids, clock, configuration);
    }

    public void AssertOwnsTransactionBoundary()
    {
        if (Enabled && _repository!.HasActiveWriteTransaction)
            throw new NotSupportedException("Evidence-based ingestion must start outside a caller-owned write transaction.");
    }

    internal IdentityAdjudicationBudget CreateAdjudicationBudget() => new(_configuration.MaxAdjudicationsPerIngestion);

    /// <summary>The decision store a writer's named close reads facts' subject identities from (none when off).</summary>
    internal IIdentityDecisionRepository? Decisions => _configuration.Enabled ? _repository : null;

    /// <summary>The policy an entity type's verified keys are compared under.</summary>
    internal EntityIdentityPolicy PolicyFor(string type) => _configuration.PolicyFor(type);

    /// <summary>Whether any type names identity properties; without them no two host keys can conflict.</summary>
    internal bool HasIdentityProperties => _configuration.HasIdentityProperties;

    public async Task<IdentityDecisionWrite> PlanAsync(ExtractedEntity mention, ExtractionWindow window,
        MemoryScope? scope, CancellationToken cancellationToken, IdentityAdjudicationBudget? budget = null,
        bool readerOnly = false)
    {
        if (!Enabled) throw new InvalidOperationException("Evidence-based identity is disabled.");
        cancellationToken.ThrowIfCancellationRequested();
        AssertOwnsTransactionBoundary();
        var traceStart = _trace is null ? 0 : IdentityTrace.Start();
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
        var plan = await _planner!.PlanAsync(mention, initial.Decision.Context, scope, cancellationToken).ConfigureAwait(false);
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
        // LINK-SLICE: a gated candidate is never confirmed on the writer's word; the reader decides it (IdentityIngestion.Gated).
        else if (mention.Reference is { Gated: true })
        {
            budget ??= CreateAdjudicationBudget();
            plan = await ReadGatedAsync(mention, plan, window, owner, budget, cancellationToken, readerOnly).ConfigureAwait(false);
        }
        else plan = IdentityWriterReference.Apply(mention, plan, _configuration.PolicyFor(mention.Type));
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
        // FACT-END-BIND: a fact end bound by its stored name with no reader, counted under its own code as well.
        if (implied && mention.Reference is { FactEnd: true, Gated: false })
            plan = plan with { Diagnostics = [.. plan.Diagnostics, "identity_fact_end_bound"] };
        if (_contextual is not null && !implied)
            plan = await _contextual.ApplyAsync(mention, plan, budget ?? CreateAdjudicationBudget(), cancellationToken,
                owner, scope?.IncludeShared ?? false).ConfigureAwait(false);
        // ER-REFUSE-TO-ASK, the harm check of 30 Nov: a join into the entity the writer offered can carry another review reason
        // (the turn's context nominated it too), so the reason code alone undercounts what the offer joined. Said here.
        if (plan.Result is { Decision: IdentityDecisionKind.Confirmed, ConfirmedEntityId: { } target } &&
            plan.Candidates.Any(candidate => candidate.Signals.WriterOffered && candidate.Entity.EntityId == target))
            plan = plan with { Diagnostics = [.. plan.Diagnostics, "writer_offered_joined"] };
        var write = IdentityDecisionPayload.Capture(initial with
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
        // TRACE-2a (Identify): the final decision of this mention, with the candidates it was weighed against and every code.
        if (_trace is not null) TraceIdentify(write, owner, roots, mention, readerOnly, traceStart);
        return write;
    }

    private static string BoundEntityId(IdentityDecisionWrite plan) => plan.Decision.ConfirmedEntityId ?? plan.Decision.Observation.EntityId;

    private void TraceFile(IdentityDecisionWrite plan, string? owner, string decision, IReadOnlyList<string> codes,
        IReadOnlyList<string> factIds, IReadOnlyList<string> entityIds) =>
        IdentityTrace.Emit(_trace, new IdentityTraceRecord
        {
            Stage = IdentityTraceStage.File, Component = "IdentityIngestion.BindFactsAsync", OwnerId = owner,
            SourceId = plan.Decision.Context.SourceMessageIds.FirstOrDefault(), MentionKey = plan.Decision.ObservationKey,
            Decision = decision, ReasonCodes = codes, ChosenEntityId = plan.Decision.ConfirmedEntityId,
            InputIds = factIds, OutputIds = entityIds, TimestampUtc = _clock.GetUtcNow(),
        });

    /// <summary>File step: one keyed-close check of <see cref="KeyedClosingGuard"/>; ids, a code and the time only.</summary>
    internal void TraceKeyedClose(string? owner, string decision, string code, IReadOnlyList<string> factIds,
        IReadOnlyList<string> entityIds, long start) =>
        IdentityTrace.Emit(_trace, new IdentityTraceRecord
        {
            Stage = IdentityTraceStage.File, Component = "KeyedClosingGuard", OwnerId = owner, Decision = decision,
            ReasonCodes = [code], InputIds = factIds, OutputIds = entityIds,
            ElapsedMs = IdentityTrace.ElapsedMs(start), TimestampUtc = _clock.GetUtcNow(),
        });

    /// <summary>
    /// File step: the premise of one fact close (<see cref="ExtractionOptions.ClosurePremises"/>). The decision is the kind the premise was
    /// stored with (<c>hard</c>, <c>reopenable</c>, or <c>held</c> for a close <see cref="ExtractionOptions.ClassAwareClose"/> held),
    /// <c>unknown</c> when the two subjects' identity could not be told apart or the premise could not be written. Ids and codes only.
    /// </summary>
    internal void TraceClosingPremise(string? owner, string closedFactId, string closingFactId, string source, ClosurePremiseOutcome outcome)
    {
        if (_trace is null) return;
        var codes = new List<string>(5);
        if (outcome.SameIdentity == "same") codes.Add("same_identity");
        else if (outcome.SameIdentity == "different") codes.Add("different_identity");
        if (outcome.ClosedClass is not null) codes.Add("closed_class:" + outcome.ClosedClass);
        if (outcome.ClosingClass is not null) codes.Add("closing_class:" + outcome.ClosingClass);
        codes.Add("source:" + source);
        if (outcome.Failed) codes.Add("premise_failed");
        IdentityTrace.Emit(_trace, new IdentityTraceRecord
        {
            Stage = IdentityTraceStage.File, Component = "ClosingPremiseGuard", OwnerId = owner,
            Decision = outcome.Failed || outcome.SameIdentity is null or "unknown" ? "unknown" : outcome.Kind ?? "unknown",
            ReasonCodes = codes, InputIds = [closedFactId, closingFactId], TimestampUtc = _clock.GetUtcNow(),
        });
    }

    /// <summary>Identify step: a reference the writer implied that the identity checks refused: no decision is kept for it.</summary>
    internal void TraceRefusedReference(IdentityDecisionWrite plan, string? owner, IReadOnlyList<string> sourceIds, string code) =>
        IdentityTrace.Emit(_trace, new IdentityTraceRecord
        {
            Stage = IdentityTraceStage.Identify, Component = "ExtractionStage.implied_reference", OwnerId = owner,
            SourceId = sourceIds.FirstOrDefault(), MentionKey = plan.Decision.ObservationKey,
            Candidates = IdentityTrace.Candidates(plan.ExpectedCandidates), Decision = "refused",
            ReasonCodes = [.. plan.Decision.Diagnostics, code], InputIds = sourceIds, TimestampUtc = _clock.GetUtcNow(),
        });

    private void TraceIdentify(IdentityDecisionWrite write, string? owner, IReadOnlyList<string> roots, ExtractedEntity mention,
        bool readerOnly, long start)
    {
        var decision = write.Decision;
        IdentityTrace.Emit(_trace, new IdentityTraceRecord
        {
            Stage = IdentityTraceStage.Identify, Component = readerOnly ? "IdentityIngestion.PlanAsync.record_read" : "IdentityIngestion.PlanAsync",
            OwnerId = owner, SourceId = roots.Count > 0 ? roots[0] : null, MentionKey = decision.ObservationKey,
            Candidates = IdentityTrace.Candidates(write.ExpectedCandidates),
            Decision = decision.Status.ToString().ToLowerInvariant(),
            ReasonCodes = decision.Diagnostics, ChosenEntityId = decision.ConfirmedEntityId,
            InputIds = roots, OutputIds = [decision.DecisionId, .. decision.PendingEntityIds],
            ElapsedMs = IdentityTrace.ElapsedMs(start), TimestampUtc = _clock.GetUtcNow(),
        });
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

    public async Task<(ExtractionStageResult Extraction, EntityPersistenceResult Entities)> PersistObservationsAsync(
        ExtractionStageResult extraction, PreparedEmbeddings prepared, string? ownerId, MemoryTrustLevel trust,
        List<IngestionItemOutcome> outcomes, CancellationToken cancellationToken)
    {
        if (extraction.DistinctPerson is not null)
            extraction = await AdmitDistinctPersonAsync(extraction, prepared.Facts, ownerId, cancellationToken).ConfigureAwait(false);

        var saved = new List<(IdentityDecision Decision, Entity Entity)>();
        async Task SaveAsync(IdentityDecisionWrite plan)
        {
            var observation = prepared.Entities.GetValueOrDefault(plan.Decision.Observation.EntityId) ?? plan.Decision.Observation;
            observation = observation with { Metadata = observation.Metadata.WithTrustLevel(
                PersistenceMetadata.MaxTrustLevel(observation.Metadata.GetTrustLevel(), trust)) };
            var request = plan with { Decision = plan.Decision with { Observation = observation } };
            var decision = await _repository!.SaveAsync(request, ownerId, cancellationToken).ConfigureAwait(false);
            var entity = decision.Observation with { EntityId = decision.ConfirmedEntityId ?? decision.Observation.EntityId };
            saved.Add((decision, entity));
            // B-IDENT-1 (IdentityResolutionOptions.Proof, opt-in): why the decision holds, in the same transaction as the decision.
            if (RecordsProof) await RecordProofAsync(plan, decision, extraction, ownerId, cancellationToken).ConfigureAwait(false);
            PersistenceOutcomes.RecordSuccess(outcomes, MemoryItemKind.Entity, decision.Observation.Name, entity.EntityId,
                decision.Status == IdentityDecisionKind.Confirmed ? MemoryWriteEffect.AlreadyStored : MemoryWriteEffect.Unreported);
        }
        foreach (var plan in extraction.IdentityPlans.DistinctBy(plan => plan.Decision.ObservationKey))
            await SaveAsync(plan).ConfigureAwait(false);

        // A bare surface cannot disambiguate homonyms, even if a dictionary could choose one by order.
        var map = new Dictionary<string, Entity>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in saved.GroupBy(item => MemoryTripleCanonicalizer.CanonicalValue(item.Decision.Observation.Name), StringComparer.Ordinal))
            if (group.Count() == 1) map.Add(group.Single().Decision.Observation.Name, group.Single().Entity);
        return (extraction, new() { ByName = map, Count = saved.Select(item => item.Entity.EntityId).Distinct(StringComparer.Ordinal).Count() });
    }

    public async Task BindFactsAsync(IReadOnlyList<IdentityDecisionWrite> plans, FactPersistenceResult persisted,
        string? ownerId, CancellationToken cancellationToken = default)
    {
        foreach (var group in plans.DistinctBy(plan => plan.Decision.ObservationKey)
            .GroupBy(plan => MemoryTripleCanonicalizer.CanonicalValue(plan.Decision.Observation.Name), StringComparer.Ordinal))
        {
            if (group.Count() != 1)
            {
                // TRACE-2a (File): several decisions share this written name, so none can be bound to its facts.
                if (_trace is not null)
                    foreach (var shared in group)
                        TraceFile(shared, ownerId, "unbound", ["name_shared_by_decisions"], [], []);
                continue;
            }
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
                await _repository!.SaveAsync(plan with { Bindings = bindings }, ownerId, cancellationToken)
                    .ConfigureAwait(false);
                // TRACE-2a (File): after the write, so a record is a binding that was stored.
                if (_trace is not null)
                    TraceFile(plan, ownerId, "bound", bindings.Select(b => "role_" + b.Role.ToString().ToLowerInvariant()).Distinct().ToArray(),
                        bindings.Select(b => b.FactId).Distinct(StringComparer.Ordinal).ToArray(), [ BoundEntityId(plan) ]);
            }
            else if (_trace is not null)
                TraceFile(plan, ownerId, "unbound", ["no_fact_names_mention"], [], []);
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
    }
}
