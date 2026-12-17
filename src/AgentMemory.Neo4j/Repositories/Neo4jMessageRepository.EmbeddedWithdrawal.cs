using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;
using static AgentMemory.Neo4j.Repositories.Neo4jRecordMapper;
using IdentityStore = AgentMemory.Neo4j.Repositories.Neo4jIdentityDecisionRepository;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jMessageRepository
{
    private static async Task<bool> CheckEmbeddedWithdrawalAsync(IAsyncQueryRunner runner, string ownerId,
        DateTimeOffset nowUtc, Message message, WithdrawnStatement claim, IRecord record, CancellationToken cancellationToken)
    {
        if (record["originals"].As<List<Dictionary<string, object>>>() is not [var entry] ||
            !SourceQuoteMetadata.MatchesRange(claim.Metadata, 0, message.Content.Length) ||
            PersonQualifier.RelativeClause(message.Content, claim.Subject, claim.Predicate, claim.Object) is not { } named)
            return false;
        var original = entry["observation"].As<string>();
        var prior = IdentityDecisionPayload.Decode(original);
        if (prior.Context.Sources is not [var old, var first] || prior.ConfirmedEntityId is not { } target ||
            IdentityStore.ReadContextualSnapshots(prior, out var support) is null ||
            support is not { Introduction: { } role } || support.ByRole != named) return false;
        var oldId = entry["fact"].As<string>();
        var parameters = new
        {
            ownerId, scope = "owned:" + ownerId, now = nowUtc.ToString("O"), oldId, original,
            conversation = message.ConversationId, session = message.SessionId,
            introId = first.SourceId, intro = first.Text, priorId = old.SourceId, before = message.Content,
            actor = claim.Subject, verb = claim.Predicate, value = claim.Object, metadata = record["metadata"].As<string>(),
            source = named.Source, label = named.Role, sourceId = role.SourceEntityId, roleId = role.FactId, target,
            left = IdentityStore.BindingId(role.SourceDecisionId, role.FactId, "Subject"),
            right = IdentityStore.BindingId(support.DecisionId, role.FactId, "Object"),
            leftDecision = role.SourceDecisionId, rightDecision = support.DecisionId,
            binding = entry["binding"].As<string>(), priorDecision = prior.DecisionId
        };
        var cursor = await runner.RunAsync(SubjectReplacementQueries.EmbeddedWithdrawal, parameters).ConfigureAwait(false);
        if (await cursor.ToListAsync().ConfigureAwait(false) is not [var row]) return false;
        cancellationToken.ThrowIfCancellationRequested();
        var winner = IdentityDecisionPayload.Decode(row["payload"].As<string>());
        if (!IdentityStore.EmbeddedPredecessor(prior, winner, oldId) ||
            winner.DecisionId != row["decision"].As<string>() ||
            winner.Context.Sources is not [var current, _] ||
            current.SourceId != row["root"].As<string>() || current.Text != row["text"].As<string>() ||
            IdentityStore.BindingId(winner.DecisionId, row["fact"].As<string>(), "Subject") != row["binding"].As<string>() ||
            !SourceQuoteMetadata.MatchesRange(DeserializeMetadata(row["metadata"].As<string>()), 0, current.Text.Length) ||
            !SourceQuoteMetadata.MatchesRange(DeserializeMetadata(row["introduction"].As<string>()), 0, first.Text.Length) ||
            IdentityStore.ReadContextualSnapshots(winner, out var proof) is null ||
            proof?.ByRole?.Value != row["value"].As<string>()) return false;

        var anchors = await IdentityStore.CurrentDeclarationReferencesAsync(runner, ownerId,
            [new(named.Source, role.SourceEntityId, old), new(named.Source, role.SourceEntityId, current)],
            cancellationToken).ConfigureAwait(false);
        if (anchors.Count != 2 || !(await IdentityStore.CheckRoleNamesAsync(runner, ownerId,
            [new(named.Source, role.SourceEntityId, claim.Subject, target, named.PriorSpellings(), role.FactId, false)],
            nowUtc, checkOtherTypes: true, cancellationToken).ConfigureAwait(false)).Contains(0)) return false;
        var recheck = await runner.RunAsync(SubjectReplacementQueries.EmbeddedWithdrawal, parameters).ConfigureAwait(false);
        return await recheck.ToListAsync().ConfigureAwait(false) is [var again] &&
            row.Keys.All(key => Equals(row[key], again[key]));
    }
}
