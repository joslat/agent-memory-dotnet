using System.Text.Json;

namespace AgentMemory.Abstractions.Domain;

/// <summary>
/// ER-EXPLAIN, the review API's last part (after Senzing's "how" and "why not"): how an identity came together, and why two
/// identities are kept apart, read from stored decisions (<see cref="Repositories.IIdentityDecisionRepository.ListForEntityAsync"/>
/// gives an identity's). Each step and answer carries the deciding decision's <see cref="IdentityMatchKey"/>. Nothing is
/// decided by it.
/// </summary>
/// <remarks>
/// <see cref="WhySeparate"/>'s reasons, kept stable and named in this order of precedence: <c>same</c> (one identity, or an
/// observation confirmed into the other); <c>proposed</c> (an open proposal holds them, with what held it back);
/// <c>rejected-on-review</c> and <c>revoked-on-review</c> (a person decided); <c>different</c> (the second opinion said so);
/// <c>offered-not-chosen</c> (one was a candidate for a mention of the other, and the decision went another way); and
/// <c>never-offered</c> (no decision of either had the other as a candidate).
/// </remarks>
public static class IdentityExplanation
{
    /// <summary>
    /// How <paramref name="entityId"/> came together: the decisions that resolve to it (its own observation's, and those
    /// confirmed into it), oldest first, each with its match key; the match key of the decision that started it; the count
    /// of each match key; and the open proposals that name it.
    /// </summary>
    public static IdentityResolution HowResolved(string entityId, IEnumerable<IdentityDecision> decisions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);
        ArgumentNullException.ThrowIfNull(decisions);
        var all = decisions.Where(d => d is not null).DistinctBy(d => d.DecisionId).ToList();
        var steps = all.Where(d => Target(d) == entityId)
            .OrderBy(d => d.CreatedAtUtc).ThenBy(d => d.DecisionId, StringComparer.Ordinal)
            .Select(d => new IdentityResolutionStep(d.DecisionId, d.Observation.Name, IdentityMatchKey.For(d), d.CreatedAtUtc))
            .ToList();
        var started = all.Where(d => d.Status != IdentityDecisionKind.Confirmed && d.Observation.EntityId == entityId)
            .OrderBy(d => d.CreatedAtUtc).ThenBy(d => d.DecisionId, StringComparer.Ordinal).FirstOrDefault();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var step in steps) counts[step.MatchKey] = counts.GetValueOrDefault(step.MatchKey) + 1;
        var proposals = all.Where(d => d.Status == IdentityDecisionKind.Pending && Target(d) != entityId &&
                                       d.PendingEntityIds.Contains(entityId, StringComparer.Ordinal))
            .OrderBy(d => d.CreatedAtUtc).ThenBy(d => d.DecisionId, StringComparer.Ordinal).Select(d => d.DecisionId).ToList();
        return new IdentityResolution(entityId, started is null ? null : IdentityMatchKey.For(started), steps, counts, proposals);
    }

    /// <summary>
    /// Why <paramref name="a"/> and <paramref name="b"/> are separate identities, from the decisions of both (the reasons
    /// and their precedence are in the remarks): the first reason that holds, with the decision behind it.
    /// </summary>
    public static IdentitySeparation WhySeparate(string a, string b, IEnumerable<IdentityDecision> decisions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(a);
        ArgumentException.ThrowIfNullOrWhiteSpace(b);
        ArgumentNullException.ThrowIfNull(decisions);
        if (a == b) return new("same", null, null, null);
        var all = decisions.Where(d => d is not null).DistinctBy(d => d.DecisionId)
            .OrderBy(d => d.CreatedAtUtc).ThenBy(d => d.DecisionId, StringComparer.Ordinal).ToList();
        string? Other(IdentityDecision d) => Target(d) == a ? b : Target(d) == b ? a : null;

        // One of them is an observation confirmed into the other.
        var joined = all.FirstOrDefault(d => d.Status == IdentityDecisionKind.Confirmed &&
            ((d.Observation.EntityId == a && d.ConfirmedEntityId == b) || (d.Observation.EntityId == b && d.ConfirmedEntityId == a)));
        if (joined is not null) return new("same", joined.DecisionId, IdentityMatchKey.For(joined), null);

        // An open proposal: a pending decision of one names the other, or a pending mention names both.
        var proposal = all.FirstOrDefault(d => d.Status == IdentityDecisionKind.Pending &&
            (Other(d) is { } other ? d.PendingEntityIds.Contains(other, StringComparer.Ordinal)
                : d.PendingEntityIds.Contains(a, StringComparer.Ordinal) && d.PendingEntityIds.Contains(b, StringComparer.Ordinal)));
        if (proposal is not null)
        {
            var named = Other(proposal) ?? a;
            return new("proposed", proposal.DecisionId, IdentityMatchKey.For(proposal), Offer.Read(proposal.EvidenceJson).ReasonFor(named));
        }

        // A person rejected or revoked the other as this one's candidate.
        var reviewed = all.FirstOrDefault(d => Other(d) is { } other && d.LatestReview is { } review &&
            review.Action is IdentityReviewAction.Reject or IdentityReviewAction.Revoke &&
            string.Equals(review.CandidateEntityId, other, StringComparison.Ordinal));
        if (reviewed is not null)
            return new(reviewed.LatestReview!.Action == IdentityReviewAction.Reject ? "rejected-on-review" : "revoked-on-review",
                reviewed.DecisionId, IdentityMatchKey.For(reviewed), null);

        // The other was offered as a candidate for a mention of this one: the second opinion said different, or the
        // decision went another way.
        foreach (var d in all)
        {
            if (Other(d) is not { } other) continue;
            var offer = Offer.Read(d.EvidenceJson);
            if (!offer.Holds(other)) continue;
            var key = IdentityMatchKey.For(d);
            return new(key is "new: different" or "new: different-from-all" ? "different" : "offered-not-chosen",
                d.DecisionId, key, offer.ReasonFor(other));
        }
        return new("never-offered", null, null, null);
    }

    /// <summary>The identity a decision resolves to: its confirmed target, else its own observation.</summary>
    private static string Target(IdentityDecision d) =>
        d.Status == IdentityDecisionKind.Confirmed && d.ConfirmedEntityId is { } target ? target : d.Observation.EntityId;

    /// <summary>The candidates a decision's evidence receipt offered, and the reason recorded for each one kept.</summary>
    private sealed record Offer(IReadOnlySet<string> Candidates, IReadOnlyDictionary<string, string> Reasons)
    {
        private static readonly Offer None = new(new HashSet<string>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal));

        public bool Holds(string id) => Candidates.Contains(id) || Reasons.ContainsKey(id);

        public string? ReasonFor(string id) => Reasons.TryGetValue(id, out var reason) ? reason : null;

        public static Offer Read(string? evidenceJson)
        {
            if (string.IsNullOrWhiteSpace(evidenceJson)) return None;
            try
            {
                using var doc = JsonDocument.Parse(evidenceJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return None;
                var candidates = new HashSet<string>(StringComparer.Ordinal);
                if (doc.RootElement.TryGetProperty("candidates", out var list) && list.ValueKind == JsonValueKind.Array)
                    foreach (var c in list.EnumerateArray())
                        if (c.ValueKind == JsonValueKind.Object && c.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                            candidates.Add(id.GetString()!);
                var reasons = new Dictionary<string, string>(StringComparer.Ordinal);
                if (doc.RootElement.TryGetProperty("revalidation", out var check) && check.ValueKind == JsonValueKind.Object &&
                    check.TryGetProperty("reasons", out var why) && why.ValueKind == JsonValueKind.Object)
                    foreach (var reason in why.EnumerateObject())
                        if (reason.Value.ValueKind == JsonValueKind.String) reasons[reason.Name] = reason.Value.GetString()!;
                return new(candidates, reasons);
            }
            catch (JsonException)
            {
                return None;
            }
        }
    }
}

