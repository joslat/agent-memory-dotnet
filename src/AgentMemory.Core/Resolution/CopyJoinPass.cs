using System.Text;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;

namespace AgentMemory.Core.Resolution;

/// <summary>
/// The copy-join pass (<c>IdentityResolutionOptions.CopyJoinPass</c>, MERGE-CEILING in the identity register): a stored entity of a
/// joined type whose every name is one word joins the single stored entity of that type with a name of two or more words whose
/// first word is one of its names, when no message is evidence for both. No model is asked. The join is
/// <see cref="IEntityRepository.MergeEntitiesAsync"/> in the owner's own scope (mentions, facts, relationships, identity records
/// and bindings follow the survivor, and the copy's names become its aliases); the copy is then retired and the survivor embedded
/// again from its name, as a corrected name's merge does.
/// </summary>
/// <remarks>
/// Candidates are the owner's live identities (<see cref="IIdentityDecisionRepository.ListLiveIdentitiesAsync"/>): nothing merged
/// away and no observation shadow of a Confirmed or Pending decision are copies or holders, and a pair either side records as not
/// one (a rejected candidate, a refused record) is not joined (<c>Vetoed</c>). A join is recorded before its merge (a
/// <c>CONSIDERED</c> edge, design 44) and its evidence moves to the survivor after it. Copies are taken by creation time, then id. A copy joined in this run lends its evidence messages to its survivor, so a second
/// copy said with the first is kept apart. Names compare after Unicode normalization, the typographic apostrophe as the plain one,
/// lower case and single spaces, as the offline count that measured the rule (<c>merge_ceiling.py</c>) compared them.
/// </remarks>
internal sealed class CopyJoinPass : ICopyJoinPass
{
    private readonly IdentityConfiguration _configuration;
    private readonly IIdentityDecisionRepository _decisions;
    private readonly IEntityRepository _entities;
    private readonly IEmbeddingOrchestrator _embeddings;
    private readonly IIdentityTraceSink? _trace;
    private readonly TimeProvider _clock;

    public CopyJoinPass(IdentityConfiguration configuration, IIdentityDecisionRepository decisions, IEntityRepository entities,
        IEmbeddingOrchestrator embeddings,
        // TRACE-2a: opt-in; null leaves every path as it was.
        IIdentityTraceSink? trace = null, TimeProvider? clock = null)
    {
        _trace = trace; _clock = clock ?? TimeProvider.System;
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _decisions = decisions ?? throw new ArgumentNullException(nameof(decisions));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _embeddings = embeddings ?? throw new ArgumentNullException(nameof(embeddings));
    }

