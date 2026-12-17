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
    internal sealed record ReciprocalReference(PersonQualifier.RoleReference Cue, string RoleId,
        string SourceId, string Actor, string ActorId, IdentitySourceFragment Statement, string Earlier);

    internal static async Task<HashSet<int>> CurrentReferencesAsync(IAsyncQueryRunner runner, string ownerId,
        DateTimeOffset nowUtc, IReadOnlyList<ReciprocalReference> checks, CancellationToken cancellationToken)
    {
        if (checks.Count is 0 or > 64) return [];
        cancellationToken.ThrowIfCancellationRequested();
        // Check the whole page once for the batch. A new namesake can make
        // either endpoint ambiguous after a successful write.
        var names = await runner.RunAsync(PersonDetailQueries.NamesPage,
            new { limit = PersonMentions.MaxPeopleRead, hasOwner = true, ownerId, includeShared = false }).ConfigureAwait(false);
        var page = await names.SingleAsync().ConfigureAwait(false);
        if (page["reached"].As<bool>()) return [];
        var owners = new Dictionary<string, string?>(StringComparer.Ordinal);
        var surfaces = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var person in page["rows"].As<List<Dictionary<string, object>>>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!person["complete"].As<bool>()) return [];
            var id = person["id"].As<string>();
            var aliases = person["surfaces"].As<List<string>>();
            if (!surfaces.TryAdd(id, aliases.Select(s => MemoryTripleCanonicalizer.CanonicalValue(s)).ToArray())) return [];
            foreach (var alias in aliases)
                if (PersonMentions.Key(alias) is { } key && !owners.TryAdd(key, id) && owners[key] != id)
                    owners[key] = null;
        }
        bool Unique(string name, string id) => PersonMentions.Key(name) is { } key && owners.GetValueOrDefault(key) == id;
        var items = checks.Select((item, index) => (item, index))
            .Where(p => p.item.SourceId != p.item.ActorId && Unique(p.item.Actor, p.item.ActorId) &&
                Unique(p.item.Cue.Source, p.item.SourceId))
            .Select(p => new
            {
                p.index, reference = p.item.Cue.CounterpartDecisionId, role = p.item.RoleId, earlier = p.item.Earlier,
                later = p.item.Statement.SourceId, actor = p.item.Actor, source = p.item.Cue.Source,
                sources = surfaces[p.item.SourceId], actors = surfaces[p.item.ActorId],
                roles = p.item.Cue.PriorSpellings(), spoken = IdentityRelationCue.RoleSpellings(p.item.Cue.Role)
            }).ToArray();
        if (items.Length == 0) return [];
        var cursor = await runner.RunAsync(IdentityDecisionQueries.ReciprocalReferences, new
        {
            ownerId, ownerScope = Scope(ownerId), now = nowUtc.ToString("O"), items
        }).ConfigureAwait(false);
        var rows = await cursor.ToListAsync().ConfigureAwait(false);
        if (rows.Count > checks.Count) return [];
        var verified = new HashSet<int>();
        foreach (var group in rows.GroupBy(row => row["position"].As<int>()))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (group.Key < 0 || group.Key >= checks.Count || group.ToArray() is not [var row]) continue;
            var item = checks[group.Key];
            IdentityDecision d;
            try { d = IdentityDecisionPayload.Decode(row["payload"].As<string>()); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { continue; }
            if (MatchesFullName(d, ownerId, item.Cue.CounterpartDecisionId, item.SourceId, item.Cue.Source, item.Statement))
                verified.Add(group.Key);
        }
        return verified;
    }

    private static bool MatchesFullName(IdentityDecision d, string ownerId, string? decisionId, string sourceId,
        string name, IdentitySourceFragment statement) =>
        d is { Status: IdentityDecisionKind.Confirmed, Version: 1, LatestReview: null,
            PendingEntityIds.Count: 0, Observation: { Type: "PERSON", SourceMessageIds: [var root] } } &&
        d.DecisionId == decisionId && d.ConfirmedEntityId == sourceId &&
        d.Observation.OwnerId == ownerId && d.Observation.Name == name &&
        d.Diagnostics.Contains("writer_reference_confirmed") && d.Diagnostics.Contains("writer_reference_full_name") &&
        root == statement.SourceId && PersonQualifier.CurrentStatement(d.Context) is { } current &&
        current.SourceId == root && current.Text == statement.Text;
}
