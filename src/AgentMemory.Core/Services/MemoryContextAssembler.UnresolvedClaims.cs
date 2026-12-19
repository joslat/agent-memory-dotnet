using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using Microsoft.Extensions.Logging;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    // Both claims of an unresolved pair leave the final facts: a hedged edit the claim lifecycle declined, or a claim an
    // undecided person contradicts. Neither is current until a later statement settles it. A lookup that cannot finish
    // keeps the facts, like the other recall checks.
    private async Task<IReadOnlyList<Fact>> WithholdUnresolvedClaimsAsync(IReadOnlyList<Fact> facts, string ownerId,
        TimeSpan? remaining, CancellationToken cancellationToken)
    {
        if (_messages is not IContestedFactRepository repository || remaining <= TimeSpan.Zero) return facts;
        var ids = facts.Select(f => f.FactId).Distinct(StringComparer.Ordinal).ToArray();
        var contested = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var chunk in ids.Chunk(64))
            {
                var found = await Observed(TimedAsync("memory.recall.unresolved-claims",
                    () => repository.ReadContestedFactsAsync(chunk, ownerId, remaining, cancellationToken))).ConfigureAwait(false);
                if (found is null) return facts;
                contested.UnionWith(found);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Unresolved claim check failed ({ErrorType}).", error.GetType().Name);
            return facts;
        }
        return contested.Count == 0 ? facts : facts.Where(f => !contested.Contains(f.FactId)).ToArray();
    }
}
