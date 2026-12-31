using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgentMemory.Neo4j.Repositories;

/// <summary>
/// The ids of the identity proof schema: a hash of what the node is about, so a replay writes the same node (design 53, section 3.3).
/// Owner import derives them the same way from the imported ids.
/// </summary>
internal static class IdentityProofIds
{
    /// <summary>Hash of the owner's scope, the message, the quote span and the said form.</summary>
    internal static string Mention(string ownerScope, string messageId, int? quoteStart, int? quoteEnd, string saidCanonical) =>
        Hash("mention", ownerScope, messageId, quoteStart?.ToString() ?? "", quoteEnd?.ToString() ?? "", saidCanonical);

    /// <summary>Hash of the decision id, the revision number and the candidate id (<c>new</c> for the new-person hypothesis).</summary>
    internal static string Hypothesis(string decisionId, int revision, string? candidateEntityId) =>
        Hash("hypothesis", decisionId, revision.ToString(), candidateEntityId ?? "new");

    /// <summary>Hash of the owner's scope, the closed fact id and the closing fact id.</summary>
    internal static string ClosurePremise(string ownerScope, string closedFactId, string closingFactId) =>
        Hash("premise", ownerScope, closedFactId, closingFactId);

    private static string Hash(params string[] parts) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(parts))));
}
