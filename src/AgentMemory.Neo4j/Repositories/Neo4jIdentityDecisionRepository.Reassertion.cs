using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jIdentityDecisionRepository : IRepeatedRoleStore
{
    public Task<RecordedRole?> CheckRoleReplayAsync(string ownerId, IReadOnlyList<string> sourceIds,
        ExtractedFact? unconfirmedRole, RoleCollision? collision, CancellationToken cancellationToken = default)
    {
        if (!HasActiveWriteTransaction) throw new InvalidOperationException("The repeat check must run inside ingestion.");
        return tx.WriteAsync<RecordedRole?>(async runner =>
        {
            var cursor = await runner.RunAsync(IdentityDecisionQueries.RoleReceiptForMessages,
                new { ownerId, ownerScope = Scope(ownerId), sourceIds }).ConfigureAwait(false);
            int count = 0;
            while (await cursor.FetchAsync().ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++count > 16) throw new InvalidOperationException("Too many candidate role receipts to check.");
                var previous = IdentityDecisionPayload.Decode(cursor.Current["payload"].As<string>());
                using var receipt = System.Text.Json.JsonDocument.Parse(previous.EvidenceJson);
                if (receipt.RootElement.TryGetProperty("repeatedRole", out _))
                    throw new InvalidOperationException("A repeated role requires the original two operations on replay.");
            }
            var receipts = await runner.RunAsync(CompetingRoleQueries.Receipt,
                new { ownerId, sourceIds }).ConfigureAwait(false);
            var existing = await receipts.ToListAsync().ConfigureAwait(false);
            if (existing.Count > 1 || existing.Count != 0 && collision is null)
                throw new InvalidOperationException("A competing role requires the original two operations on replay.");
            unconfirmedRole ??= collision?.Role;
            if (unconfirmedRole is null) return null;
            cancellationToken.ThrowIfCancellationRequested();
            var roles = await runner.RunAsync(IdentityDecisionQueries.LockRepeatedRoleState, new
            {
                ownerId, subjectKey = MemoryTripleCanonicalizer.CanonicalValue(unconfirmedRole.Subject),
                predicateKey = MemoryTripleCanonicalizer.Canonical(unconfirmedRole.Predicate),
                objectKey = MemoryTripleCanonicalizer.CanonicalValue(unconfirmedRole.Object)
            }).ConfigureAwait(false);
            var rows = await roles.ToListAsync().ConfigureAwait(false);
            if (rows.Count > 1 || rows.Any(row => row["active"] is not true))
                throw new InvalidOperationException("A repeated role cannot reopen a closed relationship.");
            if (existing.Count > 0 && rows.Count == 0)
                throw new InvalidOperationException("The original relationship for this claim is unavailable.");
            if (collision is null || rows.Count == 0) return null;
            return await StoreCompetitionAsync(runner, ownerId, collision, existing.SingleOrDefault(),
                rows[0]["factId"].As<string>(), cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    public Task<(IdentityDecision Decision, RecordedRole? Recorded)> SaveRepeatedRoleAsync(
        IdentityDecisionWrite request, PersonQualifier cue, string ownerId, CancellationToken cancellationToken = default)
    {
        if (!HasActiveWriteTransaction || request.IncludeShared || cue.Reassertion is null || cue.RequiredSourceId is null)
            throw new InvalidOperationException("A repeated role requires an atomic owner-only ingestion.");
        return SaveWithOutcomeAsync(request, ownerId, cue, cancellationToken);
    }

    // The later statement can only corroborate an introduction already proven
    // by ReadRoleSupportAsync. It cannot grant an extra Object binding.
    private static async Task<bool> CheckReassertionAsync(IAsyncQueryRunner runner, IdentityDecision actor, Support proof,
        CancellationToken cancellationToken)
    {
        if (actor is not { Version: 1, LatestReview: null, Observation.OwnerId: { } ownerId,
                Context.Sources: [var current, var prior] } ||
            proof is not { ByRole: { } named, Introduction: { } original, Reassertion: { Version: 1,
                QuoteStart: 0, Confidence: >= 0 and <= 1, ActionConfidence: >= 0 and <= 1 } claim } ||
            claim.MessageId != current.SourceId || current.SourceId == prior.SourceId ||
            claim.QuoteEnd != current.Text.Length || actor.DecisionId == claim.SourceDecisionId ||
            claim.SourceDecisionId == original.SourceDecisionId || current.OriginIds is not [var root] ||
            root != current.SourceId || PersonQualifier.NamedRole(current.Text, actor.Observation.Name,
                named.Predicate, named.Value) != named) return false;

        cancellationToken.ThrowIfCancellationRequested();
        var cursor = await runner.RunAsync(IdentityDecisionQueries.RepeatedRole, new
        {
            ownerId, ownerScope = Scope(ownerId), sourceDecisionId = claim.SourceDecisionId,
            roleId = original.FactId, priorId = proof.FactId, original = prior.SourceId
        }).ConfigureAwait(false);
        if (await cursor.ToListAsync().ConfigureAwait(false) is not [var row]) return false;
        var source = IdentityDecisionPayload.Decode(row["decision"].As<string>());
        if (source is not { Status: IdentityDecisionKind.Confirmed, Version: 1, LatestReview: null,
                PendingEntityIds.Count: 0, ContextualEvidence: { Verdict: IdentityAdjudicationVerdict.Same,
                    CandidateId: { } candidate, Citations: [var citation] }, Observation: { Type: "PERSON",
                    SourceMessageIds: [var message] }, Context: { SourceMessageIds: [var id], Sources: [var statement] } } ||
            source.DecisionId != claim.SourceDecisionId || source.Observation.OwnerId != ownerId ||
            source.ConfirmedEntityId != original.SourceEntityId || source.Observation.Name != named.Source ||
            candidate != original.SourceEntityId || citation.SourceId != root || citation.Quote != named.Source ||
            !source.Diagnostics.Contains("writer_reference_confirmed") || !source.Diagnostics.Contains("writer_reference_implied") ||
            message != root || id != root || statement.SourceId != root || statement.Text != current.Text ||
            statement.OriginIds is not [var origin] || origin != root) return false;

        var role = Neo4jFactRepository.MapToFact(row["r"].As<INode>(), null);
        var activity = Neo4jFactRepository.MapToFact(row["p"].As<INode>(), null);
        return role.Subject == named.Source && role.Predicate == named.Role && role.Object == actor.Observation.Name &&
            activity.Subject == actor.Observation.Name && activity.Predicate == proof.Predicate && activity.Object == proof.Value &&
            WholeQuote(role, prior.Text) && WholeQuote(activity, prior.Text);
    }

    private static bool WholeQuote(Fact fact, string text) => SourceQuoteMetadata.SameWholeQuote(fact.Metadata,
        new Dictionary<string, object> { [SourceQuoteMetadata.StartKey] = 0, [SourceQuoteMetadata.EndKey] = text.Length });

    private static async Task<RecordedRole> RecordedRoleAsync(IAsyncQueryRunner runner, IdentityDecision decision,
        PersonQualifier cue, bool replay, CancellationToken cancellationToken)
    {
        if (ReadContextualSnapshots(decision, out var proof) is null ||
            proof is not { Introduction: { } role, ByRole: { } named, Reassertion: { } claim } ||
            decision is not { Context.Sources: [var current, _], Observation.OwnerId: { } ownerId,
                ConfirmedEntityId: { } target } ||
            claim != cue.Reassertion || named != cue.ByRole || role.SourceEntityId != cue.RequiredSourceId)
            throw new InvalidOperationException("The stored assertion differs from the proposed repeated role.");
        if (!replay) return new(role.FactId, null);

        // A replay, including after a lost commit response, must not reinforce
        // either fact, overwrite a later source or revive a withdrawn action.
        cancellationToken.ThrowIfCancellationRequested();
        var cursor = await runner.RunAsync(IdentityDecisionQueries.ReplayedRoleActivity, new
        {
            ownerId, ownerScope = Scope(ownerId), decisionId = decision.DecisionId, target,
            messageId = current.SourceId, name = decision.Observation.Name, verb = named.Predicate, value = named.Value
        }).ConfigureAwait(false);
        if (await cursor.ToListAsync().ConfigureAwait(false) is [var row])
        {
            var fact = Neo4jFactRepository.MapToFact(row["f"].As<INode>(), null);
            if (row["bindingId"].As<string>() == BindingId(decision.DecisionId, fact.FactId, "Subject") &&
                WholeQuote(fact, current.Text)) return new(role.FactId, fact.FactId);
        }
        throw new InvalidOperationException("The replayed role has no matching live activity and subject binding.");
    }
}
