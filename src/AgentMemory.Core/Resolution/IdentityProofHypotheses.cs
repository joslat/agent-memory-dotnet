using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Extraction;

namespace AgentMemory.Core.Resolution;

/// <summary>
/// B-IDENT-1: the candidates of a decision as hypotheses (design 53, section 3.3 b): one for each candidate it was made against, in
/// the planner's order, and exactly one for "a new person". Only the features that exist on today's candidate signals are filled; no
/// scorer exists, so no score or estimate is. Pure.
/// </summary>
internal static class IdentityProofHypotheses
{
    /// <summary>The hypotheses of one decision; at most one is chosen, and none when the verdict is <c>open</c>.</summary>
    internal static IReadOnlyList<IdentityHypothesisWrite> Build(IdentityProofInput input, IdentityProofVerdict verdict)
    {
        var list = new List<IdentityHypothesisWrite>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in input.Candidates)
        {
            var id = candidate.Entity.EntityId;
            if (!seen.Add(id)) continue;
            var features = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (candidate.Signals.FuzzySimilarity is { } fuzzy) features["f_fuzzy"] = fuzzy;
            if (candidate.Signals.SemanticSimilarity is { } semantic) features["f_semantic"] = semantic;
            features["f_writer_offered"] = candidate.Signals.WriterOffered ? "offered"
                : input.Reference is { } reference && reference.EntityId == id ? (reference.Implied ? "implied" : "offered") : "none";
            var chosen = verdict is { Outcome: "linked", ProofClass: not "open" } && verdict.ChosenEntityId == id;
            list.Add(new("existing", id, list.Count + 1, chosen, true, null, features));
        }
        var minted = verdict is { Outcome: "minted", ProofClass: not "open" };
        list.Add(new("new", null, list.Count + 1, minted, true, null, new Dictionary<string, object?>()));
        return list;
    }
}
