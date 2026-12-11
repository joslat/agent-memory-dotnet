using System.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Resolution;
using Microsoft.Extensions.Logging;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    /// <summary>
    /// AREAS-P3-RERANK (<see cref="RecallOptions.FactRerankPool"/>): how many facts the live fact search asks for. The pool
    /// size only when a passage scorer is registered, the pool is above <see cref="RecallOptions.MaxFacts"/> and predicate
    /// expansion is off; otherwise <see cref="RecallOptions.MaxFacts"/>, so the search is the one it always was.
    /// </summary>
    private int FactSearchLimit(int maxFacts, int pool, bool expandByPredicate) =>
        _passageScorer is not null && maxFacts > 0 && pool > maxFacts && !expandByPredicate ? pool : maxFacts;

    /// <summary>
    /// AREAS-P3-RERANK: the passage scorer reads each pooled fact with the question, as "subject predicate object" (the text
    /// the measured replay scored), and recall keeps <paramref name="keep"/> of them, best first; ties keep the search's
    /// order. The scored list follows in lockstep. A question with no text, a spent latency budget or a scorer that fails or
    /// answers with the wrong count keeps the search's own top <paramref name="keep"/>.
    /// </summary>
    private async Task<(IReadOnlyList<Fact> Facts, IReadOnlyList<(Fact Fact, double Score)> Scores)> RerankFactPoolAsync(
        string? question, IReadOnlyList<Fact> facts, IReadOnlyList<(Fact Fact, double Score)> scores, int keep,
        TimeSpan? remaining, CancellationToken cancellationToken)
    {
        (IReadOnlyList<Fact>, IReadOnlyList<(Fact, double)>) Top(IReadOnlyList<Fact> chosen)
        {
            var ids = chosen.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
            var order = chosen.Select((f, i) => (f.FactId, i)).ToDictionary(x => x.FactId, x => x.i, StringComparer.Ordinal);
            return (chosen, scores.Where(s => ids.Contains(s.Fact.FactId)).OrderBy(s => order[s.Fact.FactId]).ToArray());
        }

        var searchTop = facts.Take(keep).ToArray();
        if (facts.Count == 0 || string.IsNullOrWhiteSpace(question) || remaining is { } left && left <= TimeSpan.Zero)
            return Top(searchTop);

        using var expiry = remaining is not null ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        if (expiry is not null) expiry.CancelAfter(remaining!.Value);
        var token = expiry?.Token ?? cancellationToken;
        try
        {
            var passages = facts.Select(NamesakeLineJudge.FactText).ToArray();
            var scored = await TimedAsync("memory.recall.fact_rerank",
                () => _passageScorer!.ScoreAsync(question!, passages, token)).ConfigureAwait(false);
            if (scored.Count != facts.Count)
            {
                _logger.LogWarning("The passage scorer returned {Returned} scores for {Asked} facts; the search's order is kept.",
                    scored.Count, facts.Count);
                return Top(searchTop);
            }
            var chosen = Enumerable.Range(0, facts.Count)
                .OrderByDescending(i => scored[i]).ThenBy(i => i)
                .Take(keep).Select(i => facts[i]).ToArray();
            Activity.Current?.SetTag("memory.recall.fact_rerank.pool", facts.Count);
            Activity.Current?.SetTag("memory.recall.fact_rerank.changed", chosen.Count(f => !searchTop.Contains(f)));
            return Top(chosen);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Activity.Current?.SetTag("memory.recall.fact_rerank.expired", true);
            return Top(searchTop);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "The passage scorer failed; recall keeps the fact search's own order.");
            return Top(searchTop);
        }
    }
}
