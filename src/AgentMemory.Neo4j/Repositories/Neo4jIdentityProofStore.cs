using AgentMemory.Core.Extraction;

namespace AgentMemory.Neo4j.Repositories;

/// <summary>
/// <see cref="IIdentityProofStore"/> on Neo4j: hands the record of a decision to <see cref="IIdentityProofRepository"/>. The repository
/// runs in the transaction the ingestion owns when there is one, so the record commits or rolls back with the decision.
/// </summary>
internal sealed class Neo4jIdentityProofStore(IIdentityProofRepository proof) : IIdentityProofStore
{
    public bool IsEnabled => proof.IsEnabled;

    public async Task<bool> SaveAsync(string ownerId, IdentityProofWrite write, CancellationToken cancellationToken)
    {
        var verdict = write.Verdict;
        var saved = await proof.SaveDecisionProofAsync(ownerId, write.DecisionId, write.Revision, new IdentityDecisionProof
        {
            ProofClass = verdict.ProofClass, Outcome = verdict.Outcome, ProofBasis = verdict.Basis, DeciderKind = verdict.DeciderKind,
            DeciderName = verdict.DeciderName, AuthorityRank = verdict.AuthorityRank, ChosenEntityId = verdict.ChosenEntityId,
            SaidCanonical = write.SaidCanonical, DecidedAtUtc = write.DecidedAtUtc,
        }, cancellationToken).ConfigureAwait(false);
        if (!saved) return false;
        if (write.Hypotheses.Count > 0)
            await proof.SaveHypothesesAsync(ownerId, write.DecisionId, write.Revision, [.. write.Hypotheses.Select(h => new IdentityHypothesisRecord
            {
                Kind = h.Kind, CandidateEntityId = h.CandidateEntityId, Rank = h.Rank, Chosen = h.Chosen, Eligible = h.Eligible,
                IneligibleReason = h.IneligibleReason, CreatedAtUtc = write.CreatedAtUtc, Features = h.Features,
            })], cancellationToken).ConfigureAwait(false);
        return true;
    }
}
