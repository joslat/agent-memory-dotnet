using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jIdentityDecisionRepository
{
    /// <summary>F04 REOPEN: the most relying premises one review reads; a decision with more refuses a reopening review.</summary>
    internal const int MaxRelyingPremises = 1024;

    /// <summary>
    /// One <c>RELIED_ON</c> edge from a standing closure premise to the reviewed decision, as the review reads it: the premise's kind and
    /// state, whether its closed fact was live before the close (<c>prior_invalidated_at</c> is null), the decision revision the close
    /// relied on, and that revision's stored record (null when the decision holds no revision of that number).
    /// </summary>
    internal sealed record RelyingPremise(string Id, string Kind, string State, bool LiveBeforeClose, long? Revision, string? RevisionRecordJson,
        string? Side = null);

    /// <summary>
    /// F04 REOPEN (<c>IdentityReviewRequest.ReopenRelyingCloses</c>, opt-in): the premises a committed revision moves. A premise moves when
    /// it is standing and <c>reopenable</c>, its closed fact was live before the close, and the decision's confirmed target at the revision
    /// the close relied on, read from that revision's immutable record, is not the one <paramref name="next"/> gives it (null for a
    /// revoke). When the relied-on revision's record is missing, the target before this review stands in for it. A premise that relied on
    /// the decision on both sides does not move: both facts move with the decision, so they stay on one identity and the close's premise
    /// still holds (design 53, I3: a moved premise is one whose two sides now go to different identities). Ids in ordinal order.
    /// </summary>
    internal static IReadOnlyList<string> PremisesToReopen(IEnumerable<RelyingPremise> premises, IdentityDecision previous, IdentityDecision next)
    {
        ArgumentNullException.ThrowIfNull(premises);
        var rows = premises.ToList();
        var bothSides = rows.GroupBy(premise => premise.Id, StringComparer.Ordinal)
            .Where(group => group.Select(premise => premise.Side).OfType<string>().Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var targets = new Dictionary<long, string?>();
        string? TargetAt(RelyingPremise premise)
        {
            if (premise.Revision is not { } revision || premise.RevisionRecordJson is null) return previous.ConfirmedEntityId;
            if (!targets.TryGetValue(revision, out var target))
                targets[revision] = target = IdentityDecisionPayload.Decode(premise.RevisionRecordJson).ConfirmedEntityId;
            return target;
        }
        return rows
            .Where(premise => premise is { Kind: "reopenable", State: "standing", LiveBeforeClose: true } && !bothSides.Contains(premise.Id))
            .Where(premise => !string.Equals(TargetAt(premise), next.ConfirmedEntityId, StringComparison.Ordinal))
            .Select(premise => premise.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// F04 REOPEN: in the review's own transaction, after its revision is committed, undoes every close that relied on the link the
    /// revision moved (<see cref="PremisesToReopen"/>, then <see cref="IdentityReviewQueries.ReopenPremises"/>). The premise records
    /// the review's time, actor and operation id. Returns how many closed facts are live again (premises reopened without a note).
    /// </summary>
    private static async Task<int> ReopenRelyingClosesAsync(IAsyncQueryRunner runner, IdentityDecision previous, IdentityDecision next,
        IdentityReviewRequest request, string ownerId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var ownerScope = Scope(ownerId);
        var cursor = await runner.RunAsync(IdentityReviewQueries.StandingPremisesRelyingOn, new
        { decisionId = next.DecisionId, ownerScope, ownerId, limit = MaxRelyingPremises + 1 }).ConfigureAwait(false);
        var rows = await cursor.ToListAsync().ConfigureAwait(false);
        if (rows.Count > MaxRelyingPremises)
            throw new InvalidOperationException("The reviewed decision has more closes relying on it than one review reopens; review it without ReopenRelyingCloses.");
        cancellationToken.ThrowIfCancellationRequested();
        var ids = PremisesToReopen(rows.Select(row => new RelyingPremise(row["id"].As<string>(), row["kind"].As<string>(), row["state"].As<string>(),
            row["liveBefore"].As<bool>(), row["revision"] is long revision ? revision : null, row["recordJson"] as string, row["side"] as string)),
            previous, next);
        if (ids.Count == 0) return 0;
        var reopened = await runner.RunAsync(IdentityReviewQueries.ReopenPremises, new
        {
            ids = ids.ToArray(), ownerScope, ownerId, reopenedAt = now.ToString("O"), actor = request.Actor, operationId = request.OperationId,
        }).ConfigureAwait(false);
        var applied = await reopened.ToListAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return applied.Count(row => row["note"].As<string?>() is null);
    }
}
