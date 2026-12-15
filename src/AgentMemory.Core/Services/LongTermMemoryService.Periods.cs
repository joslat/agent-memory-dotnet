using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;

namespace AgentMemory.Core.Services;

internal sealed partial class LongTermMemoryService
{
    internal bool SupportsHistoricalPeriods => _factRepo is IPeriodFactRepository;
    internal IPeriodIdentityRepository? PeriodIdentities => _factRepo as IPeriodIdentityRepository;
    internal IPeriodRelationshipRepository? PeriodRelationships => _factRepo as IPeriodRelationshipRepository;

    internal async Task<ScoredFactSearchResult> SearchPeriodFactsAsync(
        float[] embedding, int limit, double minScore, MemoryScope scope, RecallOptions options,
        IReadOnlyList<string> relations, TimeWindow period, DateTimeOffset knownAt,
        CancellationToken cancellationToken = default)
    {
        var repository = (IPeriodFactRepository)_factRepo;
        var resolved = Resolve(scope, nameof(SearchPeriodFactsAsync));
        var mode = options.MaxDerivedFacts is null ? DerivedFactMode.Include : DerivedFactMode.Exclude;
        var scores = await SearchWithSharedBudgetAsync(resolved, limit, SharedKind.Fact,
            (owner, size) => repository.SearchPeriodAsync(embedding, period.StartUtc, period.EndUtc,
                knownAt, size, minScore, owner, cancellationToken, mode)).ConfigureAwait(false);
        var facts = scores.Select(s => s.Item).ToList();
        if (options.ExpandFactsByPredicate && options.MaxExpandedFacts > 0 && (facts.Count > 0 || relations.Count > 0))
        {
            var expansion = await repository.ExpandPeriodAsync(
                ExpansionPredicates(facts, relations), PriorityPredicates(relations),
                period.StartUtc, period.EndUtc, knownAt, options.MaxExpandedFacts,
                OwnRowsWhenSplit(resolved), cancellationToken, mode).ConfigureAwait(false);
            var seen = facts.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
            foreach (var fact in expansion)
            {
                if (!seen.Add(fact.FactId)) continue;
                var metadata = new Dictionary<string, object>(fact.Metadata, StringComparer.Ordinal)
                {
                    [Fact.RetrievalSourceMetadataKey] = Fact.RetrievalSourcePredicateExpansion
                };
                facts.Add(fact with { Metadata = metadata });
            }
        }

        if (options.MaxDerivedFacts is > 0)
        {
            var derived = await repository.SearchPeriodAsync(embedding, period.StartUtc, period.EndUtc, knownAt,
                options.MaxDerivedFacts.Value, minScore, OwnRowsWhenSplit(resolved), cancellationToken, DerivedFactMode.Only)
                .ConfigureAwait(false);
            facts.AddRange(derived.Select(s => s.Fact));
        }
        return new ScoredFactSearchResult(facts, scores);
    }
}
