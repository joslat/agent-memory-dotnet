using System.Security.Cryptography;
using System.Text;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Services;

namespace AgentMemory.Core.Resolution;

/// <summary>
/// IBP-6 (<see cref="IIdentityProposalSettler"/>): one bounded pass over the owner's open identity proposals. Each decision
/// is planned again with the write path's planner and asked about only when its candidates, or its own identity, gathered a
/// source it was not offered; a quoted "same" the type's policy allows is applied through the review path, which re-checks
/// every deterministic veto. The pass confirms only, and never into shared memory for an owner.
/// </summary>
internal sealed class IdentityProposalSettlement : IIdentityProposalSettler
{
    /// <summary>The review actor every confirmation of a pass is recorded under.</summary>
    public const string Actor = "agent-memory:settle";
    // The observation's own later turns offered as context, newest binding first, as for a candidate's (ER-ADJUDICATOR-BOUND-SOURCES).
    private const int OwnSourcesOffered = 3;
    private const int CandidateSources = 2;
    private const int CandidateBoundSources = 3;
    private const int QueuePage = 256;

    private readonly IdentityConfiguration _configuration;
    private readonly IIdentityDecisionRepository? _repository;
    private readonly IdentityPlanner? _planner;
    private readonly IdentityContextualAdjudication? _contextual;
    private readonly IIdentitySourceProvider? _sources;
    private readonly string? _unavailable;

    public IdentityProposalSettlement(IdentityConfiguration configuration, TimeProvider clock,
        IIdentityCandidateProvider? candidates = null, IIdentityDecisionRepository? repository = null,
        IEmbeddingOrchestrator? embeddings = null, IIdGenerator? ids = null, IIdentityAdjudicator? adjudicator = null,
        IIdentitySourceProvider? sources = null)
    {
        _configuration = configuration;
        _unavailable = !configuration.Enabled ? "identity_off"
            : adjudicator is null ? "no_adjudicator"
            : sources is null ? "no_source_capability"
            : candidates is null || repository is not { IsEnabled: true } || embeddings is null || ids is null ? "no_identity_store"
            : null;
        if (_unavailable is not null) return;
        _repository = repository;
        _sources = sources;
        _planner = new(candidates!, embeddings!, ids!, clock, configuration);
        _contextual = new(adjudicator!, configuration, clock, sources);
    }

