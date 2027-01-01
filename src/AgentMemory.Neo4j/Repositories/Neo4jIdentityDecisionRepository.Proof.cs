using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Resolution;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jIdentityDecisionRepository
{
    /// <summary>
    /// B-IDENT-1 (<c>IdentityResolutionOptions.Proof</c>, opt-in): whether a review writes the record of the revision it makes. Off
    /// adds no query, node or property to a review.
    /// </summary>
    private bool RecordsProof => IsEnabled && identity?.Value.Proof.Enabled == true;

    /// <summary>AUTHORITY (<c>IdentityProofOptions.RefuseLowerRank</c>, opt-in): a review below the decision's current rank is refused.</summary>
    private bool RefusesLowerRank => RecordsProof && identity!.Value.Proof.RefuseLowerRank;

    /// <summary>The code a review refused for its actor's authority returns.</summary>
    internal const string AuthorityRankRefusal = "authority_rank";

    /// <summary>The authority rank of the decision's current revision, read on the review's runner; null when it has none.</summary>
    private static async Task<long?> CurrentAuthorityRankAsync(IAsyncQueryRunner runner, string decisionId, string ownerId)
    {
        var cursor = await runner.RunAsync(Queries.IdentityReviewQueries.DecisionAuthorityRank,
            new { decisionId, ownerScope = Scope(ownerId), ownerId }).ConfigureAwait(false);
        var rows = await cursor.ToListAsync().ConfigureAwait(false);
        return rows.Count == 1 && rows[0]["rank"] is long rank ? rank : null;
    }

    /// <summary>
    /// The record of the revision a review just committed: its class, basis, decider (the actor of the review) and candidates, written in
    /// the review's own transaction on the runner it holds. The candidates are those of the revision the review replaced (their features
    /// kept), with the one the review rejected marked ineligible; a decision made before the switch was on has none, and its candidates are
    /// read from the decision's own ids. A write a higher authority rank refuses (<see cref="Neo4jIdentityProofRepository"/>) leaves the
    /// revision without a record, and then without candidates.
    /// </summary>
    private static async Task RecordReviewProofAsync(IAsyncQueryRunner runner, IdentityDecision previous, IdentityDecision next,
        IdentityReviewRequest request, string ownerId, CancellationToken cancellationToken)
    {
        var verdict = IdentityProofMapper.Map(new IdentityProofInput
        { Decision = next, MatchKey = IdentityMatchKey.For(next), OwnerId = ownerId });
        var revision = checked((int)next.Version);
        var at = next.UpdatedAtUtc;
        var written = await Neo4jIdentityProofRepository.WriteDecisionProofAsync(runner, ownerId, next.DecisionId, revision, new IdentityDecisionProof
        {
            ProofClass = verdict.ProofClass, Outcome = verdict.Outcome, ProofBasis = verdict.Basis, DeciderKind = verdict.DeciderKind,
            DeciderName = verdict.DeciderName, AuthorityRank = verdict.AuthorityRank, ChosenEntityId = verdict.ChosenEntityId,
            DecidedAtUtc = at, Trigger = "review", TriggerRef = request.OperationId,
        }).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!written) return;
        var earlier = (await Neo4jIdentityProofRepository.ReadHypothesesAsync(runner, ownerId, previous.DecisionId, checked((int)previous.Version))
            .ConfigureAwait(false)).Where(h => h.Kind == "existing" && h.CandidateEntityId is not null).OrderBy(h => h.Rank).ToList();
        var known = earlier.Select(h => h.CandidateEntityId!).ToList();
        foreach (var id in previous.PendingEntityIds.Concat(next.PendingEntityIds).Append(previous.ConfirmedEntityId).Append(next.ConfirmedEntityId))
            if (id is not null && !known.Contains(id, StringComparer.Ordinal)) known.Add(id);
        var linked = verdict is { Outcome: "linked", ProofClass: not "open" };
        var rejected = request.Action == IdentityReviewAction.Reject ? request.CandidateEntityId : null;
        var hypotheses = new List<IdentityHypothesisRecord>();
        foreach (var id in known)
        {
            var before = earlier.FirstOrDefault(h => h.CandidateEntityId == id);
            var eligible = !string.Equals(id, rejected, StringComparison.Ordinal);
            hypotheses.Add(new IdentityHypothesisRecord
            {
                Kind = "existing", CandidateEntityId = id, Rank = hypotheses.Count + 1, CreatedAtUtc = at,
                Chosen = linked && eligible && verdict.ChosenEntityId == id, Eligible = eligible,
                IneligibleReason = eligible ? null : "rejected_on_review",
                Features = before?.Features ?? new Dictionary<string, object?>(),
            });
        }
        hypotheses.Add(new IdentityHypothesisRecord
        {
            Kind = "new", Rank = hypotheses.Count + 1, CreatedAtUtc = at, Chosen = verdict is { Outcome: "minted", ProofClass: not "open" },
        });
        await Neo4jIdentityProofRepository.WriteHypothesesAsync(runner, ownerId, next.DecisionId, revision, hypotheses).ConfigureAwait(false);
    }
}
