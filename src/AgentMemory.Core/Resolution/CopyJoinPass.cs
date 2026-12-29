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
/// Copies are taken by creation time, then id. A copy joined in this run lends its evidence messages to its survivor, so a second
/// copy said with the first is kept apart. Names compare after Unicode normalization, the typographic apostrophe as the plain one,
/// lower case and single spaces, as the offline count that measured the rule (<c>merge_ceiling.py</c>) compared them.
/// </remarks>
internal sealed class CopyJoinPass : ICopyJoinPass
{
    private readonly IdentityConfiguration _configuration;
    private readonly IIdentityDecisionRepository _decisions;
    private readonly IEntityRepository _entities;
    private readonly IEmbeddingOrchestrator _embeddings;

    public CopyJoinPass(IdentityConfiguration configuration, IIdentityDecisionRepository decisions, IEntityRepository entities,
        IEmbeddingOrchestrator embeddings)
    {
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
        int considered = 0, noHolder = 0, several = 0, together = 0, refused = 0;
        var joins = new List<CopyJoin>();
        var survivors = new List<string>();
        foreach (var type in _configuration.CopyJoinPass.Types.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var live = (await _entities.GetByTypeWithoutEmbeddingAsync(type, scope, cancellationToken).ConfigureAwait(false))
                .Where(entity => string.Equals(entity.OwnerId, ownerId, StringComparison.Ordinal)
                    && string.Equals(entity.Type, type, StringComparison.OrdinalIgnoreCase))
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
            var read = await _decisions.GetEntityEvidenceMessageIdsAsync(live.Select(entity => entity.EntityId).ToArray(), ownerId,
                cancellationToken).ConfigureAwait(false);
            var evidence = live.ToDictionary(entity => entity.EntityId,
                entity => new HashSet<string>(read.TryGetValue(entity.EntityId, out var ids) ? ids : [], StringComparer.Ordinal),
                StringComparer.Ordinal);
            foreach (var copy in copies)
            {
                cancellationToken.ThrowIfCancellationRequested();
                considered++;
                var targets = names[copy.EntityId].SelectMany(name => holders.TryGetValue(name, out var set) ? set : [])
                    .Where(id => id != copy.EntityId).Distinct(StringComparer.Ordinal).ToArray();
                if (targets.Length == 0) { noHolder++; continue; }
                if (targets.Length > 1) { several++; continue; }
                var target = targets[0];
                if (evidence[copy.EntityId].Overlaps(evidence[target])) { together++; continue; }
                if (!await _entities.MergeEntitiesAsync(copy.EntityId, target, scope, cancellationToken).ConfigureAwait(false))
                { refused++; continue; }
                await _entities.InvalidateAsync(copy.EntityId, scope, cancellationToken).ConfigureAwait(false);
                evidence[target].UnionWith(evidence[copy.EntityId]);
                var word = names[copy.EntityId].First(name => holders.TryGetValue(name, out var set) && set.Contains(target));
                joins.Add(new CopyJoin(copy.EntityId, target, word));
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
            Refused = refused, Joins = joins,
        };
    }

    /// <summary>An entity's name and aliases, compared as the measurement compared them; blanks dropped, each once.</summary>
    private static IReadOnlyList<string> Names(Entity entity) =>
        new[] { entity.Name }.Concat(entity.Aliases ?? []).Select(Canonical).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

    internal static string Canonical(string? value) =>
        string.Join(' ', (value ?? string.Empty).Normalize(NormalizationForm.FormKC).Replace('\u2019', '\'').ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
