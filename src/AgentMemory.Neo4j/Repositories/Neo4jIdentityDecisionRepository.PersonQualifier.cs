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
        var quote = PriorQuote(found.Source.Text, decision.Observation.Name, cue.Predicate, cue.Value);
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

    // The writer's proof is a pointer to live evidence, not a second manual
    // confirmation. The caller has already checked the complete assertions,
    // revision/binding identities and the two ordered messages in one read.
    internal static async Task<bool> SupportsQualifiedActivityAsync(IAsyncQueryRunner runner, IdentityDecision later,
        string snapshot, Fact role, IdentityDecision source, IdentityDecision holder, Fact prior, string text,
        CancellationToken cancellationToken)
    {
        if (later is not { Version: 1, LatestReview: null, PendingEntityIds.Count: 0,
                ConfirmedEntityId: { } target, Context.Sources: [var current, var earlier],
                ContextualEvidence.Citations: [var currentCitation, var priorCitation] } ||
            !ContextualTarget(later) || !later.Diagnostics.Contains(QualifiedByFact) ||
            source is not { Status: IdentityDecisionKind.New, Version: 1 } ||
            holder.Observation.EntityId != target || holder.ConfirmedEntityId is not null ||
            holder.PendingEntityIds.Count != 0 || prior.SourceMessageIds is not [var initial] ||
            earlier.SourceId != initial || earlier.Text != text || earlier.OriginIds is not [var origin] || origin != initial ||
            currentCitation.SourceId != current.SourceId || currentCitation.Quote != current.Text ||
            priorCitation.SourceId != initial || priorCitation.Quote != PriorQuote(text, prior.Subject, prior.Predicate, prior.Object))
            return false;

        Dictionary<string, string>? expected;
        try
        {
            expected = ReadContextualSnapshots(later, out var proof);
            if (expected is null || expected[target] != snapshot ||
                proof != new Support(prior.FactId, holder.DecisionId, prior.Predicate, prior.Object,
                    new(role.FactId, source.Observation.EntityId, source.DecisionId))) return false;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return false; }

        if (later.Observation.OwnerId is not string owner ||
            !await NoCompetingTypeAsync(runner, owner, role.Object, role.Subject, cancellationToken).ConfigureAwait(false))
            return false;

        // Rehydrate the same candidates without taking any of the writer's locks.
        var query = Query(later, includeShared: false);
        var exact = await Neo4jIdentityEvidenceRepository.FindExact(runner, query, cancellationToken).ConfigureAwait(false);
        if (!exact.ExactIdentityLookupComplete || exact.Candidates.Any(c => !expected.ContainsKey(c.Entity.EntityId)) ||
            !exact.Candidates.Any(c => c.Entity.EntityId == target && c.EvidenceComplete)) return false;
        var candidates = exact.Candidates.Count == expected.Count ? exact.Candidates :
            await Neo4jIdentityEvidenceRepository.Hydrate(runner, query, [.. expected.Keys],
                new Dictionary<string, double>(), cancellationToken).ConfigureAwait(false);
        return MatchesSnapshots(candidates, expected, later.Policy);
    }

    private static async Task<bool> NoCompetingTypeAsync(IAsyncQueryRunner runner, string ownerId, string name,
        string? introducer, CancellationToken cancellationToken)
    {
        var sourceKey = PersonMentions.Key(introducer);
        if (PersonMentions.Key(name) is not { } holderKey || (introducer is not null && sourceKey is null))
            return false;
        var others = await runner.RunAsync(IdentityDecisionQueries.ActivityOtherNames, new
        {
            ownerId, limit = PersonMentions.MaxPeopleRead
        }).ConfigureAwait(false);
        int count = 0;
        while (await others.FetchAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++count >= PersonMentions.MaxPeopleRead || others.Current["names"] is null ||
                others.Current["names"].As<List<string>>().Any(surface =>
                    PersonMentions.Key(surface) is { } key && (key == holderKey || key == sourceKey))) return false;
        }
        return true;
    }

    private static string PriorQuote(string text, string name, string predicate, string value)
    {
        var action = $"{name} {predicate} {value}";
        return text.Contains(action, StringComparison.Ordinal) ? action : text;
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
        if (!await NoCompetingTypeAsync(runner, ownerId, name, introduction?.Source, cancellationToken).ConfigureAwait(false))
            return null;
        return (new(factId, d.DecisionId, predicate, value, roleProof), source);
    }
}
