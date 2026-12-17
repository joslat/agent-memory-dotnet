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
    // A proposed correction cannot supply the person. The earlier activity
    // must independently resolve through the same introduction and a plain
    // named role. Forbid chaining revision receipts, including on replay.
    internal static async Task<bool> VerifyAdditionAsync(IAsyncQueryRunner runner, string ownerId, string target,
        string name, IdentitySourceFragment current, Support support, IdentitySourceFragment introduction,
        PersonQualifier.RoleReference cue, string factId, TimeProvider? time, CancellationToken cancellationToken,
        DateTimeOffset? readAt = null)
    {
        if (support.Introduction is not { } link || factId == support.FactId || factId == link.FactId) return false;
        cancellationToken.ThrowIfCancellationRequested();
        var now = (readAt ?? time!.GetUtcNow()).ToString("O");
        var query = readAt.HasValue ? SubjectReplacementQueries.ReadAdditionBase : SubjectReplacementQueries.LockAdditionBase;
        var evidence = await runner.RunAsync(query, new
        {
            ownerId, name, factId, predicate = cue.Predicate, now, ownerScope = Scope(ownerId),
            expected = new[] { new { id = factId } }, currentId = current.SourceId, introId = introduction.SourceId
        }).ConfigureAwait(false);
        if (await evidence.ToListAsync().ConfigureAwait(false) is not [var row] ||
            row["message"] is not string priorId || row["statement"] is not string text ||
            row["citation"] is not string citation || row["value"] is not string value ||
            PersonQualifier.IncludesModifier(value) ||
            MemoryTripleCanonicalizer.CanonicalValue(value) == MemoryTripleCanonicalizer.CanonicalValue(cue.Value) ||
            row["target"] as string != target || row["surface"] as string != name ||
            row["version"].As<long>() != 1 || row["payload"] is not string payload) return false;
        try
        {
            var d = IdentityDecisionPayload.Decode(payload);
            if (d is not { Status: IdentityDecisionKind.Confirmed, Version: 1, LatestReview: null,
                    Observation: { Type: "PERSON", SourceMessageIds: [var root] },
                    Context.Sources: [var previous, var original] } || root != priorId || previous.SourceId != root ||
                previous.Text != text || original.Text != introduction.Text || original.SourceId != introduction.SourceId ||
                d.Observation.OwnerId != ownerId || d.Observation.Name != name || d.ConfirmedEntityId != target ||
                d.DecisionId != row["decision"] as string || row["binding"] as string != BindingId(d.DecisionId, factId, "Subject") ||
                ReadContextualSnapshots(d, out var proof) is not { } expected ||
                proof is not { Revision: null, Reassertion: null, ByRole: { Previous: false, Reciprocal: false } named } ||
                proof != (support with { ByRole = named, Revision = null }) || named.Source != cue.Source || named.Role != cue.Role ||
                named.Predicate != cue.Predicate || named.Value != value || named.SubjectEnd < 1 ||
                named.SubjectEnd >= text.Length || text[named.SubjectEnd..] != $" {cue.Predicate} {value}." ||
                !SourceQuoteMetadata.MatchesRange(Neo4jRecordMapper.DeserializeMetadata(citation), 0, text.Length) ||
                !named.Matches(text, name, cue.Predicate, value) ||
                !expected.TryGetValue(target, out var snapshot) ||
                snapshot != row["snapshot"] as string ||
                !readAt.HasValue && !await StillResolvesAsync(runner, d, target, snapshot, time!,
                    cancellationToken).ConfigureAwait(false)) return false;
            var references = await CurrentDeclarationReferencesAsync(runner, ownerId,
                [new(cue.Source, link.SourceEntityId, previous), new(cue.Source, link.SourceEntityId, current)],
                cancellationToken).ConfigureAwait(false);
            return references.Count == 2;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return false; }
    }
}
