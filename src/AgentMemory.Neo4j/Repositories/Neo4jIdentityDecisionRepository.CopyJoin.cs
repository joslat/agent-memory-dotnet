using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jIdentityDecisionRepository
{
    // Entities read, and named in one record scan, per call: the evidence read takes at most MaxHeldRecordEntities.
    private const int CopyJoinChunk = 256;

    public Task<IReadOnlyList<LiveIdentity>> ListLiveIdentitiesAsync(string ownerId, IReadOnlyCollection<string> types,
        CancellationToken cancellationToken = default) => ListLiveIdentitiesCoreAsync(ownerId, types, everyone: false, pendingAreIdentities: false, cancellationToken);

    public Task<IReadOnlyList<LiveIdentity>> ListLiveIdentitiesWithEvidenceAsync(string ownerId, IReadOnlyCollection<string> types,
        CancellationToken cancellationToken = default) => ListLiveIdentitiesCoreAsync(ownerId, types, everyone: true, pendingAreIdentities: false, cancellationToken);

    public Task<IReadOnlyList<LiveIdentity>> ListLiveIdentitiesWithEvidenceIncludingPendingAsync(string ownerId, IReadOnlyCollection<string> types,
        CancellationToken cancellationToken = default) => ListLiveIdentitiesCoreAsync(ownerId, types, everyone: true, pendingAreIdentities: true,
        cancellationToken);

    public Task<IReadOnlyList<LiveIdentity>> ListLiveIdentitiesIncludingPendingAsync(string ownerId, IReadOnlyCollection<string> types,
        CancellationToken cancellationToken = default) => ListLiveIdentitiesCoreAsync(ownerId, types, everyone: false, pendingAreIdentities: true,
        cancellationToken);

    // everyone: evidence and vetoes for every live identity (the new-person review); otherwise only for the entities that can be
    // one side of a copy-join pair (the copy join's own read). pendingAreIdentities: a Pending decision's observation is an
    // identity (COPY-JOIN-PENDING); a Confirmed decision's observation is always a shadow.

    private async Task<IReadOnlyList<LiveIdentity>> ListLiveIdentitiesCoreAsync(string ownerId, IReadOnlyCollection<string> types, bool everyone,
        bool pendingAreIdentities, CancellationToken cancellationToken)
    {
        Check(cancellationToken); Text(ownerId);
        ArgumentNullException.ThrowIfNull(types);
        var wanted = types.Where(type => !string.IsNullOrWhiteSpace(type)).Distinct(StringComparer.Ordinal).ToArray();
        if (!IsEnabled || wanted.Length == 0) return [];
        var rows = await tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(IdentityDecisionQueries.LiveEntities,
                new Dictionary<string, object?> { ["ownerId"] = ownerId, ["types"] = wanted }).ConfigureAwait(false);
            var read = await cursor.ToListAsync().ConfigureAwait(false);
            return read.Select(row => new LiveRow(row["id"].As<string>(), row["type"].As<string>(), row["name"].As<string>() ?? "",
                row["canonicalName"].As<string>() ?? "", row["aliases"].As<List<string>>(),
                Neo4jDateTimeHelper.ReadDateTimeOffset(row["createdAt"]), row["observationKey"].As<string?>())).ToList();
        }, cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0) return [];

        // Shadows, through the decisions' (owner_scope, identity_observation_key) index: an entity that is the observation of a
        // Confirmed or Pending decision is not an identity.
        var shadows = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chunk in rows.Where(row => !string.IsNullOrEmpty(row.ObservationKey)).Chunk(CopyJoinChunk))
        {
            var byKey = chunk.GroupBy(row => row.ObservationKey!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(row => row.Id).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
            var records = await tx.ReadAsync(async runner =>
            {
                var cursor = await runner.RunAsync(IdentityDecisionQueries.ObservationDecisions,
                    new Dictionary<string, object?> { ["ownerScope"] = Scope(ownerId), ["keys"] = byKey.Keys.ToArray() }).ConfigureAwait(false);
                return (await cursor.ToListAsync().ConfigureAwait(false)).Select(row => row["recordJson"].As<string>()).ToList();
            }, cancellationToken).ConfigureAwait(false);
            foreach (var record in records)
            {
                var decision = IdentityDecisionPayload.Decode(record);
                if (!string.Equals(decision.Observation.OwnerId, ownerId, StringComparison.Ordinal)) continue;
                if ((decision.Status is IdentityDecisionKind.Confirmed || (!pendingAreIdentities && decision.Status is IdentityDecisionKind.Pending))
                    && decision.Observation.EntityId is { } observed
                    && byKey.TryGetValue(decision.ObservationKey, out var ids) && ids.Contains(observed))
                    shadows.Add(observed);
            }
        }
        var live = rows.Where(row => !shadows.Contains(row.Id)).OrderBy(row => row.CreatedAt).ThenBy(row => row.Id, StringComparer.Ordinal).ToList();
        if (live.Count == 0) return [];

        // Only an entity that can be one side of a pair needs its evidence and its vetoes: a copy (every name one word) whose word
        // starts some other name, or a holder whose first word is some copy's name. The rest are returned without them.
        var namesOf = live.ToDictionary(row => row.Id, row => new[] { row.Name, row.CanonicalName }.Concat(row.Aliases)
            .Select(CopyJoinPass.Canonical).Where(name => name.Length > 0).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        var firstWords = namesOf.Values.SelectMany(names => names).Where(name => name.Contains(' ')).Select(name => name[..name.IndexOf(' ')]).ToHashSet(StringComparer.Ordinal);
        var copyWords = namesOf.Values.Where(names => names.Count > 0 && names.All(name => !name.Contains(' '))).SelectMany(names => names).ToHashSet(StringComparer.Ordinal);
        var members = everyone ? live.Select(row => row.Id).ToArray() : live.Where(row => namesOf[row.Id] is var names && (names.Count > 0 && names.All(name => !name.Contains(' ')) && names.Overlaps(firstWords)
            || names.Any(name => name.Contains(' ') && copyWords.Contains(name[..name.IndexOf(' ')])))).Select(row => row.Id).ToArray();

        // Vetoes: the decisions whose stored record names a member (its own observation's, one confirmed to it, one that
        // rejected it); status and rejected candidates live in the record only.
        var vetoes = live.ToDictionary(row => row.Id, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chunk in members.Chunk(CopyJoinChunk))
        {
            var records = await tx.ReadAsync(async runner =>
            {
                var cursor = await runner.RunAsync(IdentityDecisionQueries.LiveDecisions,
                    new Dictionary<string, object?> { ["ownerScope"] = Scope(ownerId), ["ids"] = chunk }).ConfigureAwait(false);
                return (await cursor.ToListAsync().ConfigureAwait(false)).Select(row => row["recordJson"].As<string>()).ToList();
            }, cancellationToken).ConfigureAwait(false);
            foreach (var record in records)
            {
                var decision = IdentityDecisionPayload.Decode(record);
                if (!string.Equals(decision.Observation.OwnerId, ownerId, StringComparison.Ordinal) || !seen.Add(decision.DecisionId)) continue;
                var observed = decision.Observation.EntityId;
                // The identity of a decision is its confirmed target, else its own observation.
                var identity = decision.Status == IdentityDecisionKind.Confirmed && decision.ConfirmedEntityId is { } target ? target : observed;
                if (!vetoes.TryGetValue(identity, out var set)) continue;
                foreach (var id in RejectedBy(decision)) set.Add(id);
            }
        }
        var evidence = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var chunk in members.Chunk(CopyJoinChunk))
            foreach (var pair in await GetEntityEvidenceMessageIdsAsync(chunk, ownerId, cancellationToken).ConfigureAwait(false))
                evidence[pair.Key] = pair.Value;

        // Refused-reference records: words said in a message that is evidence for the entity, refused as its name.
        var messages = evidence.Values.SelectMany(ids => ids).Distinct(StringComparer.Ordinal).ToArray();
        var refusals = new List<(string Said, string[] Sources, string[] Candidates)>();
        foreach (var chunk in messages.Chunk(CopyJoinChunk * 8))
        {
            var found = await tx.ReadAsync(async runner =>
            {
                var cursor = await runner.RunAsync(UnresolvedMentionQueries.RefusalsInMessages,
                    new Dictionary<string, object?> { ["ownerId"] = ownerId, ["messageIds"] = chunk }).ConfigureAwait(false);
                return (await cursor.ToListAsync().ConfigureAwait(false)).Select(row => (CopyJoinPass.Canonical(row["saidCanonical"].As<string>()),
                    row["sourceIds"].As<List<string>>().ToArray(), row["candidateIds"].As<List<string>>().ToArray())).ToList();
            }, cancellationToken).ConfigureAwait(false);
            refusals.AddRange(found);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return live.Select(row =>
        {
            var own = evidence.TryGetValue(row.Id, out var ids) ? ids : [];
            var names = namesOf[row.Id];
            var vetoed = vetoes[row.Id];
            foreach (var refusal in refusals)
                if (names.Contains(refusal.Said) && refusal.Sources.Any(own.Contains)) vetoed.UnionWith(refusal.Candidates);
            vetoed.Remove(row.Id);
            return new LiveIdentity(row.Id, row.Type, row.Name, row.Aliases, row.CreatedAt, own, vetoed.Order(StringComparer.Ordinal).ToList());
        }).ToList();
    }

    public async Task RecordCopyJoinAsync(string ownerId, string copyEntityId, string holderEntityId, string answer,
        CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Text(ownerId); Text(copyEntityId); Text(holderEntityId);
        if (answer is not ("joining" or "joined" or "join refused"))
            throw new ArgumentException("A copy join's answer is joining, joined or join refused.", nameof(answer));
        if (!IsEnabled) return;
        await tx.WriteAsync(async runner =>
        {
            var cursor = await runner.RunAsync(IdentityDecisionQueries.RecordCopyJoin,
                new Dictionary<string, object?> { ["ownerId"] = ownerId, ["copyId"] = copyEntityId, ["holderId"] = holderEntityId, ["answer"] = answer }).ConfigureAwait(false);
            await cursor.ConsumeAsync().ConfigureAwait(false);
            return 0;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task MoveCopyEvidenceAsync(string ownerId, string copyEntityId, string survivorEntityId,
        IReadOnlyCollection<string> evidenceMessageIds, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Text(ownerId); Text(copyEntityId); Text(survivorEntityId);
        ArgumentNullException.ThrowIfNull(evidenceMessageIds);
        if (!IsEnabled) return;
        var ids = evidenceMessageIds.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToArray();
        await tx.WriteAsync(async runner =>
        {
            var cursor = await runner.RunAsync(IdentityDecisionQueries.MoveCopyEvidence, new Dictionary<string, object?>
            { ["ownerId"] = ownerId, ["copyId"] = copyEntityId, ["survivorId"] = survivorEntityId, ["messageIds"] = ids }).ConfigureAwait(false);
            await cursor.ConsumeAsync().ConfigureAwait(false);
            return 0;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The candidates a decision's record says are not its identity: its receipt's rejected ids and a reviewer's rejection.</summary>
    private static IEnumerable<string> RejectedBy(IdentityDecision decision)
    {
        var rejected = new List<string>();
        try
        {
            using var receipt = JsonDocument.Parse(decision.EvidenceJson, new() { MaxDepth = 16 });
            if (receipt.RootElement.ValueKind == JsonValueKind.Object &&
                receipt.RootElement.TryGetProperty("revalidation", out var revalidation) && revalidation.ValueKind == JsonValueKind.Object &&
                revalidation.TryGetProperty("rejectedEntityIds", out var ids) && ids.ValueKind == JsonValueKind.Array)
                rejected.AddRange(ids.EnumerateArray().Where(id => id.ValueKind == JsonValueKind.String).Select(id => id.GetString()!));
        }
        catch (JsonException) { /* A receipt that does not parse names no veto. */ }
        if (decision.LatestReview is { Action: IdentityReviewAction.Reject, CandidateEntityId: { } candidate }) rejected.Add(candidate);
        return rejected;
    }

    private sealed record LiveRow(string Id, string Type, string Name, string CanonicalName, IReadOnlyList<string> Aliases, DateTimeOffset CreatedAt,
        string? ObservationKey);
}