    public async Task<IdentitySettlementReport> SettleAsync(IdentitySettlementRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.MaxAdjudications is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(request), "MaxAdjudications must be 1 to 64.");
        if (request.MaxDecisions is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(request), "MaxDecisions must be 1 to 4,096.");
        cancellationToken.ThrowIfCancellationRequested();
        if (_unavailable is not null) return new() { Unavailable = _unavailable };
        var owner = string.IsNullOrEmpty(request.OwnerId) ? null : request.OwnerId;
        var scope = owner is null ? SharedScopes.SharedOnly : MemoryScope.For(owner, includeShared: false);
        var budget = new IdentityAdjudicationBudget(request.MaxAdjudications);
        var items = new List<IdentitySettlementItem>();
        var after = request.AfterDecisionId;
        string? next = null;
        var spent = false;
        var ended = false;
        while (!spent)
        {
            var want = Math.Min(QueuePage, request.MaxDecisions - items.Count);
            if (want == 0) break;
            IReadOnlyList<IdentityDecision> page;
            try
            {
                page = await _repository!.ListPendingAsync(owner, want, after, cancellationToken).ConfigureAwait(false);
            }
            catch (NotSupportedException)
            {
                return new() { Unavailable = "no_review_queue" };
            }
            if (page.Count == 0) { ended = true; break; }
            foreach (var decision in page)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = await SettleOneAsync(decision, owner, scope, budget, request.MaxAdjudications, cancellationToken).ConfigureAwait(false);
                if (item is null) { spent = true; break; }
                items.Add(item);
                next = decision.DecisionId;
            }
            if (spent) break;
            after = page[^1].DecisionId;
            if (page.Count < want) { ended = true; break; }
        }
        return new()
        {
            Items = items, Calls = budget.Consumed, BudgetSpent = spent,
            NextDecisionId = ended ? null : next ?? request.AfterDecisionId
        };
    }

    /// <summary>One decision's outcome, or null when it needs a call the spent budget cannot make (the pass stops before it).</summary>
    private async Task<IdentitySettlementItem?> SettleOneAsync(IdentityDecision decision, string? owner, MemoryScope scope,
        IdentityAdjudicationBudget budget, int callLimit, CancellationToken cancellationToken)
    {
        IdentitySettlementItem Item(IdentitySettlementOutcome outcome, string? candidate = null) =>
            new() { DecisionId = decision.DecisionId, Outcome = outcome, CandidateEntityId = candidate };
        // A person's review, or an earlier pass's, is never reopened.
        if (decision.LatestReview is not null) return Item(IdentitySettlementOutcome.Reviewed);
        if (decision.Status != IdentityDecisionKind.Pending || decision.PendingEntityIds.Count == 0)
            return Item(IdentitySettlementOutcome.NotAdjudicable);
        var observation = decision.Observation;
        var mention = new ExtractedEntity
        {
            Name = observation.Name, Type = observation.Type, Subtype = observation.Subtype, Description = observation.Description,
            Confidence = observation.Confidence, Aliases = observation.Aliases, Attributes = observation.Attributes
        };
        var plan = await _planner!.PlanAsync(mention, decision.Context, scope, cancellationToken, self: observation.EntityId)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var proposed = decision.PendingEntityIds.ToHashSet(StringComparer.Ordinal);
        // The write path's own rules may now confirm one of its proposals outright (a verified key since): no call.
        if (plan.Result.Decision == IdentityDecisionKind.Confirmed && plan.Result.ConfirmedEntityId is { } ruled)
            return proposed.Contains(ruled)
                ? await ConfirmAsync(decision, ruled, "the write path's own rules now confirm it", owner, cancellationToken).ConfigureAwait(false)
                : Item(IdentitySettlementOutcome.NotAdjudicable);
        var open = plan.Result.PendingEntityIds.Where(proposed.Contains).ToArray();
        if (plan.Result.Decision != IdentityDecisionKind.Pending || !plan.Result.CanAdjudicate || open.Length == 0)
            return Item(IdentitySettlementOutcome.NotAdjudicable);
        var offered = decision.Context.Sources.Select(source => source.SourceId).ToHashSet(StringComparer.Ordinal);
        var candidateSources = plan.Candidates.Where(candidate => open.Contains(candidate.Entity.EntityId))
            .SelectMany(candidate => candidate.Entity.SourceMessageIds.Distinct(StringComparer.Ordinal).Take(CandidateSources)
                .Concat(candidate.BoundSourceIds.Distinct(StringComparer.Ordinal).Take(CandidateBoundSources)));
        var ownLater = (plan.Self?.BoundSourceIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id) && !offered.Contains(id))
            .Distinct(StringComparer.Ordinal).Take(OwnSourcesOffered).ToArray();
        if (ownLater.Length == 0 && !candidateSources.Any(id => !string.IsNullOrWhiteSpace(id) && !offered.Contains(id)))
            return Item(IdentitySettlementOutcome.NoNewEvidence);
        if (!budget.HasRemaining(callLimit)) return null;
        plan = await WithOwnLaterSourcesAsync(plan, ownLater, owner, cancellationToken).ConfigureAwait(false);
        plan = plan with { Result = plan.Result with { PendingEntityIds = open } };
        var before = budget.Consumed;
        var settled = await _contextual!.ApplyAsync(mention, plan, budget, cancellationToken, owner, includeShared: false, callLimit)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (budget.Consumed == before)
            return settled.Diagnostics.Contains("contextual_call_budget") ? null : Item(IdentitySettlementOutcome.NotAdjudicable);
        var evidence = settled.ContextualEvidence;
        if (evidence is null) return Item(IdentitySettlementOutcome.Unanswered);
        if (evidence.Verdict == IdentityContextualVerdict.Same && settled.Result.Decision == IdentityDecisionKind.Confirmed &&
            settled.Result.ConfirmedEntityId is { } same)
        {
            var quotes = string.Join(" | ", evidence.Evidence.Select(quote => $"{quote.SourceId}: \"{quote.Quote}\""));
            return await ConfirmAsync(decision, same, "the adjudicator's quoted 'same' on evidence gathered since: " + quotes, owner,
                cancellationToken).ConfigureAwait(false);
        }
        return evidence.Verdict switch
        {
            IdentityContextualVerdict.Same => Item(IdentitySettlementOutcome.ReviewRequired, evidence.CandidateId),
            IdentityContextualVerdict.Different => Item(IdentitySettlementOutcome.Different, evidence.CandidateId),
            _ => Item(IdentitySettlementOutcome.Uncertain)
        };
    }

    /// <summary>The observation's own later turns (its bound facts' sources) as context, within the context byte budget.</summary>
    private async Task<IdentityResolutionPlan> WithOwnLaterSourcesAsync(IdentityResolutionPlan plan, IReadOnlyList<string> ids,
        string? owner, CancellationToken cancellationToken)
    {
        if (ids.Count == 0) return plan;
        var loaded = await _sources!.GetSourcesAsync(ids, owner, false, ids.Count, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (loaded is null || loaded.Count > ids.Count)
            throw new InvalidOperationException("The identity source provider exceeded or violated its bounded result contract.");
        var used = plan.Context.Sources.Sum(source => Encoding.UTF8.GetByteCount(source.Text ?? ""));
        var added = new List<IdentitySourceFragment>();
        foreach (var id in ids)
        {
            var fragment = loaded.FirstOrDefault(item => item is not null && string.Equals(item.SourceId, id, StringComparison.Ordinal));
            if (fragment is null || string.IsNullOrWhiteSpace(fragment.Text) || fragment.OriginIds.Count != 1 ||
                !string.Equals(fragment.OriginIds[0], id, StringComparison.Ordinal)) continue;
            var bytes = Encoding.UTF8.GetByteCount(fragment.Text);
            if (bytes > _configuration.MaxContextUtf8Bytes - used) continue;
            added.Add(new() { SourceId = id, Text = fragment.Text, OriginIds = [id] });
            used += bytes;
        }
        return added.Count == 0 ? plan : plan with
        {
            Context = plan.Context with { Sources = [.. plan.Context.Sources, .. added] },
            Diagnostics = [.. plan.Diagnostics, "settle_own_later_sources"]
        };
    }

    private async Task<IdentitySettlementItem> ConfirmAsync(IdentityDecision decision, string candidate, string why, string? owner,
        CancellationToken cancellationToken)
    {
        var reason = "IBP-6 settlement: " + why;
        if (reason.Length > 4096) reason = reason[..4093] + "...";
        var operation = "settle-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            decision.DecisionId + "\n" + decision.Version + "\n" + candidate))).ToLowerInvariant()[..32];
        try
        {
            await _repository!.ReviewAsync(new()
            {
                DecisionId = decision.DecisionId, OperationId = operation, ExpectedVersion = decision.Version,
                Action = IdentityReviewAction.Confirm, CandidateEntityId = candidate, Actor = Actor, Reason = reason
            }, owner, includeShared: false, cancellationToken).ConfigureAwait(false);
            return new() { DecisionId = decision.DecisionId, Outcome = IdentitySettlementOutcome.Confirmed, CandidateEntityId = candidate };
        }
        catch (InvalidOperationException)
        {
            return new() { DecisionId = decision.DecisionId, Outcome = IdentitySettlementOutcome.Refused, CandidateEntityId = candidate };
        }
    }
}
