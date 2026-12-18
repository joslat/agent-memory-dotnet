using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jIdentityDecisionRepository
{
    internal sealed record PersonKeyProof(string DecisionId, IdentityCandidateQuery Query, IReadOnlyList<IdentityCandidate> Candidates)
    {
        internal Dictionary<string, object?> Lookup()
        {
            var lookup = Neo4jIdentityEvidenceRepository.ExactParameters(Query);
            lookup["decision"] = DecisionId;
            lookup["expectedVersions"] = Candidates.Select(c => new Dictionary<string, object>
            {
                ["id"] = c.Entity.EntityId, ["name"] = c.Entity.Name,
                ["type"] = c.Entity.Type, ["version"] = c.EvidenceVersion
            }).ToArray();
            return lookup;
        }
    }

    // Only the store's original revalidation and the current owner-scoped
    // policy can authorize this path. Never trust a diagnostic, model
    // attribute, display name or a key first asserted after the decision.
    internal static async Task<PersonKeyProof?> ReadPersonKeyAsync(IAsyncQueryRunner runner, IdentityDecision decision,
        string ownerId, CancellationToken cancellationToken = default)
    {
        if (decision is not { Status: IdentityDecisionKind.Confirmed, Version: 1, ConfirmedEntityId: { } actor,
                Observation.Type: "PERSON", LatestReview: null, ContextualEvidence: null, PendingEntityIds.Count: 0,
                Context.VerifiedKeys.Count: > 0 } || decision.Observation.OwnerId != ownerId ||
            !OriginallyKeyed(decision, actor)) return null;
        var query = Query(decision, includeShared: false);
        if (query.VerifiedKeys.Count == 0) return null;
        var exact = await Neo4jIdentityEvidenceRepository.FindExact(runner, query, cancellationToken).ConfigureAwait(false);
        if (!exact.ExactIdentityLookupComplete) return null;
        var mention = new ExtractedEntity { Name = decision.Observation.Name, Type = "PERSON",
            Description = decision.Observation.Description, Confidence = decision.Observation.Confidence };
        var match = IdentityPolicy.Evaluate(mention, exact.Candidates, decision.Context, decision.Policy,
            MemoryScope.For(ownerId, false));
        return match.Decision == IdentityDecisionKind.Confirmed && match.ConfirmedEntityId == actor &&
            match.Reasons.TryGetValue(actor, out var reason) && reason == "verified_key_equal"
            ? new(decision.DecisionId, query, exact.Candidates) : null;
    }

    private static bool OriginallyKeyed(IdentityDecision decision, string actor)
    {
        try
        {
            using var receipt = JsonDocument.Parse(decision.EvidenceJson, new() { MaxDepth = 16 });
            return receipt.RootElement.TryGetProperty("revalidation", out var check) &&
                check.TryGetProperty("decision", out var status) && status.ValueEquals(nameof(IdentityDecisionKind.Confirmed)) &&
                check.TryGetProperty("confirmedEntityId", out var target) && target.ValueEquals(actor) &&
                check.TryGetProperty("exactLookupComplete", out var complete) && complete.ValueKind == JsonValueKind.True &&
                check.TryGetProperty("reasons", out var reasons) &&
                reasons.TryGetProperty(actor, out var why) && why.ValueEquals("verified_key_equal");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentNullException)
        {
            return false;
        }
    }
}