    public async Task<CopyJoinPassReport> RunAsync(string ownerId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_decisions.SupportsHeldRecordPass) return new CopyJoinPassReport();
        var scope = MemoryScope.For(ownerId, includeShared: false);
        int considered = 0, noHolder = 0, several = 0, together = 0, refused = 0, vetoed = 0;
        var joins = new List<CopyJoin>();
        var survivors = new List<string>();
        var types = _configuration.CopyJoinPass.Types.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // The owner's LIVE IDENTITIES only: nothing merged away, no observation shadow of a Confirmed or Pending decision, and
        // each with the entities recorded as not being it. The plain type read (GetByTypeWithoutEmbedding) sees none of that.
        // With JoinPendingIdentities a Pending decision's observation is an identity too (COPY-JOIN-PENDING): it preserves a
        // separate identity awaiting review, and the merge carries its decision and bindings to the survivor.
        var identities = _configuration.CopyJoinPass.JoinPendingIdentities
            ? await _decisions.ListLiveIdentitiesIncludingPendingAsync(ownerId, types, cancellationToken).ConfigureAwait(false)
            : await _decisions.ListLiveIdentitiesAsync(ownerId, types, cancellationToken).ConfigureAwait(false);
        foreach (var type in types)
        {
            var live = identities.Where(entity => string.Equals(entity.Type, type, StringComparison.OrdinalIgnoreCase))
                .OrderBy(entity => entity.CreatedAtUtc).ThenBy(entity => entity.EntityId, StringComparer.Ordinal).ToArray();
            if (live.Length == 0) continue;
            var names = live.ToDictionary(entity => entity.EntityId, Names, StringComparer.Ordinal);
            var holders = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var entity in live)
                foreach (var name in names[entity.EntityId].Where(name => name.Contains(' ')))
                {
                    var first = name[..name.IndexOf(' ')];
                    if (!holders.TryGetValue(first, out var set)) holders[first] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.Add(entity.EntityId);
                }
            var copies = live.Where(entity => names[entity.EntityId].Count > 0 && names[entity.EntityId].All(name => !name.Contains(' ')))
                .ToArray();
            if (copies.Length == 0) continue;
            var evidence = live.ToDictionary(entity => entity.EntityId,
                entity => new HashSet<string>(entity.EvidenceMessageIds, StringComparer.Ordinal), StringComparer.Ordinal);
            var vetoes = live.ToDictionary(entity => entity.EntityId,
                entity => new HashSet<string>(entity.VetoedEntityIds, StringComparer.Ordinal), StringComparer.Ordinal);
            foreach (var copy in copies)
            {
                cancellationToken.ThrowIfCancellationRequested();
                considered++;
                var targets = names[copy.EntityId].SelectMany(name => holders.TryGetValue(name, out var set) ? set : [])
                    .Where(id => id != copy.EntityId).Distinct(StringComparer.Ordinal).ToArray();
                if (targets.Length == 0) { noHolder++; Trace(ownerId, copy.EntityId, "kept", "no_holder", targets, null); continue; }
                if (targets.Length > 1) { several++; Trace(ownerId, copy.EntityId, "kept", "several_holders", targets, null); continue; }
                var target = targets[0];
                if (vetoes[copy.EntityId].Contains(target) || vetoes[target].Contains(copy.EntityId)) { vetoed++; Trace(ownerId, copy.EntityId, "refused", "vetoed", targets, null); continue; }
                if (evidence[copy.EntityId].Overlaps(evidence[target])) { together++; Trace(ownerId, copy.EntityId, "refused", "said_together", targets, null); continue; }
                // The record is written before the merge (a merge does not move it, and a rerun finds the copy retired), as
                // "joining"; its answer then says what the store did.
                await _decisions.RecordCopyJoinAsync(ownerId, copy.EntityId, target, "joining", cancellationToken).ConfigureAwait(false);
                if (!await _entities.MergeEntitiesAsync(copy.EntityId, target, scope, cancellationToken).ConfigureAwait(false))
                {
                    await _decisions.RecordCopyJoinAsync(ownerId, copy.EntityId, target, "join refused", cancellationToken).ConfigureAwait(false);
                    refused++; Trace(ownerId, copy.EntityId, "refused", "merge_refused", targets, null); continue;
                }
                await _decisions.RecordCopyJoinAsync(ownerId, copy.EntityId, target, "joined", cancellationToken).ConfigureAwait(false);
                await _entities.InvalidateAsync(copy.EntityId, scope, cancellationToken).ConfigureAwait(false);
                // The copy's evidence moves to the survivor in the store, as it does in this run's memory, so the said-together
                // guard holds on later runs.
                await _decisions.MoveCopyEvidenceAsync(ownerId, copy.EntityId, target, evidence[copy.EntityId].Order(StringComparer.Ordinal).ToArray(),
                    cancellationToken).ConfigureAwait(false);
                evidence[target].UnionWith(evidence[copy.EntityId]);
                var word = names[copy.EntityId].First(name => holders.TryGetValue(name, out var set) && set.Contains(target));
                joins.Add(new CopyJoin(copy.EntityId, target, word));
                Trace(ownerId, copy.EntityId, "joined", "first_word_holder", targets, target);
                if (!survivors.Contains(target, StringComparer.Ordinal)) survivors.Add(target);
            }
        }
        // The merge clears the survivor's embedding (its aliases changed): embedded again from its name, once per survivor.
        foreach (var id in survivors)
        {
            var survivor = await _entities.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);
            if (survivor is null || string.IsNullOrWhiteSpace(survivor.Name)) continue;
            await _entities.UpdateEmbeddingAsync(id, await _embeddings.EmbedAsync(survivor.Name, cancellationToken).ConfigureAwait(false),
                cancellationToken).ConfigureAwait(false);
        }
        return new CopyJoinPassReport
        {
            Considered = considered, Joined = joins.Count, NoHolder = noHolder, SeveralHolders = several, SaidTogether = together,
            Vetoed = vetoed, Refused = refused, Joins = joins,
        };
    }

    /// <summary>TRACE-2a (Link): one copy's outcome, as codes and ids.</summary>
    private void Trace(string ownerId, string copyId, string decision, string code, IReadOnlyList<string> targets, string? survivor)
    {
        if (_trace is null) return;
        try
        {
            _trace.Record(new IdentityTraceRecord
            {
                Stage = IdentityTraceStage.Link, Component = "CopyJoinPass", OwnerId = ownerId, MentionKey = copyId,
                Candidates = [.. targets.Select((id, i) => new IdentityTraceCandidate(id, 0, i + 1, "first_word_holder"))],
                Decision = decision, ReasonCodes = [code], ChosenEntityId = survivor, InputIds = [copyId],
                OutputIds = survivor is null ? [] : [survivor], TimestampUtc = _clock.GetUtcNow(),
            });
        }
        catch (Exception) { /* A trace is an observer: it never changes or fails a decision. */ }
    }

    /// <summary>An entity's name and aliases, compared as the measurement compared them; blanks dropped, each once.</summary>
    private static IReadOnlyList<string> Names(LiveIdentity entity) =>
        new[] { entity.Name }.Concat(entity.Aliases ?? []).Select(Canonical).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

    internal static string Canonical(string? value) =>
        string.Join(' ', (value ?? string.Empty).Normalize(NormalizationForm.FormKC).Replace('\u2019', '\'').ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
