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
    internal const string QualifiedByDeclaration = "person_qualified_by_family_declaration";

    // No earlier activity exists. Store the role, its two original decisions
    // and the later reference separately from the prior-action receipt.
    private sealed record DeclarationProof(IntroductionProof Role, string HolderDecisionId,
        PersonQualifier.RoleReference Reference, WriterRevision? Revision)
    {
        internal static DeclarationProof From(Support proof) =>
            new(proof.Introduction!, proof.DecisionId, proof.ByRole!, proof.Revision);

        internal Support? Read(IdentityDecision decision)
        {
            if (Role is not { FactId.Length: > 0, SourceEntityId.Length: > 0, SourceDecisionId.Length: > 0 } ||
                string.IsNullOrEmpty(HolderDecisionId) || HolderDecisionId == Role.SourceDecisionId ||
                Reference is not { Reciprocal: false, Source.Length: > 0, Role.Length: > 0,
                    Predicate.Length: > 0, Value.Length: > 0 } ||
                Reference.Previous && (Reference.Prior is null) != (Revision is null) ||
                Revision?.Activity is not null || !PersonQualifier.CitesBothStatements(decision) ||
                decision.Context.Sources is not [var current, var prior] ||
                !PersonQualifier.DeclaresFamily(prior.Text, Reference.Source, Reference.Role, decision.Observation.Name) ||
                !Reference.Matches(current.Text, decision.Observation.Name, Reference.Predicate, Reference.Value, Revision))
                return null;
            return new(Role.FactId, HolderDecisionId, Reference.Role, decision.Observation.Name, Role)
                { Declaration = true, ByRole = Reference, Revision = Revision };
        }
    }

    internal sealed record NamedReference(string Name, string SourceId, IdentitySourceFragment Statement);

    // The later statement named the source. Its confirmation is an
    // independent prerequisite, even when both names are still unique.
    internal static async Task<HashSet<int>> CurrentDeclarationReferencesAsync(IAsyncQueryRunner runner,
        string ownerId, IReadOnlyList<NamedReference> checks, CancellationToken cancellationToken)
    {
        if (checks.Count is 0 or > 64) return [];
        cancellationToken.ThrowIfCancellationRequested();
        var items = checks.Select((item, index) => new
        {
            index, id = IdentityIngestion.FullNameDecisionId(ownerId, item.Statement.SourceId, item.Name)
        }).ToArray();
        var cursor = await runner.RunAsync(IdentityDecisionQueries.DeclarationReferences,
            new { ownerId, ownerScope = Scope(ownerId), items }).ConfigureAwait(false);
        var rows = await cursor.ToListAsync().ConfigureAwait(false);
        if (rows.Count > checks.Count) return [];
        var valid = new HashSet<int>();
        foreach (var group in rows.GroupBy(r => r["position"].As<int>()))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (group.Key < 0 || group.Key >= checks.Count || group.ToArray() is not [var row]) continue;
            var item = checks[group.Key];
            IdentityDecision d;
            try { d = IdentityDecisionPayload.Decode(row["payload"].As<string>()); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { continue; }
            if (MatchesFullName(d, ownerId, items[group.Key].id, item.SourceId, item.Name, item.Statement))
                valid.Add(group.Key);
        }
        return valid;
    }

    // Both original decisions carry a receipt. Revalidate the exact historical
    // endpoints even if the writer now supplies the previously omitted names.
    private async Task<FamilyReplay> ReplayDeclarationAsync(IAsyncQueryRunner runner, string ownerId, string root,
        FamilyIntroduction current, IReadOnlyList<IdentityDecision> prior, bool verifyNames, CancellationToken cancellationToken)
    {
        string now = (clock ?? TimeProvider.System).GetUtcNow().ToString("O");
        var relation = current.Role;
        var matches = await runner.RunAsync(IdentityDecisionQueries.ReplayFamilyDeclaration, new
        {
            ownerId, root, now, text = current.Text,
            source = relation.Subject, role = relation.Predicate, actor = relation.Object
        }).ConfigureAwait(false);
        if (prior.Count != 2 || prior.Any(d => !d.Diagnostics.Contains(FamilyIntroduction.DeclarationReceipt)) ||
            await matches.ToListAsync().ConfigureAwait(false) is not [var role] ||
            role["citation"] is not string { Length: <= 4096 } json ||
            !SourceQuoteMetadata.MatchesRange(Neo4jRecordMapper.DeserializeMetadata(json), 0, current.Text.Length))
            throw new InvalidOperationException("The original family declaration changed.");
        cancellationToken.ThrowIfCancellationRequested();
        string id = role["id"].As<string>();
        var cursor = await runner.RunAsync(IdentityDecisionQueries.DeclarationEndpoints,
            new { ownerId, ownerScope = Scope(ownerId), id, root, now }).ConfigureAwait(false);
        var endpoints = await cursor.ToListAsync().ConfigureAwait(false);
        if (endpoints.Count != 2 || Endpoint("Subject", relation.Subject) is not { } source ||
            Endpoint("Object", relation.Object) is not { } actor || source == actor)
            throw new InvalidOperationException("The original family endpoints changed.");
        if (verifyNames && !(await CheckRoleNamesAsync(runner, ownerId,
            [new(relation.Subject, source, relation.Object, actor, IdentityRelationCue.RoleSpellings(relation.Predicate), id, true)],
            (clock ?? TimeProvider.System).GetUtcNow(), checkOtherTypes: true, cancellationToken).ConfigureAwait(false)).Contains(0))
            throw new InvalidOperationException("The declaration has a competing name or role.");
        return new(source, actor, id, null);

        string? Endpoint(string slot, string name)
        {
            if (prior.Where(d => d.Observation.Name == name).ToArray() is not [var decision] ||
                endpoints.Where(e => e["slot"].As<string>() == slot).ToArray() is not [var row]) return null;
            return row["name"] as string == name && row["decision"] as string == decision.DecisionId &&
                row["target"] as string == decision.Observation.EntityId &&
                row["binding"] as string == BindingId(decision.DecisionId, id, slot)
                ? decision.Observation.EntityId : null;
        }
    }

    private static async Task<(Support Proof, IdentitySourceFragment Source)?> ReadDeclarationAsync(
        IAsyncQueryRunner runner, string ownerId, string target, string name, IdentitySourceFragment current,
        PersonQualifier.RoleReference cue, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // The same subject/predicate lock works for a relationship. A second
        // live holder, multiple roots or an unordered source vetoes the proof.
        string now = nowUtc.ToString("O");
        var locked = await runner.RunAsync(IdentityDecisionQueries.LockPriorAction, new
        {
            ownerId, name = cue.Source, predicate = cue.Role, value = name,
            subjectKey = MemoryTripleCanonicalizer.CanonicalValue(cue.Source),
            predicateKey = MemoryTripleCanonicalizer.Canonical(cue.Role),
            currentId = current.SourceId, currentText = current.Text, now
        }).ConfigureAwait(false);
        if (await locked.ToListAsync().ConfigureAwait(false) is not [var fact]) return null;
        var id = fact["factId"].As<string>();
        var root = fact["priorId"].As<string>();
        var text = fact["priorText"].As<string>();
        if (!PersonQualifier.DeclaresFamily(text, cue.Source, cue.Role, name) || fact["citation"] is not string json)
            return null;
        cancellationToken.ThrowIfCancellationRequested();
        var cursor = await runner.RunAsync(IdentityDecisionQueries.DeclarationEndpoints,
            new { ownerId, ownerScope = Scope(ownerId), id, root, now }).ConfigureAwait(false);
        var endpoints = await cursor.ToListAsync().ConfigureAwait(false);
        if (endpoints.Count != 2) return null;
        try
        {
            var metadata = Neo4jRecordMapper.DeserializeMetadata(json);
            if (metadata.ContainsKey("subject_surface") || metadata.ContainsKey("object_surface") ||
                !SourceQuoteMetadata.MatchesRange(metadata, 0, text.Length) ||
                Endpoint("Object", name) is not { } holder || holder.Observation.EntityId != target ||
                Endpoint("Subject", cue.Source) is not { } source ||
                source.DecisionId == holder.DecisionId || source.Observation.EntityId == target) return null;
            var role = new IntroductionProof(id, source.Observation.EntityId, source.DecisionId);
            var valid = await CheckRoleNamesAsync(runner, ownerId,
                [new(cue.Source, role.SourceEntityId, name, target, cue.PriorSpellings(), id, cue.Previous)],
                nowUtc, checkOtherTypes: true, cancellationToken).ConfigureAwait(false);
            if (!valid.Contains(0)) return null;
            if ((!cue.Previous || cue.Resumed) && !(await CurrentDeclarationReferencesAsync(runner, ownerId,
                [new(cue.Source, role.SourceEntityId, current)], cancellationToken).ConfigureAwait(false)).Contains(0))
                return null;
            if (cue.Previous && !await MatchesPreviousAsync(runner, ownerId, name, current.SourceId,
                cue, id, root, nowUtc, cancellationToken).ConfigureAwait(false)) return null;
            return (new Support(id, holder.DecisionId, cue.Role, name, role) { ByRole = cue, Declaration = true },
                PersonQualifier.CurrentStatement(holder.Context)!);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }

        IdentityDecision? Endpoint(string slot, string person)
        {
            if (endpoints.Where(e => e["slot"].As<string>() == slot).ToArray() is not [var row] ||
                row["name"].As<string>() != person) return null;
            var d = IdentityDecisionPayload.Decode(row["payload"].As<string>());
            return d is { Status: IdentityDecisionKind.New, Version: 1, LatestReview: null, ConfirmedEntityId: null,
                    PendingEntityIds.Count: 0, Observation: { Type: "PERSON", SourceMessageIds: [var original] } } &&
                original == root && d.Observation.OwnerId == ownerId && d.Observation.Name == person &&
                d.Observation.EntityId == row["target"].As<string>() && d.DecisionId == row["decision"].As<string>() &&
                BindingId(d.DecisionId, id, slot) == row["binding"].As<string>() &&
                PersonQualifier.CurrentStatement(d.Context) is { } statement && statement.SourceId == root &&
                statement.Text == text ? d : null;
        }
    }
}
