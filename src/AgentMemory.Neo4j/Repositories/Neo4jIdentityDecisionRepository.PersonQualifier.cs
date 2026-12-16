using System.Text;
using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jIdentityDecisionRepository : IQualifiedPersonStore
{
    private const string QualifiedByFact = "person_qualified_by_fact";
    private sealed record IntroductionProof(string FactId, string SourceEntityId, string SourceDecisionId);
    private sealed record Support(string FactId, string DecisionId, string Predicate, string Value,
        IntroductionProof? Introduction)
    {
        // Only a stored receipt with no Introduction property predates
        // the extra proof. The current role must be verified even then.
        internal bool Legacy { get; init; }

        internal bool Matches(Support verified) =>
            this == (Legacy ? verified with { Legacy = true, Introduction = null } : verified);
    }

    public Task<IdentityDecision> SaveQualifiedPersonAsync(IdentityDecisionWrite request, PersonQualifier cue,
        string ownerId, CancellationToken cancellationToken = default) =>
        SaveCoreAsync(request, ownerId, HasActiveWriteTransaction ? cue : null, cancellationToken);

    private async Task<(IdentityDecision Decision, Support Proof)?> QualifyAsync(IAsyncQueryRunner runner, IdentityDecision decision,
        PersonQualifier cue, string ownerId, string target, CancellationToken cancellationToken)
    {
        if (decision is not { Status: IdentityDecisionKind.Pending, ContextualEvidence: null,
                Policy.AllowContextualConfirmation: true, Context.Sources: [var current], PendingEntityIds: [var offered] } ||
            offered != target || !await CanDistinguishAsync(ownerId, current.SourceId, current.Text,
                decision.Observation.Name, target, cancellationToken).ConfigureAwait(false)) return null;
        var support = await ReadSupportAsync(runner, ownerId, target, decision.Observation.Name, current,
            cue.Predicate, cue.Value, clock, cancellationToken).ConfigureAwait(false);
        if (support is not { } found || Encoding.UTF8.GetByteCount(found.Source.Text) > cue.RemainingBytes) return null;
        // A shared subject may not be adjacent to the activity. Cite the
        // verified statement verbatim instead of synthesizing a quotation.
        var action = $"{decision.Observation.Name} {cue.Predicate} {cue.Value}";
        var quote = found.Source.Text.Contains(action, StringComparison.Ordinal) ? action : found.Source.Text;
        var joined = decision with
        {
            Status = IdentityDecisionKind.Confirmed, ConfirmedEntityId = target, PendingEntityIds = [],
            Diagnostics = [.. decision.Diagnostics, QualifiedByFact],
            // Keep the new assertion's roots unchanged. The earlier turn is context only.
            Context = decision.Context with { Sources = [current, found.Source] },
            ContextualEvidence = new()
            {
                Verdict = IdentityAdjudicationVerdict.Same, CandidateId = target,
                Citations = [new() { SourceId = current.SourceId, Quote = current.Text },
                    new() { SourceId = found.Source.SourceId, Quote = quote }]
            }
        };
        return await ValidateContextualSources(runner, joined, false, cancellationToken).ConfigureAwait(false)
            ? (joined, found.Proof) : null;
    }

    private static async Task<bool> VerifyPriorFactAsync(IAsyncQueryRunner runner, IdentityDecision decision,
        Support proof, TimeProvider? time, CancellationToken cancellationToken)
    {
        if (decision.Observation.OwnerId is not string ownerId || decision.ConfirmedEntityId is not string target ||
            decision.Context.Sources is not [var current, var prior]) return false;
        var support = await ReadSupportAsync(runner, ownerId, target, decision.Observation.Name, current,
            proof.Predicate, proof.Value, time, cancellationToken).ConfigureAwait(false);
        return support is { } found && proof.Matches(found.Proof) && found.Source.SourceId == prior.SourceId &&
            found.Source.Text == prior.Text;
    }

    private static async Task<(Support Proof, IdentitySourceFragment Source)?> ReadSupportAsync(IAsyncQueryRunner runner,
        string ownerId, string target, string name, IdentitySourceFragment current, string predicate, string value,
        TimeProvider? time, CancellationToken cancellationToken)
    {
        var locked = await runner.RunAsync(IdentityDecisionQueries.LockPriorAction, new
        {
            ownerId, name, predicate, value, subjectKey = MemoryTripleCanonicalizer.CanonicalValue(name),
            predicateKey = MemoryTripleCanonicalizer.Canonical(predicate), currentId = current.SourceId,
            currentText = current.Text, now = (time ?? TimeProvider.System).GetUtcNow().ToString("O")
        }).ConfigureAwait(false);
        if (await locked.ToListAsync().ConfigureAwait(false) is not [var fact]) return null;
        var factId = fact["factId"].As<string>();
        var sourceId = fact["priorId"].As<string>();
        var text = fact["priorText"].As<string>();
        if (!PersonQualifier.TryPriorAssertion(text, name, predicate, value, out var introduction)) return null;
        cancellationToken.ThrowIfCancellationRequested();

        var cursor = await runner.RunAsync(SubjectReplacementQueries.Subjects, new
        {
            ownerId, ownerScope = Scope(ownerId), expected = new[] { new { id = factId } }
        }).ConfigureAwait(false);
        if (await cursor.ToListAsync().ConfigureAwait(false) is not [var row] || row["target"].As<string>() != target ||
            row["surface"].As<string>() != name || row["version"].As<long>() != 1 ||
            row["sources"].As<List<string>>() is not [var root] || root != sourceId) return null;

        // Only a first-hand observation can ground another mention. In particular
        // a chain of contextual confirmations can never provide its own premise.
        IdentityDecision d;
        try { d = IdentityDecisionPayload.Decode(row["payload"].As<string>()); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
        if (d is not { Status: IdentityDecisionKind.New, Version: 1, ConfirmedEntityId: null, PendingEntityIds.Count: 0,
                Observation: { Type: "PERSON", SourceMessageIds: [var original] },
                Context: { SourceMessageIds: [var prior], Sources: [var source] } } ||
            d.Observation.EntityId != target || d.Observation.OwnerId != ownerId || d.Observation.Name != name ||
            d.DecisionId != row["decision"].As<string>() || BindingId(d.DecisionId, factId, "Subject") != row["binding"].As<string>() ||
            original != sourceId || prior != sourceId || source.SourceId != sourceId || source.Text != text ||
            source.OriginIds is not [var origin] || origin != prior) return null;
        IntroductionProof? roleProof = null;
        if (introduction is { } intro)
        {
            var roles = await runner.RunAsync(IdentityDecisionQueries.LockPriorIntroduction, new
            {
                ownerId, ownerScope = Scope(ownerId), sourceId, source = intro.Source, role = intro.Role,
                subjectKey = MemoryTripleCanonicalizer.CanonicalValue(intro.Source),
                predicateKey = MemoryTripleCanonicalizer.Canonical(intro.Role), name, target,
                decision = d.DecisionId, now = (time ?? TimeProvider.System).GetUtcNow().ToString("O")
            }).ConfigureAwait(false);
            if (await roles.ToListAsync().ConfigureAwait(false) is not [var role]) return null;
            cancellationToken.ThrowIfCancellationRequested();
            string roleId = role["id"].As<string>(), sourceDecision = role["decision"].As<string>();
            if (role["subjectBinding"].As<string>() != BindingId(sourceDecision, roleId, "Subject") ||
                role["objectBinding"].As<string>() != BindingId(d.DecisionId, roleId, "Object")) return null;
            roleProof = new(roleId, role["source"].As<string>(), sourceDecision);
        }
        return (new(factId, d.DecisionId, predicate, value, roleProof), source);
    }
}
