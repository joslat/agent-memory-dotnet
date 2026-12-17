using System.Security.Cryptography;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jIdentityDecisionRepository
{
    internal const string QualifiedByPrevious = "person_qualified_by_previous_role";
    internal sealed record PreviousRequest(string Name, string Role, string Later);
    internal sealed record PreviousEndpoint(string Source, string RoleId, string Earlier, string Context);

    // Return only candidate endpoints. The role and the activity still need
    // independent live proof from that exact earlier statement.
    internal static async Task<Dictionary<int, PreviousEndpoint>> PreviousRolesAsync(IAsyncQueryRunner runner,
        string ownerId, IReadOnlyList<PreviousRequest> requests, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        if (requests.Count is 0 or > 64) return [];
        cancellationToken.ThrowIfCancellationRequested();
        var cursor = await runner.RunAsync(IdentityDecisionQueries.PreviousRoles, new
        {
            ownerId, now = nowUtc.ToString("O"),
            items = requests.Select((r, index) => new
            {
                index, name = r.Name, role = r.Role, later = r.Later,
                key = MemoryTripleCanonicalizer.CanonicalValue(r.Name), roles = IdentityRelationCue.RoleSpellings(r.Role)
            }).ToArray()
        }).ConfigureAwait(false);
        var result = new Dictionary<int, PreviousEndpoint>();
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
}
