using System.Security.Cryptography;
using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jIdentityDecisionRepository
{
    internal const string QualifiedByPrevious = "person_qualified_by_previous_role";
    internal sealed record PreviousRequest(string Name, string Role, string Later,
        PreviousPersonRole.Withdrawal? Prior = null, bool RequireLive = false);
    internal sealed record PreviousEndpoint(string Source, string RoleId, string Earlier, string Context);

    internal static async Task<bool> CheckLockedWithdrawalAsync(IAsyncQueryRunner runner, string ownerId,
        IdentityDecision decision, string priorId, DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        decision.Context.Sources is [var current, var original] &&
        ReadContextualSnapshots(decision, out var proof) is not null &&
        proof is { Declaration: true, ByRole: { Previous: true, Prior: { } prior } role, Revision.Correction: true } &&
        prior.FactId == priorId && await MatchesPreviousAsync(runner, ownerId, decision.Observation.Name,
            current.SourceId, role, proof.FactId, original.SourceId, nowUtc, cancellationToken).ConfigureAwait(false);

    // Return only candidate endpoints. The role and the activity still need
    // independent live proof from that exact earlier statement.
    internal static async Task<Dictionary<int, PreviousEndpoint>> PreviousRolesAsync(IAsyncQueryRunner runner,
        string ownerId, IReadOnlyList<PreviousRequest> requests, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        if (requests.Count is 0 or > 64) return [];
        cancellationToken.ThrowIfCancellationRequested();
        var result = new Dictionary<int, PreviousEndpoint>();
        var direct = requests.Select((r, index) => new
            {
                index, name = r.Name, role = r.Role, later = r.Later,
                key = MemoryTripleCanonicalizer.CanonicalValue(r.Name), roles = IdentityRelationCue.RoleSpellings(r.Role)
            }).Where(item => requests[item.index].Prior is null).ToArray();
        if (direct.Length != requests.Count)
            await CheckWithdrawalsAsync(runner, ownerId, requests, nowUtc, result, cancellationToken).ConfigureAwait(false);
        if (direct.Length == 0) return result;
        var cursor = await runner.RunAsync(IdentityDecisionQueries.PreviousRoles, new
        {
            ownerId, now = nowUtc.ToString("O"), items = direct
        }).ConfigureAwait(false);
        while (await cursor.FetchAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = cursor.Current;
            int index = row["position"].As<int>();
            string context = Convert.ToHexString(SHA256.HashData(IdentityDecisionPayload.Serialize(new
            {
                conversation = row["conversation"].As<string>(), session = row["session"].As<string>()
            })));
            if (index < 0 || index >= requests.Count ||
                !result.TryAdd(index, new(row["source"].As<string>(), row["roleId"].As<string>(),
                    row["earlier"].As<string>(), context)))
                return [];
        }
        return result;
    }

    // The return must already identify the actor. At least one of the
    // return and the correction must independently confirm the source.
    private static async Task CheckWithdrawalsAsync(IAsyncQueryRunner runner, string ownerId,
        IReadOnlyList<PreviousRequest> requests, DateTimeOffset nowUtc, Dictionary<int, PreviousEndpoint> result,
        CancellationToken cancellationToken)
    {
        var items = requests.Select((r, index) => new { r, index }).Where(i => i.r.Prior is not null)
            .Select(i => new
            {
                i.index, name = i.r.Name, role = i.r.Role, later = i.r.Later,
                key = MemoryTripleCanonicalizer.CanonicalValue(i.r.Name),
                roles = i.r.Prior!.UsesEarlierRole ? IdentityRelationCue.PersonRoleSpellings() : IdentityRelationCue.RoleSpellings(i.r.Role),
                verb = i.r.Prior!.Predicate, old = i.r.Prior.Value, replacement = i.r.Prior.Replacement,
                requireLive = i.r.RequireLive
            }).ToArray();
        var cursor = await runner.RunAsync(IdentityDecisionQueries.PreviousRoleCorrections, new
        {
            ownerId, ownerScope = Scope(ownerId), now = nowUtc.ToString("O"), items
        }).ConfigureAwait(false);
        var rows = await cursor.ToListAsync().ConfigureAwait(false);
        if (rows.Count > items.Length) return;
        var references = new List<NamedReference>();
        var validated = new List<(int Position, PreviousEndpoint Endpoint)>();
        foreach (var group in rows.GroupBy(r => r["position"].As<int>()))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (group.Key < 0 || group.Key >= requests.Count || group.ToArray() is not [var row]) continue;
            var request = requests[group.Key];
            if (request.Prior is not { } prior || row["factId"] as string != prior.FactId ||
                row["citation"] is not string json || row["payload"] is not string payload) continue;
            try
            {
                var d = IdentityDecisionPayload.Decode(payload);
                if (d is not { Status: IdentityDecisionKind.Confirmed, Version: 1, LatestReview: null,
                        Observation: { Type: "PERSON", SourceMessageIds: [var root] },
                        Context.Sources: [var statement, var original] } ||
                    d.Observation.OwnerId != ownerId || d.Observation.Name != request.Name ||
                    d.DecisionId != row["decision"] as string || d.ConfirmedEntityId != row["actor"] as string ||
                    root != row["middle"] as string || root != statement.SourceId || statement.Text != row["statement"] as string ||
                    original.SourceId != row["earlier"] as string || original.Text != row["declaration"] as string ||
                    row["binding"] as string != BindingId(d.DecisionId, prior.FactId, "Subject") ||
                    !SourceQuoteMetadata.MatchesRange(Neo4jRecordMapper.DeserializeMetadata(json), 0, statement.Text.Length) ||
                    ReadContextualSnapshots(d, out var proof) is not { } snapshots ||
                    proof is not { Declaration: true, Revision: null, Introduction: { } link,
                        ByRole: { Reciprocal: false, Prior: null, ClauseEnd: 0 } named } ||
                    named.Source != row["source"] as string || named.Role != request.Role ||
                    named.Predicate != prior.Predicate || named.Value != row["oldValue"] as string ||
                    prior.Value is not null && named.Value != prior.Value ||
                    link.FactId != row["roleId"] as string || link.SourceEntityId != row["origin"] as string ||
                    link.SourceDecisionId != row["sourceDecision"] as string || proof.DecisionId != row["holderDecision"] as string)
                    continue;
                // Naming the old object cannot compensate for missing
                // identity evidence or a changed assertion.
                if (d.ConfirmedEntityId is not { } holder || !snapshots.TryGetValue(holder, out var snapshot) ||
                    snapshot != row["snapshot"] as string || named.Value == prior.Replacement ||
                    PersonQualifier.IncludesModifier(named.Value) || !PersonQualifier.Action(named.Predicate, named.Value) ||
                    PersonQualifier.UncertainAction(named.Predicate, named.Value)) continue;
                // An actor-only contrast needs an independently anchored
                // preceding assertion. Never chain two implicit references.
                if (prior.UsesEarlierRole && (named.Previous || prior.Value is null ||
                    !IdentityRelationCue.IsFamilyRole(named.Role) ||
                    PreviousPersonRole.ReadCorrection(row["correction"].As<string>(), request.Name,
                        prior.Predicate, prior.Replacement, prior.FactId, allowContrast: true)?.Prior != prior)) continue;
                var sourceStatement = statement;
                if (named.Previous)
                {
                    string previous = Convert.ToHexString(SHA256.HashData(IdentityDecisionPayload.Serialize(new
                    {
                        conversation = row["conversation"].As<string>(), session = row["session"].As<string>()
                    })));
                    if (named.PreviousContext != previous) continue;
                    if (!named.Resumed)
                    {
                        // The verified return named only the actor. Require the
                        // correction itself to identify the original source and
                        // role. An old value can never identify that source.
                        string correction = row["correction"].As<string>();
                        if (prior.Value is not null || PreviousPersonRole.ReadSameRelative(statement.Text,
                                request.Name, prior.Predicate, named.Value)?.Role != named.Role ||
                            PreviousPersonRole.ReadNamedStatement(correction,
                                request.Name, prior.Predicate, prior.Replacement) is not { } explicitRole ||
                            explicitRole.RepeatedSource != named.Source || explicitRole.Role != named.Role) continue;
                        sourceStatement = new() { SourceId = request.Later, Text = correction };
                    }
                }
                string context = Convert.ToHexString(SHA256.HashData(IdentityDecisionPayload.Serialize(new
                {
                    conversation = row["conversation"].As<string>(), session = row["session"].As<string>(),
                    times = row["times"].As<List<string>>(), root, statement.Text, d.DecisionId,
                    correction = row["correction"].As<string>()
                })));
                references.Add(new(named.Source, link.SourceEntityId, sourceStatement));
                validated.Add((group.Key, new(named.Source, link.FactId, original.SourceId, context)));
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { continue; }
        }
        var current = await CurrentDeclarationReferencesAsync(runner, ownerId, references, cancellationToken).ConfigureAwait(false);
        foreach (int i in current) result.Add(validated[i].Position, validated[i].Endpoint);
    }
}
