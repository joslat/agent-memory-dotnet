using AgentMemory.Abstractions.Repositories;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jIdentityDecisionRepository
{
    private const int MaxReviewViewEntities = 400;

    public async Task<IReadOnlyDictionary<string, IdentityReviewView>> ReadIdentityReviewViewsAsync(IReadOnlyCollection<string> entityIds,
        string ownerId, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Text(ownerId);
        ArgumentNullException.ThrowIfNull(entityIds);
        var ids = entityIds.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToArray();
        if (!IsEnabled || ids.Length == 0) return new Dictionary<string, IdentityReviewView>();
        if (ids.Length > MaxReviewViewEntities) throw new ArgumentException("Too many entities for one review read.", nameof(entityIds));
        return await tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(IdentityDecisionQueries.ReadReviewViews,
                new Dictionary<string, object?> { ["ownerId"] = ownerId, ["ids"] = ids }).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var views = new Dictionary<string, IdentityReviewView>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                var facts = new List<IdentityFactText>();
                foreach (var item in row["facts"].As<List<object>>())
                    if (item is IDictionary<string, object> fact && fact.TryGetValue("id", out var id) && id is string factId)
                        facts.Add(new IdentityFactText(factId, (fact.TryGetValue("text", out var text) ? text as string : null)?.Trim() ?? "",
                            fact.TryGetValue("sources", out var sources) && sources is IEnumerable<object> list ? list.OfType<string>().ToList() : []));
                var entityId = row["id"].As<string>();
                views[entityId] = new IdentityReviewView(entityId, row["answerBy"].As<string?>(), facts);
            }
            return (IReadOnlyDictionary<string, IdentityReviewView>)views;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task RecordNewPersonReviewAsync(string ownerId, string newEntityId, string answer, string? reason, string? pickEntityId,
        IReadOnlyDictionary<string, string> shownLabels, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Text(ownerId); Text(newEntityId); Text(answer);
        ArgumentNullException.ThrowIfNull(shownLabels);
        if (!IsEnabled) return;
        var shown = shownLabels.Where(pair => !string.IsNullOrEmpty(pair.Key)).OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => (object)new Dictionary<string, object?> { ["id"] = pair.Key, ["label"] = pair.Value }).ToList();
        await tx.WriteAsync(async runner =>
        {
            var cursor = await runner.RunAsync(IdentityDecisionQueries.RecordNewPersonReview, new Dictionary<string, object?>
            {
                ["ownerId"] = ownerId, ["newId"] = newEntityId, ["answer"] = answer, ["reason"] = reason, ["pickId"] = pickEntityId,
                ["shown"] = shown,
            }).ConfigureAwait(false);
            await cursor.ConsumeAsync().ConfigureAwait(false);
            return 0;
        }, cancellationToken).ConfigureAwait(false);
    }
}
