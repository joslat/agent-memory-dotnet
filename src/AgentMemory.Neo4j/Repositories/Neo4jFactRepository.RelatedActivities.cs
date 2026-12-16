using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Security;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jFactRepository
{
    // A broad request names no single predicate. Require an initial role and
    // activity in the same statement. Another message needs both a reviewed
    // identity and an independent literal assertion by that user.
    private static bool SupportedActivities(RelatedPersonRoute route, string owner, Fact role, Fact[] facts,
        List<Dictionary<string, object>> proofs)
    {
        if (route.TargetId is not string holder || role.SourceMessageIds is not [var initial] ||
            route.ExpectedRole is not { } expected || !SourceQuoteMetadata.SameWholeQuote(expected.Metadata, role.Metadata) ||
            facts.Length is < 2 or > 8 || facts.Select(f => f.FactId).Distinct().Count() != facts.Length ||
            !IdentityRelationCue.IsPersonalRole(role.Predicate) ||
            !Evidence(role, "Subject", route.SourceId, role.Subject, out _, out var text) ||
            !Evidence(role, "Object", holder, role.Object, out var first, out var introduction) ||
            text != introduction || first.Status != IdentityDecisionKind.New) return false;

        var together = new List<ExtractedFact> { Quoted(role) };
        foreach (var fact in facts)
        {
            if (fact.Subject != role.Object || !PersonQualifier.Action(fact.Predicate, fact.Object) ||
                !Evidence(fact, "Subject", holder, role.Object, out var actor, out var message)) return false;
            if (fact.SourceMessageIds[0] == initial)
            {
                if (actor.DecisionId != first.DecisionId || message != text) return false;
                together.Add(Quoted(fact));
            }
            else if (actor.LatestReview?.Action != IdentityReviewAction.Confirm ||
                message != $"{fact.Subject} {fact.Predicate} {fact.Object}.") return false;
        }
        if (together.Count == 2 && PersonQualifier.TryPriorAssertion(text, role.Object,
                together[1].Predicate, together[1].Object, out var linked) &&
            linked is { } pair && pair.Source == role.Subject && pair.Role == role.Predicate) return true;
        return together.Count > 2 && QuotedRoleHolder.Find(text, together,
            [new ExtractedEntity { Name = role.Subject, Type = "PERSON" }], 0) is { } person &&
            person.Name == role.Object;

        ExtractedFact Quoted(Fact f) => new()
        {
            Subject = f.Subject, Predicate = f.Predicate, Object = f.Object,
            SourceQuoteStart = 0, SourceQuoteEnd = text.Length
        };

        bool Evidence(Fact f, string slot, string entity, string name, out IdentityDecision decision, out string message)
        {
            decision = null!;
            message = "";
            if (proofs.Where(p => p["id"].As<string>() == f.FactId && p["slot"].As<string>() == slot)
                    .ToArray() is not [var proof] || proof["entity"].As<string>() != entity ||
                f.SourceMessageIds is not [var id] || proof["message"].As<string>() != id ||
                f.Metadata.ContainsKey("subject_surface") || f.Metadata.ContainsKey("object_surface")) return false;
            message = proof["text"].As<string>();
            if (message.Length is 0 or > 2048 || !message.EndsWith('.') || InstructionLikeContentDetector.IsMatch(message) ||
                Offset(f, SourceQuoteMetadata.StartKey) != 0 || Offset(f, SourceQuoteMetadata.EndKey) != message.Length)
                return false;
            decision = IdentityDecisionPayload.Decode(proof["payload"].As<string>());
            if (decision.DecisionId != proof["decision"].As<string>() || decision.Version != proof["version"].As<long>() ||
                decision.Observation.OwnerId != owner || decision.Observation.Name != name ||
                decision.Observation.Type != "PERSON" || decision.Context.SourceMessageIds is not [var root] || root != id ||
                decision.Context.Sources is not [var source] || source.SourceId != id || source.Text != message)
                return false;
            if (decision.Status == IdentityDecisionKind.New)
                return decision.Version == 1 && decision.Observation.EntityId == entity;
            return decision.Status == IdentityDecisionKind.Confirmed && decision.ConfirmedEntityId == entity &&
                decision.LatestReview is { Action: IdentityReviewAction.Confirm } review &&
                review.Version == decision.Version && review.CandidateEntityId == entity;
        }

        static int? Offset(Fact f, string key) => f.Metadata.GetValueOrDefault(key) switch
        {
            int value => value,
            JsonElement { ValueKind: JsonValueKind.Number } j when j.TryGetInt32(out var n) => n,
            _ => null
        };
    }
}
