using System.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;
using Microsoft.Extensions.Logging;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    private static int s_warnedNoScorer;

    /// <summary>
    /// PROFILE-YIELDS (<see cref="RecallOptions.FactSelectionDropsProfile"/>): set by the fact selection reader once a readable
    /// reply picked the facts, so recall knows the profile block may yield to them.
    /// </summary>
    internal sealed class FactSelectionOutcome
    {
        public bool Picked { get; set; }

        /// <summary>CHAIN-POOL: the owner's connections offered to the reader, read beside the fact search; null when off.</summary>
        public Task<IReadOnlyList<RecalledRelationship>>? Offered { get; init; }

        /// <summary>CHAIN-POOL: the offered connections the reader picked, in its order.</summary>
        public IReadOnlyList<RecalledRelationship> Connections { get; set; } = [];

        /// <summary>REFERENT-LANE: the owner's lines about the owner, read beside the fact search; null when off.</summary>
        public Task<OwnerLines>? OwnerLines { get; init; }

        /// <summary>REFERENT-LANE: how many of the referent's facts may follow the pool (the option's value); 0 when off.</summary>
        public int LaneSize { get; init; }

        /// <summary>REFERENT-LANE, RELATION-ANCHOR: the recall's scope, for the referent's names and facts.</summary>
        public MemoryScope? Scope { get; init; }

        /// <summary>REFERENT-LANE, RELATION-ANCHOR: the embedding the fact search used, which the referent's facts are ranked by.</summary>
        public float[]? QueryEmbedding { get; set; }

        /// <summary>
        /// REFERENT-LANE, RELATION-ANCHOR: the facts the first read added after the pool (the lane's, then the relation anchor's);
        /// empty when it added none.
        /// </summary>
        public IReadOnlyList<Fact> Lane { get; set; } = [];

        /// <summary>RELATION-ANCHOR: whether <see cref="RecallOptions.FactSelectionRelationAnchor"/> is on for this recall.</summary>
        public bool RelationAnchor { get; init; }

        /// <summary>RELATION-EDGES: whether <see cref="RecallOptions.FactSelectionRelationEdges"/> is on beside the anchor.</summary>
        public bool RelationEdges { get; init; }

        /// <summary>RELATION-ANCHOR: the owner's relation lines, read beside the fact search; null when off.</summary>
        public Task<RelationLines>? RelationLines { get; set; }

        /// <summary>
        /// RELATION-ANCHOR: what the first read told the reader about whom the question refers to (the relation anchor's
        /// referents, then the lane's), for the second read of <see cref="RecallOptions.FactSelectionExpansionRead"/>; empty when
        /// off or when it told nothing.
        /// </summary>
        public IReadOnlyList<ReferentLane.Referent> About { get; set; } = [];
    }

    /// <summary>CHAIN-POOL: a connection as the reader reads it, the form the writer states one in.</summary>
    internal static string ConnectionLine(RecalledRelationship r) =>
        $"{r.SourceName} -[{r.Relationship.RelationshipType}]-> {r.TargetName}";

    /// <summary>
    /// CHAIN-POOL: the owner's connections to offer, or none when the read failed or the store cannot read them; recall
    /// goes on as without them.
    /// </summary>
    private async Task<IReadOnlyList<RecalledRelationship>> OfferedConnectionsAsync(FactSelectionOutcome? outcome)
    {
        if (outcome?.Offered is not { } read) return [];
        try { return await read.ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (NotSupportedException) { return []; }
        catch (Exception error)
        {
            _logger.LogWarning(error, "Reading the owner's connections failed; the fact selection reader sees the facts alone.");
            return [];
        }
    }

    /// <summary>Tests: the no-scorer warning may be logged again.</summary>
    internal static void ResetNoScorerWarning() => Interlocked.Exchange(ref s_warnedNoScorer, 0);

    /// <summary>
    /// AREAS-P3-RERANK (<see cref="RecallOptions.FactRerankPool"/>): how many facts the fact search asks for. The pool size
    /// only when it is set, a passage scorer is registered, the pool is above <see cref="RecallOptions.MaxFacts"/> and
    /// predicate expansion is off; otherwise <see cref="RecallOptions.MaxFacts"/>, so the search is the one it always was.
    /// Opt-in: the sealed run of 12 December 2026 (strategy 18-areas/08) missed the bar for a default. A pool set above
    /// <see cref="RecallOptions.MaxFacts"/> with no scorer registered logs one warning a process.
    /// </summary>
    private int FactSearchLimit(int maxFacts, int? pool, bool expandByPredicate, bool select = false)
    {
        // FACT-SELECT: the selection reader chooses from the pool in place of the scorer, so it needs no scorer.
        if (select && _lineJudge is not null)
            return maxFacts > 0 && (pool ?? 0) > maxFacts && !expandByPredicate ? pool!.Value : maxFacts;
        if (_passageScorer is null)
        {
            if (pool > maxFacts && maxFacts > 0 && Interlocked.Exchange(ref s_warnedNoScorer, 1) == 0)
                _logger.LogWarning(
                    "RecallOptions.FactRerankPool is {Pool}, but no IPassageRelevanceScorer is registered; recall asks for MaxFacts ({MaxFacts}). Register one (for example AddOnnxPassageRelevanceScorer) or leave the option unset.",
                    pool, maxFacts);
            return maxFacts;
        }
        var size = pool ?? 0;
        return maxFacts > 0 && size > maxFacts && !expandByPredicate ? size : maxFacts;
    }

    /// <summary>
    /// AREAS-P3-RERANK: the passage scorer reads each pooled fact with the question, as "subject predicate object" (the text
    /// the measured replay scored), and recall keeps <paramref name="keep"/> of them, best first; ties keep the search's
    /// order. The scored list follows in lockstep. A question with no text, a spent latency budget or a scorer that fails or
    /// answers with the wrong count keeps the search's own top <paramref name="keep"/>. 36.3: when shared memory has its own
    /// budget, <paramref name="splitOwner"/> is the owner whose rows the pool holds: the search returned that owner's rows at
    /// the pool size and the shared rows at their own budget after them, so only the owner's rows are scored and cut, and
    /// the shared rows follow unchanged, as without the option. Null: one budget, all rows scored together.
    /// </summary>
    private async Task<(IReadOnlyList<Fact> Facts, IReadOnlyList<(Fact Fact, double Score)> Scores)> RerankFactPoolAsync(
        string? question, IReadOnlyList<Fact> facts, IReadOnlyList<(Fact Fact, double Score)> scores, int keep,
        string? splitOwner, TimeSpan? remaining, CancellationToken cancellationToken, bool select = false, bool picksOnly = false,
        FactSelectionOutcome? outcome = null)
    {
        var shared = splitOwner is null ? [] : facts.Where(f => !string.Equals(f.OwnerId, splitOwner, StringComparison.Ordinal)).ToArray();
        if (shared.Length > 0) facts = facts.Where(f => string.Equals(f.OwnerId, splitOwner, StringComparison.Ordinal)).ToArray();

        (IReadOnlyList<Fact>, IReadOnlyList<(Fact, double)>) Top(IReadOnlyList<Fact> kept)
        {
            var chosen = kept.Concat(shared).ToArray();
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
            if (select && _lineJudge is not null)
                return Top(await SelectFactsAsync(question!, facts, passages, keep, searchTop, token, picksOnly, outcome, cancellationToken).ConfigureAwait(false));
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

    /// <summary>ONE-DECISION is on: the reader picks alone, and what recall adds after its picks is read too.</summary>
    private bool ReadsExpansion(RecallOptions o) =>
        o.FactSelectionExpansionRead && o.FactSelectionReader && o.FactSelectionPicksOnly && _lineJudge is not null;

    /// <summary>
    /// ONE-DECISION (<see cref="RecallOptions.FactSelectionExpansionRead"/>): the reader reads its pool again with the facts
    /// recall added after its picks that the pool did not hold after it; the facts are its picks (the owner's), then the other owners'
    /// facts recall kept beside them. A reply it cannot read, a failed call or a spent budget keeps
    /// <paramref name="expanded"/> (the picks, then the expanded facts), as without the option. RELATION-ANCHOR:
    /// <paramref name="about"/>, what the first read was told about whom the question refers to, is told again; null (the
    /// option off) tells nothing, as before.
    /// </summary>
    private async Task<IReadOnlyList<Fact>> ReadExpansionAsync(string? question, IReadOnlyList<Fact> pool, IReadOnlyList<Fact> picked,
        IReadOnlyList<Fact> expanded, int keep, string? splitOwner, TimeSpan? remaining, CancellationToken cancellationToken,
        IReadOnlyList<ReferentLane.Referent>? about = null)
    {
        if (string.IsNullOrWhiteSpace(question) || remaining is { } left && left <= TimeSpan.Zero) return expanded;
        bool Own(Fact f) => splitOwner is null || string.Equals(f.OwnerId, splitOwner, StringComparison.Ordinal);
        var own = pool.Where(Own).ToArray();
        var held = own.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
        var pickedIds = picked.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
        var added = expanded.Where(f => !pickedIds.Contains(f.FactId)).ToArray();
        // The reader reads the owner's facts only, as the first read did: another owner's additions keep following the picks.
        var fresh = added.Where(f => Own(f) && held.Add(f.FactId)).ToArray();
        var lines = own.Concat(fresh).ToArray();
        var shared = picked.Where(f => !Own(f)).Concat(added.Where(f => !Own(f))).ToArray();

        using var expiry = remaining is not null ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        if (expiry is not null) expiry.CancelAfter(remaining!.Value);
        try
        {
            var chosen = await SelectFactsAsync(question!, lines, lines.Select(NamesakeLineJudge.FactText).ToArray(), keep + fresh.Length,
                expanded, expiry?.Token ?? cancellationToken, picksOnly: true, about: about).ConfigureAwait(false);
            if (ReferenceEquals(chosen, expanded)) return expanded;
            Activity.Current?.SetTag("memory.recall.fact_select.expansion_read", fresh.Length);
            Activity.Current?.SetTag("memory.recall.fact_select.expansion_kept", chosen.Count(f => added.Any(a => a.FactId == f.FactId)));
            return chosen.Concat(shared.Where(f => !chosen.Any(c => c.FactId == f.FactId))).DistinctBy(f => f.FactId).ToArray();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Activity.Current?.SetTag("memory.recall.fact_select.expansion_read_expired", true);
            return expanded;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "The fact selection reader failed on the expanded facts; recall keeps them after its picks.");
            return expanded;
        }
    }

    /// <summary>
    /// FACT-SELECT (<see cref="RecallOptions.FactSelectionReader"/>): one reader call chooses from the pool; its picks come
    /// first, then the search's order, without the lines it names as about another one (<see cref="FactSelectionReader"/>).
    /// A reply it cannot read keeps the search's own top <paramref name="keep"/>. A failed call throws to the caller, which
    /// keeps the search's top as it does for a failing scorer. PICKS-ONLY (<paramref name="picksOnly"/>,
    /// <see cref="RecallOptions.FactSelectionPicksOnly"/>): the picks alone, with no fill from the search's order. REFERENT-LANE
    /// (<see cref="RecallOptions.FactSelectionReferentLane"/>, the first read only): the referent's facts the pool lacks follow
    /// the pool's facts, the reader is told whom the question refers to, and it chooses among both; the fill stays the pool's.
    /// RELATION-ANCHOR (<see cref="RecallOptions.FactSelectionRelationAnchor"/>, the first read): the referents' strict facts
    /// follow the pool's and the lane's, and the reader is told the relation anchor's referents, then the lane's; the fill stays
    /// the pool's. <paramref name="about"/> (ONE-DECISION's second read, with the option on): what the first read was told.
    /// <paramref name="cancellationToken"/> is the caller's: <paramref name="token"/> may also end with the latency budget.
    /// </summary>
    private async Task<IReadOnlyList<Fact>> SelectFactsAsync(string question, IReadOnlyList<Fact> facts,
        IReadOnlyList<string> passages, int keep, IReadOnlyList<Fact> searchTop, CancellationToken token, bool picksOnly = false,
        FactSelectionOutcome? outcome = null, CancellationToken cancellationToken = default,
        IReadOnlyList<ReferentLane.Referent>? about = null)
    {
        var offered = await OfferedConnectionsAsync(outcome).ConfigureAwait(false);
        var lane = await ReadReferentLaneAsync(question, facts, outcome, token, cancellationToken).ConfigureAwait(false);
        var pooled = facts.Count;
        if (lane is not null)
        {
            facts = [.. facts, .. lane.Facts];
            passages = [.. passages, .. lane.Facts.Select(NamesakeLineJudge.FactText)];
            outcome!.Lane = lane.Facts;
        }
        var told = lane?.About;
        var anchored = await ReadRelationAnchorAsync(question, facts, outcome, token, cancellationToken).ConfigureAwait(false);
        if (anchored is not null)
        {
            facts = [.. facts, .. anchored.Facts];
            passages = [.. passages, .. anchored.Facts.Select(NamesakeLineJudge.FactText)];
            outcome!.Lane = [.. outcome.Lane, .. anchored.Facts];
            if (anchored.About.Count > 0) told = RelationAnchor.Merge(anchored.About, lane?.About);
        }
        if (outcome is { RelationAnchor: true }) outcome.About = told ?? [];
        if (outcome is null && about is { Count: > 0 }) told = about;
        if (offered.Count > 0) passages = passages.Concat(offered.Select(ConnectionLine)).ToArray();
        var reply = await TimedAsync("memory.recall.fact_select", () => _lineJudge!.GetDecisionAsync(new IdentityAdjudicationRequest
        {
            SystemInstructions = told is null ? FactSelectionReader.Instructions : ReferentLane.WithAbout(FactSelectionReader.Instructions),
            DataJson = FactSelectionReader.Data(question, passages, told),
            MaxOutputTokens = FactSelectionReader.OutputTokens,
            VerdictReply = true,
        }, token)).ConfigureAwait(false);
        if (FactSelectionReader.Read(reply, facts.Count + offered.Count) is not { } read)
        {
            Activity.Current?.SetTag("memory.recall.fact_select.unreadable", true);
            return searchTop;
        }
        if (offered.Count > 0)
        {
            // CHAIN-POOL: the lines after the facts are the connections; the facts are chosen among the facts alone, as before.
            var connections = FactSelectionReader.Choose(facts.Count + offered.Count, read.Use, read.Other, RecallOptions.MaxPickedConnections, pad: false)
                .Where(i => i >= facts.Count).Select(i => offered[i - facts.Count]).Take(RecallOptions.MaxPickedConnections).ToArray();
            outcome!.Connections = connections;
            Activity.Current?.SetTag("memory.recall.fact_select.connections", offered.Count);
            Activity.Current?.SetTag("memory.recall.fact_select.connections_picked", connections.Length);
            read = (read.Use.Where(i => i < facts.Count).ToArray(), read.Other.Where(i => i < facts.Count).ToHashSet());
        }
        var chosen = FactSelectionReader.Choose(facts.Count, read.Use, read.Other, keep, pad: !picksOnly, padCount: pooled).Select(i => facts[i]).ToArray();
        if (lane is not null) Activity.Current?.SetTag("memory.recall.referent_lane.picked", chosen.Count(f => lane.Facts.Contains(f)));
        if (anchored is not null) Activity.Current?.SetTag("memory.recall.relation_anchor.picked", chosen.Count(f => anchored.Facts.Contains(f)));
        if (picksOnly) Activity.Current?.SetTag("memory.recall.fact_select.picks_only", true);
        if (outcome is not null) outcome.Picked = true;
        Activity.Current?.SetTag("memory.recall.fact_select.pool", facts.Count);
        Activity.Current?.SetTag("memory.recall.fact_select.picked", read.Use.Count);
        Activity.Current?.SetTag("memory.recall.fact_select.other", read.Other.Count);
        Activity.Current?.SetTag("memory.recall.fact_select.changed", chosen.Count(f => !searchTop.Contains(f)));
        return chosen;
    }
}
