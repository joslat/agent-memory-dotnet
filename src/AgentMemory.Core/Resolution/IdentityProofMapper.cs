using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Memory;

namespace AgentMemory.Core.Resolution;

/// <summary>What the said form of a mention tells the proof: its form code, whether it was found in the message, and its normalised characters.</summary>
internal sealed record ProofSaidForm(string Form, bool Located, string SaidCanonical)
{
    /// <summary>A said form that was located and is the stored name in full: the only said form a proof may rest on.</summary>
    internal bool IsLocatedFullName => Located && string.Equals(Form, "full_name", StringComparison.Ordinal);
}

/// <summary>Everything the record of one decision is read from. Nothing here is decided again.</summary>
internal sealed record IdentityProofInput
{
    /// <summary>The decision as stored (the revision to be recorded).</summary>
    public required IdentityDecision Decision { get; init; }
    /// <summary>The decision's match key (<see cref="IdentityMatchKey.For(IdentityDecision)"/>), the one rule that reads a decision's diagnostics.</summary>
    public required string MatchKey { get; init; }
    /// <summary>The candidates the decision was made against, in the order the planner listed them; empty when they are not known.</summary>
    public IReadOnlyList<IdentityCandidate> Candidates { get; init; } = [];
    /// <summary>The said form of the mention; null when it is not known (no said form was kept for it).</summary>
    public ProofSaidForm? Said { get; init; }
    /// <summary>The writer's reference of the mention, when it carried one.</summary>
    public ExtractedEntityReference? Reference { get; init; }
    /// <summary>Whether the mention is one the identity reader judged a different person and that was kept as its own (B4a).</summary>
    public bool KeptAsJudgedDifferent { get; init; }
    /// <summary>The owner of the memory; a review by this actor is the user's own.</summary>
    public string? OwnerId { get; init; }
}

/// <summary>The class, outcome, basis, decider, rank and chosen identity of one decision (design 53, sections 3.3 b, 5.1 and 6.1).</summary>
internal sealed record IdentityProofVerdict(string ProofClass, string Outcome, string Basis, string DeciderKind, string DeciderName,
    int AuthorityRank, string? ChosenEntityId);

/// <summary>
/// B-IDENT-1 (design 53, section 5.1, "Reading today's decisions"): the class and basis of a decision made by today's code, read from
/// its match key and nothing else. Pure: the same input gives the same verdict, no store is read, and no decision changes. The outcome
/// is what the code did, not what the class says it should have done: a pending ("possibly same") mention still gets an identity of its
/// own and its facts are bound to it, so it is recorded as class <c>open</c> and outcome <c>minted</c>.
/// </summary>
internal static class IdentityProofMapper
{
    internal const int RankHostKey = 6, RankUser = 5, RankReviewer = 4, RankProvedRule = 3, RankModel = 2, RankPresumedRule = 1;

    /// <summary>The decider kinds of a review's actor: the owner is the user; a pass of the system is a model; anyone else is a reviewer.</summary>
    internal static string ReviewerKind(string? actor, string? ownerId) =>
        actor is not null && actor.StartsWith("system:", StringComparison.Ordinal) ? "model"
        : actor is not null && ownerId is not null && string.Equals(actor, ownerId, StringComparison.Ordinal) ? "user" : "reviewer";

    /// <summary>The verdict for one decision.</summary>
    internal static IdentityProofVerdict Map(IdentityProofInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var decision = input.Decision;
        var own = decision.Observation.EntityId;
        // B4a: a mention the reader judged a different person is kept as a person of its own. Its plan is still pending on the
        // referred candidate, so the match key alone would call it "possibly same".
        if (input.KeptAsJudgedDifferent)
            return new("presumed", "minted", "reader_none", "model", "gated_reader", RankModel, own);
        var key = input.MatchKey;
        if (key.StartsWith("same by ", StringComparison.Ordinal))
            return Linked(input, key["same by ".Length..]);
        if (key.StartsWith("possibly-same", StringComparison.Ordinal))
        {
            // Open, held for review by one of the reasons of the key. The code still gives the mention an identity of its own and binds
            // its facts to it, so the outcome is minted; the class does not change what the code did.
            var (kind, name, rank) = decision.LatestReview is { } review
                ? DeciderOf(review.Actor, input.OwnerId) : ("rule", "identity_policy", RankPresumedRule);
            return new("open", "minted", "margin_low", kind, name, rank, own);
        }
        return Minted(input, key["new: ".Length..]);
    }

