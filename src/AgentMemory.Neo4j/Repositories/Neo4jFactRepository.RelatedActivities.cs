using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Security;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jFactRepository
{
    // For a standalone declaration each activity needs its own reference
    // to both endpoints. Otherwise require an initial role and activity
    // in the same statement and verify each later action against them.
    private async Task<bool> SupportedActivitiesAsync(IAsyncQueryRunner runner, RelatedPersonRoute route,
        string owner, Fact role, Fact[] facts, List<Dictionary<string, object>> proofs, DateTimeOffset nowUtc,
        Func<IReadOnlyList<Neo4jIdentityDecisionRepository.PersonKeyProof>, IdentityDecision?, Task<bool>> recheck,
        CancellationToken cancellationToken)
    {
        bool additive = route.ActionScope?.RequireAdditivePair == true;
        // A standalone family declaration has no initial activity. Never
        // count a claim from the introduction as one of the two returns.
        bool declarationPair = additive && route.ActionScope?.AllowFamilyDeclaration == true && facts.Length == 2;
        if (additive && (facts.Length != (declarationPair ? 2 : 3) ||
            facts.Select(f => f.Predicate).Distinct().Count() != (declarationPair ? 1 : 2))) return false;
        var snapshots = new Dictionary<string, string>(StringComparer.Ordinal);
        var qualified = new List<(IdentityDecision Decision, PersonQualifier.RoleReference? Role, Fact Activity)>();
        var messages = new HashSet<string>(StringComparer.Ordinal);
        var directory = new List<Neo4jIdentityDecisionRepository.PersonKeyProof>();
        bool personal = IdentityRelationCue.IsPersonalRole(role.Predicate);
        if (route.TargetId is not string holder || role.SourceMessageIds is not [var initial] ||
            route.ExpectedRole is not { } expected || !SourceQuoteMetadata.SameWholeQuote(expected.Metadata, role.Metadata) ||
            facts.Length is < 1 or > 8 || facts.Select(f => f.FactId).Distinct().Count() != facts.Length ||
            !IdentityRelationCue.CanDescribeKnownPerson(role.Predicate) ||
            !Evidence(role, "Subject", route.SourceId, role.Subject, out var sourceDecision, out var text) ||
            !Evidence(role, "Object", holder, role.Object, out var first, out var introduction) ||
            text != introduction || first.Status != IdentityDecisionKind.New) return false;

        var together = new List<ExtractedFact> { Quoted(role) };
        Fact? prior = null;
        IdentityDecision? correction = null;
        foreach (var fact in facts)
        {
            if (fact.Subject != role.Object || !PersonQualifier.Action(fact.Predicate, fact.Object) ||
                !Evidence(fact, "Subject", holder, role.Object, out var actor, out var message)) return false;
            if (fact.SourceMessageIds[0] == initial)
            {
                if (actor.DecisionId != first.DecisionId || message != text) return false;
                together.Add(Quoted(fact));
                prior = fact;
            }
            else if (snapshots.ContainsKey(actor.DecisionId))
            {
                // Every return must point back to the original introduction.
                // Never use a sibling to establish the actor or the occupation.
                if (!messages.Add(fact.SourceMessageIds[0])) return false;
                var named = Neo4jIdentityDecisionRepository.ReturnedRole(actor, message, fact);
                if (named is null)
                {
                    var description = actor.Diagnostics.Contains(WriterRevision.Receipt)
                        ? WriterRevision.ReadActivity(message, fact.Subject, fact.Predicate, fact.Object)
                        : PersonQualifier.Statement(message, fact.Subject, fact.Predicate, fact.Object);
                    if (!personal || description is not { } cue ||
                        !facts.Any(f => f.SourceMessageIds is [var root] && root == initial &&
                            f.Predicate == cue.Verb && f.Object == cue.Value)) return false;
                }
                qualified.Add((actor, named, fact));
            }
            else if (route.ActionScope?.VerifyReviewedActions == true && actor.LatestReview is null)
            {
                if (!declarationPair && !ReviewedPersonAction.SupportsAssertion(actor, fact, message, true))
                {
                    // A label can only request a supersession check. It cannot
                    // establish either assertion or identify the earlier fact.
                    if (!_checkDirectCorrections || !_requireExplicitSubjectCorrections ||
                        !personal || additive || facts.Length != 1 || route.ActionScope.AllowFamilyDeclaration != true ||
                        !WriterRevision.HasCorrectionLead(message)) return false;
                    correction = actor;
                }
                if (!messages.Add(fact.SourceMessageIds[0]) ||
                    await Neo4jIdentityDecisionRepository.ReadPersonKeyAsync(runner, actor, owner,
                        cancellationToken).ConfigureAwait(false) is not { } proof) return false;
                directory.Add(proof);
            }
            else if (actor.LatestReview?.Action != IdentityReviewAction.Confirm ||
                (route.ActionScope?.VerifyReviewedActions == true
                    ? !ReviewedPersonAction.Supports(actor, fact, message, true)
                    : message != $"{fact.Subject} {fact.Predicate} {fact.Object}.")) return false;
        }
        if (qualified.Count == 0 && !personal) return false;
        // Neither directory match can stand in for the other. Check the
        // two exact assertions in source order, with the live role.
        if (declarationPair && directory.Count == 2)
            return together.Count == 1 && PersonQualifier.DeclaresFamily(text, role.Subject, role.Predicate, role.Object) &&
                await recheck(directory, null).ConfigureAwait(false);
        // Reject plain repetitions before spending reads on live support.
        // Both verification passes still check order against the live graph.
        string? priorId = null, currentId = null;
        if (additive && (qualified.Count != 2 || qualified[0].Decision.DecisionId == qualified[1].Decision.DecisionId ||
            (declarationPair ? together.Count != 1 :
                together.Count != 2 || prior is null || prior.Predicate == qualified[0].Activity.Predicate) ||
            !ReadAddition())) return false;
        if (together.Count == 1)
        {
            if (route.ActionScope?.AllowFamilyDeclaration != true ||
                !PersonQualifier.DeclaresFamily(text, role.Subject, role.Predicate, role.Object)) return false;
            // A review or current directory key can establish the actor
            // independently of the introduction. The loop has checked the
            // later activity against its own source. Recheck both statements
            // and bindings together before returning the single activity.
            if (route.ActionScope.VerifyReviewedActions && personal && !additive &&
                facts.Length == 1 && qualified.Count == 0)
                return await recheck(directory, correction).ConfigureAwait(false);
            if (qualified.Count != facts.Length ||
                qualified.Any(q => q.Role is null || !q.Decision.Diagnostics.Contains(Neo4jIdentityDecisionRepository.QualifiedByDeclaration)))
                return false;
            return await AllSupportedAsync(role, declaration: true).ConfigureAwait(false) &&
                (qualified.Count == 1 || await recheck(directory, null).ConfigureAwait(false) &&
                    await AllSupportedAsync(role, declaration: true).ConfigureAwait(false));
        }
        if (facts.Length < 2) return false;
        if (together.Count == 2)
        {
            var action = together[1];
            if (!PersonQualifier.TryPriorAssertion(text, role.Object, action.Predicate, action.Object, out var linked))
            {
                if (qualified.Count == 0 || qualified.Any(item => item.Role is null)) return false;
                linked = PersonQualifier.DescribedIntroduction(text, role.Object, action.Predicate, action.Object);
            }
            if (linked != (role.Subject, role.Predicate)) return false;
            if (qualified.Count == 0) return directory.Count == 0 || await recheck(directory, null).ConfigureAwait(false);
            if (prior is null || qualified.Count != facts.Length - 1) return false;
            if (!await AllSupportedAsync(prior, declaration: false).ConfigureAwait(false)) return false;
            if (qualified.Count == 1) return true;
            // The final group read also needs the person checks. A competing
            // organization or an edit to a candidate is not a fact revision.
            return await recheck(directory, null).ConfigureAwait(false) && await AllSupportedAsync(prior, declaration: false).ConfigureAwait(false);
        }
        return qualified.Count == 0 && together.Count > 2 && QuotedRoleHolder.Find(text, together,
            [new ExtractedEntity { Name = role.Subject, Type = "PERSON" }], 0) is { } person &&
            person.Name == role.Object && (directory.Count == 0 || await recheck(directory, null).ConfigureAwait(false));

        async Task<bool> AllSupportedAsync(Fact evidence, bool declaration)
        {
            if (!await Neo4jIdentityDecisionRepository.SupportsQualifiedActivitiesAsync(runner, owner, qualified,
                    snapshots, role, sourceDecision, first, evidence, text, nowUtc, declaration, additive,
                    cancellationToken).ConfigureAwait(false)) return false;
            if (!additive) return true;
            cancellationToken.ThrowIfCancellationRequested();
            var cursor = await runner.RunAsync(SubjectReplacementQueries.ConsecutiveActivities,
                new { priorId, currentId, introId = initial, ownerId = owner, now = nowUtc.ToString("O") }).ConfigureAwait(false);
            return (await cursor.SingleAsync().ConfigureAwait(false))["adjacent"].As<bool>();
        }

        bool ReadAddition()
        {
            // Receipt order is unrelated to message order. Read the connector
            // in the actual cited statement, then prove that order in the store.
            var firstAction = qualified[0].Activity;
            if (MemoryRelationCardinality.IsSingleValued(firstAction.Predicate) ||
                MemoryTripleCanonicalizer.CanonicalValue(firstAction.Object) ==
                    MemoryTripleCanonicalizer.CanonicalValue(qualified[1].Activity.Object)) return false;
            foreach (var (decision, named, action) in qualified)
            {
                if (named is not { Previous: false, Reciprocal: false, Resumed: false, Prior: null } ||
                    named.Source != role.Subject || named.Role != role.Predicate ||
                    action.Predicate != firstAction.Predicate || PersonQualifier.IncludesModifier(action.Object) ||
                    PersonQualifier.UncertainAction(action.Predicate, action.Object) ||
                    Neo4jIdentityDecisionRepository.ReadContextualSnapshots(decision, out var receipt) is null ||
                    receipt is not { Reassertion: null } ||
                    PersonQualifier.CurrentStatement(decision.Context) is not { } statement ||
                    named.SubjectEnd < 1 || named.SubjectEnd >= statement.Text.Length) return false;
                // A complete typed citation can establish the earlier
                // activity. Only a separate explicit "also" can add to it.
                if (named.ClauseEnd > 0)
                {
                    if (receipt.Revision is not null || receipt.ByRole != named ||
                        !named.Matches(statement.Text, action.Subject, action.Predicate, action.Object)) return false;
                    priorId = statement.SourceId;
                    continue;
                }
                var suffix = statement.Text[named.SubjectEnd..];
                var claim = $" {action.Predicate} {action.Object}.";
                if (suffix == claim && receipt.Revision is null) priorId = statement.SourceId;
                else if (suffix == " also" + claim && (receipt.Revision is null ||
                    receipt.Revision is { IdentityOnlyAddition: true } revision &&
                    qualified.Any(q => q.Activity.FactId == revision.PriorId && q.Activity.FactId != action.FactId)))
                    currentId = statement.SourceId;
                else return false;
            }
            return priorId is not null && currentId is not null;
        }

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
                Offset(f, SourceQuoteMetadata.EndKey) != message.Length)
                return false;
            decision = IdentityDecisionPayload.Decode(proof["payload"].As<string>());
            if (decision.DecisionId != proof["decision"].As<string>() || decision.Version != proof["version"].As<long>() ||
                proof["binding"] is not string binding ||
                binding != Neo4jIdentityDecisionRepository.BindingId(decision.DecisionId, f.FactId, slot) ||
                decision.Observation.OwnerId != owner || decision.Observation.Name != name ||
                decision.Observation.Type != "PERSON" || decision.Context.SourceMessageIds is not [var root] || root != id ||
                decision.Observation.SourceMessageIds is not [var observed] || observed != id ||
                PersonQualifier.CurrentStatement(decision.Context) is not { } source ||
                source.SourceId != id || source.Text != message)
                return false;
            // Read-only turns in an original observation are not a later
            // confirmation. The statement itself must still prove both
            // endpoints and the complete activity from this one root.
            bool whole = Offset(f, SourceQuoteMetadata.StartKey) == 0;
            if (decision.Status == IdentityDecisionKind.New)
                return whole && id == initial && decision.Version == 1 && decision.Observation.EntityId == entity;
            // An explicit review identifies the actor of the single target.
            // Earlier read-only turns are not automatic identity receipts.
            // CurrentStatement and ReviewedPersonAction.Supports must both
            // use the same live target.
            bool independent = route.ActionScope?.VerifyReviewedActions == true && f != role && id != initial &&
                decision.ContextualEvidence is null && (decision.LatestReview?.Action == IdentityReviewAction.Confirm ||
                    decision is { LatestReview: null, Version: 1, Context.VerifiedKeys.Count: > 0 });
            if (decision.Context.Sources.Count != 1 && !independent)
            {
                if (f == role || id == initial || proof["later"] is not true ||
                    decision.Status != IdentityDecisionKind.Confirmed || decision.ConfirmedEntityId != entity ||
                    proof["snapshot"] is not string hash) return false;
                // SupportsQualifiedActivityAsync checks the exact start from
                // the typed receipt. All other cases require a whole quote.
                return snapshots.TryAdd(decision.DecisionId, hash);
            }
            if (route.ActionScope?.VerifyReviewedActions == true && id != initial && proof["later"] is not true) return false;
            if (independent && decision.LatestReview is null)
                return whole && decision.Status == IdentityDecisionKind.Confirmed && decision.ConfirmedEntityId == entity;
            return whole && decision.Status == IdentityDecisionKind.Confirmed && decision.ConfirmedEntityId == entity &&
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
