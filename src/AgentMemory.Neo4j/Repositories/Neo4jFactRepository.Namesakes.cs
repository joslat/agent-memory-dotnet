using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jFactRepository
{
    /// <summary>Recalled items and their entities read for one recall, at most.</summary>
    internal const int MaxNamesakeItems = 64, MaxNamesakeEntities = 32;

    public async Task<IReadOnlyList<RecalledItemEntity>> GetRecalledItemEntitiesAsync(IReadOnlyList<string> factIds,
        IReadOnlyList<string> messageIds, MemoryScope? scope, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(factIds);
        ArgumentNullException.ThrowIfNull(messageIds);
        var items = factIds.Distinct(StringComparer.Ordinal).Select(id => new Dictionary<string, object?> { ["id"] = id, ["kind"] = "fact" })
            .Concat(messageIds.Distinct(StringComparer.Ordinal).Select(id => new Dictionary<string, object?> { ["id"] = id, ["kind"] = "message" }))
            .Take(MaxNamesakeItems).ToList();
        if (items.Count == 0) return Array.Empty<RecalledItemEntity>();
        var hasOwner = scope?.HasOwnerFilter == true;
        var parameters = new Dictionary<string, object?>
        {
            ["items"] = items, ["maxEntities"] = MaxNamesakeEntities, ["hasOwner"] = hasOwner,
            ["ownerId"] = hasOwner ? scope!.OwnerId : null, ["includeShared"] = scope?.IncludeShared ?? true,
        };
        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(PersonDetailQueries.RecalledItemEntities, parameters).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            var result = new List<RecalledItemEntity>();
            foreach (var row in rows)
            {
                var entity = Neo4jEntityRepository.MapToEntity(row["entity"].As<IReadOnlyDictionary<string, object>>(), null);
                var known = row["known"].As<List<Dictionary<string, object>>>()
                    .Select(fact => ((string?)fact["subject"].As<string>(), (string?)fact["predicate"].As<string>(), (string?)fact["object"].As<string>()));
                var knownAs = IdentityRelationCue.FromFacts(entity, known);
                var kept = row["kept"].As<List<object>>().Select(value => value?.ToString()).OfType<string>().ToList();
                var texts = row["texts"].As<List<string>>();
                var undecided = row["undecided"].As<List<object>>().Select(value => value?.ToString()).OfType<string>()
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(4).ToList();
                foreach (var pair in row["pairs"].As<List<Dictionary<string, object>>>())
                    if (pair["id"].As<string>() == entity.EntityId)
                        result.Add(new RecalledItemEntity
                        {
                            ItemId = pair["item"].As<string>(), Entity = entity, KeptNames = kept, KnownAs = knownAs, SourceTexts = texts,
                            UndecidedWith = undecided,
                        });
            }
            return (IReadOnlyList<RecalledItemEntity>)result;
        }, cancellationToken).ConfigureAwait(false);
    }
}