    private static IdentityProofVerdict Linked(IdentityProofInput input, string rule)
    {
        var decision = input.Decision;
        var chosen = decision.ConfirmedEntityId;
        switch (rule)
        {
            case "review":
            {
                var review = decision.LatestReview;
                var (kind, name, rank) = DeciderOf(review?.Actor, input.OwnerId);
                // A pass of the system that confirms by review is a model's pick (design 53, section 6.1): presumed, never proof.
                return kind == "model"
                    ? new("presumed", "linked", "model_reader", kind, name, rank, chosen)
                    : new("proved", "linked", kind, kind, name, rank, chosen);
            }
            case "verified-key":
                return new("proved", "linked", "host_key", "host_key", "verified_key", RankHostKey, chosen);
            case "exact-name":
                return FullNameProof(input) is { } proof ? proof with { DeciderName = "exact_name_sole_candidate" }
                    : new("presumed", "linked", OfferedBasis(input), "rule", "exact_name_sole_candidate", RankPresumedRule, chosen);
            case "writer-reference":
                return FullNameProof(input) is { } named ? named with { DeciderName = "writer_reference" }
                    : new("presumed", "linked", "writer_offer", "rule", "writer_reference", RankPresumedRule, chosen);
            case "writer-reference-implied":
                return new("presumed", "linked", "writer_offer", "rule", "writer_reference_implied", RankPresumedRule, chosen);
            case "gated-reader":
                return new("presumed", "linked", "model_reader", "model", "gated_reader", RankModel, chosen);
            case "adjudicator":
                return new("presumed", "linked", "model_reader", "model", "adjudicator", RankModel, chosen);
            case "in-batch":
                return new("presumed", "linked", "in_window", "rule", "identity_confirmed_in_batch", RankPresumedRule, chosen);
            default:
                // The planner records no diagnostic for a host key that equals the holder's, so such a link reads "same by rule". The
                // proof is still on the decision: a verified key of the mention equal to a verified key of the chosen identity.
                return HostKeyEqual(input)
                    ? new("proved", "linked", "host_key", "host_key", "verified_key", RankHostKey, chosen)
                    : new("presumed", "linked", "in_window", "rule", "identity_policy", RankPresumedRule, chosen);
        }
    }

    private static IdentityProofVerdict Minted(IdentityProofInput input, string why)
    {
        var decision = input.Decision;
        var own = decision.Observation.EntityId;
        if (why is "rejected-on-review" or "revoked-on-review")
        {
            var (kind, name, rank) = DeciderOf(decision.LatestReview?.Actor, input.OwnerId);
            return kind == "model"
                ? new("presumed", "minted", "reader_none", kind, name, rank, own)
                : new("proved", "minted", kind, kind, name, rank, own);
        }
        // The reader judged the mention none of the candidates: a presumed mint of the reader's.
        if (why is "different" or "different-from-all")
            return new("presumed", "minted", "reader_none", "model", "adjudicator", RankModel, own);
        var basis = decision.Diagnostics.Contains("writer_reference_ambiguous", StringComparer.Ordinal) ? "introduces_namesake" : "no_holder";
        return new("presumed", "minted", basis, "rule", "no_candidate", RankPresumedRule, own);
    }

    /// <summary>The authority rank of a review's actor (design 53, section 6.1): user, model or reviewer, as a review's record ranks it.</summary>
    internal static int ReviewRank(string? actor, string? ownerId) => DeciderOf(actor, ownerId).Rank;

    private static (string Kind, string Name, int Rank) DeciderOf(string? actor, string? ownerId)
    {
        var kind = ReviewerKind(actor, ownerId);
        return (kind, actor ?? kind, kind switch { "user" => RankUser, "model" => RankModel, _ => RankReviewer });
    }

    /// <summary>
    /// The full-name proof (design 53, section 5.1): the said form is located and is the stored name in full, and exactly one stored identity
    /// holds exactly that name, and that identity is the chosen one. Null when it does not hold.
    /// </summary>
    private static IdentityProofVerdict? FullNameProof(IdentityProofInput input)
    {
        if (input.Said is not { IsLocatedFullName: true } said || input.Decision.ConfirmedEntityId is not { } chosen ||
            input.Decision.Diagnostics.Contains("exact_lookup_incomplete", StringComparer.Ordinal)) return null;
        var holders = input.Candidates.Where(candidate => candidate.Entity.Aliases.Prepend(candidate.Entity.Name)
            .Any(name => MemoryTripleCanonicalizer.CanonicalValue(name) == said.SaidCanonical)).Select(candidate => candidate.Entity.EntityId)
            .Distinct(StringComparer.Ordinal).ToList();
        return holders.Count == 1 && holders[0] == chosen
            ? new("proved", "linked", "full_name_sole_holder", "rule", "full_name", RankProvedRule, chosen) : null;
    }

    /// <summary>A verified key of the mention equals a verified key of the chosen candidate: same namespace and the same values.</summary>
    private static bool HostKeyEqual(IdentityProofInput input) =>
        input.Decision.ConfirmedEntityId is { } chosen &&
        input.Candidates.FirstOrDefault(candidate => candidate.Entity.EntityId == chosen) is { } holder &&
        input.Decision.Context.VerifiedKeys.Any(mine => holder.VerifiedKeys.Any(theirs =>
            string.Equals(mine.Namespace, theirs.Namespace, StringComparison.Ordinal) && mine.Values.Count > 0 &&
            mine.Values.Count == theirs.Values.Count &&
            mine.Values.All(pair => theirs.Values.TryGetValue(pair.Key, out var value) && string.Equals(value, pair.Value, StringComparison.Ordinal))));

    /// <summary>The basis of a presumed exact-name link: the writer offered the chosen identity, or it was seen in the session.</summary>
    private static string OfferedBasis(IdentityProofInput input) =>
        input.Decision.ConfirmedEntityId is { } chosen &&
        (input.Candidates.Any(candidate => candidate.Entity.EntityId == chosen && candidate.Signals.WriterOffered) ||
         input.Reference?.EntityId == chosen) ? "writer_offer" : "in_session";
}