/// <summary>How an identity came together (<see cref="IdentityExplanation.HowResolved"/>).</summary>
/// <param name="EntityId">The identity explained.</param>
/// <param name="StartedBy">The match key of the decision whose observation started it, or null when none is listed.</param>
/// <param name="Steps">The decisions that resolve to it, oldest first.</param>
/// <param name="ByMatchKey">How many of those each match key decided.</param>
/// <param name="OpenProposals">The pending decisions of other mentions that propose it, oldest first.</param>
public sealed record IdentityResolution(string EntityId, string? StartedBy, IReadOnlyList<IdentityResolutionStep> Steps,
    IReadOnlyDictionary<string, int> ByMatchKey, IReadOnlyList<string> OpenProposals);

/// <summary>One decision that resolves to an identity.</summary>
/// <param name="DecisionId">The decision.</param>
/// <param name="MentionName">The words the mention used.</param>
/// <param name="MatchKey">What decided it (<see cref="IdentityMatchKey"/>).</param>
/// <param name="CreatedAtUtc">When the mention was observed.</param>
public sealed record IdentityResolutionStep(string DecisionId, string MentionName, string MatchKey, DateTimeOffset CreatedAtUtc);

/// <summary>Why two identities are apart (<see cref="IdentityExplanation.WhySeparate"/>).</summary>
/// <param name="Reason">One of the stable reasons in <see cref="IdentityExplanation"/>'s remarks.</param>
/// <param name="DecisionId">The decision behind the reason, or null for <c>never-offered</c> and two equal ids.</param>
/// <param name="MatchKey">That decision's match key, or null.</param>
/// <param name="CandidateReason">The reason the decision recorded for the other as its candidate, when it kept one.</param>
public sealed record IdentitySeparation(string Reason, string? DecisionId, string? MatchKey, string? CandidateReason);
