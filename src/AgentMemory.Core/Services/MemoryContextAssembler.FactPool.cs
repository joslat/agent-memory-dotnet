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

    /// <summary>What the fact selection reader reads and adds beside the fact search (the referent lane, the relation anchor).</summary>
    internal sealed class FactSelectionOutcome
    {
        /// <summary>REFERENT-LANE: the owner's lines about the owner, read beside the fact search; null when off.</summary>
        public Task<OwnerLines>? OwnerLines { get; init; }

        /// <summary>REFERENT-LANE: how many of the referent's facts may follow the pool (the option's value); 0 when off.</summary>
        public int LaneSize { get; init; }

        /// <summary>READERS-TOGETHER (<see cref="RecallOptions.ReadersTogether"/>): the lane's and the anchor's calls start at once.</summary>
        public bool Together { get; init; }

        /// <summary>REFERENT-LANE, RELATION-ANCHOR: the recall's scope, for the referent's names and facts.</summary>
        public MemoryScope? Scope { get; init; }

        /// <summary>REFERENT-LANE, RELATION-ANCHOR: the embedding the fact search used, which the referent's facts are ranked by.</summary>
        public float[]? QueryEmbedding { get; set; }

        /// <summary>
        /// REFERENT-LANE, RELATION-ANCHOR: the facts the first read added after the pool (the lane's, then the relation anchor's);
        /// empty when it added none.
        /// </summary>
        public IReadOnlyList<Fact> Lane { get; set; } = [];

        /// <summary>
        /// PROFILE-GATE (<see cref="RecallOptions.FactSelectionProfileMinPicks"/>): how many of the reader's own picks a readable
        /// reply put in the context; null until a reply is read, so a failed or unreadable read keeps the profile.
        /// </summary>
        public int? PicksKept { get; set; }

        /// <summary>RELATION-ANCHOR: whether <see cref="RecallOptions.FactSelectionRelationAnchor"/> is on for this recall.</summary>
        public bool RelationAnchor { get; init; }

        /// <summary>RELATION-EDGES: whether <see cref="RecallOptions.FactSelectionRelationEdges"/> is on beside the anchor.</summary>
        public bool RelationEdges { get; init; }

        /// <summary>RELATION-ANCHOR: the owner's relation lines, read beside the fact search; null when off.</summary>
        public Task<RelationLines>? RelationLines { get; set; }

        /// <summary>TRACE-2b: the recall's identity trace, for the lane and the anchor; null when no sink is registered.</summary>
        public RecallTrace? Trace { get; init; }
    }

    /// <summary>
    /// TRACE-2b: the Select record of a pool the search's own top was kept from. Only called with a trace in hand: the ids
    /// and codes are built here, after that test.
    /// </summary>
    private static void TraceSelect(RecallTrace trace, string component, string decision, IReadOnlyList<Fact> input,
        IReadOnlyList<Fact> output, long started, params string[] reasons) =>
        trace.Emit(IdentityTraceStage.Select, component, decision, inputIds: RecallTrace.Ids(input), outputIds: RecallTrace.Ids(output),
            reasonCodes: reasons, started: started);

    /// <summary>TRACE-2b: the selection reader is on but no adjudicator is registered: the search's own facts are kept, nothing is read.</summary>
    private static void TraceNoReader(RecallTrace trace, IReadOnlyList<Fact> facts) =>
        TraceSelect(trace, "FactSelectionReader", "no_reader", facts, facts, 0, "no_reader", "fell_back_to_search_top");

    private int _selectionReaderMissingWarned;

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
        // Review 10 step 3: switched on with no adjudicator registered, the reader used to be skipped in silence, and the only
        // warning asked for a passage scorer. Said once per assembler; what recall returns is unchanged.
        if (select && Interlocked.Exchange(ref _selectionReaderMissingWarned, 1) == 0)
            _logger.LogWarning(
                "RecallOptions.FactSelectionReader is on but no IIdentityAdjudicator is registered, so recall's facts are not "
                + "chosen by the reader; {Fallback}. Register an identity adjudicator (evidence-based identity with a chat "
                + "client) or turn the option off.",
                _passageScorer is null ? "the fact search's own top MaxFacts are kept" : "the registered passage scorer ranks the pool");
        if (_passageScorer is null)
        {
            if (!select && pool > maxFacts && maxFacts > 0 && Interlocked.Exchange(ref s_warnedNoScorer, 1) == 0)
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
        FactSelectionOutcome? outcome = null, bool complete = false, int pickCap = 0, RecallTrace? trace = null,
        MemoryProjectionOptions? historyNotes = null)
    {
        var started = trace is null ? 0 : IdentityTrace.Start();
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
        {
            if (trace is not null)
                TraceSelect(trace, select && _lineJudge is not null ? "FactSelectionReader" : "PassageScorer", "search_top", facts, searchTop, started,
                    facts.Count == 0 ? "empty_pool" : string.IsNullOrWhiteSpace(question) ? "no_question" : "latency_budget_spent",
                    "max_facts_cut:" + keep);
            return Top(searchTop);
        }

        using var expiry = remaining is not null ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        if (expiry is not null) expiry.CancelAfter(remaining!.Value);
        var token = expiry?.Token ?? cancellationToken;
        try
        {
            var passages = facts.Select(NamesakeLineJudge.FactText).ToArray();
            if (select && _lineJudge is not null)
                return Top(await SelectFactsAsync(question!, facts, passages, keep, searchTop, token, picksOnly, outcome, cancellationToken, complete, pickCap, trace,
                    historyNotes).ConfigureAwait(false));
            var scored = await TimedAsync("memory.recall.fact_rerank",
                () => _passageScorer!.ScoreAsync(question!, passages, token)).ConfigureAwait(false);
            if (scored.Count != facts.Count)
            {
                _logger.LogWarning("The passage scorer returned {Returned} scores for {Asked} facts; the search's order is kept.",
                    scored.Count, facts.Count);
                if (trace is not null)
                    TraceSelect(trace, "PassageScorer", "search_top", facts, searchTop, started, "scorer_wrong_count", "max_facts_cut:" + keep,
                        select ? "no_reader" : "scorer_only");
                return Top(searchTop);
            }
            var chosen = Enumerable.Range(0, facts.Count)
                .OrderByDescending(i => scored[i]).ThenBy(i => i)
                .Take(keep).Select(i => facts[i]).ToArray();
            Activity.Current?.SetTag("memory.recall.fact_rerank.pool", facts.Count);
            Activity.Current?.SetTag("memory.recall.fact_rerank.changed", chosen.Count(f => !searchTop.Contains(f)));
            if (trace is not null)
                TraceSelect(trace, "PassageScorer", "scored", facts, chosen, started, "pool:" + facts.Count, "max_facts_cut:" + keep,
                    select ? "no_reader" : "scorer_only");
            return Top(chosen);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Activity.Current?.SetTag("memory.recall.fact_rerank.expired", true);
            if (trace is not null)
                TraceSelect(trace, select && _lineJudge is not null ? "FactSelectionReader" : "PassageScorer",
                    select && _lineJudge is not null ? "reader_expired" : "scorer_expired", facts, searchTop, started,
                    "latency_budget_spent", "fell_back_to_search_top", "max_facts_cut:" + keep);
            return Top(searchTop);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "The passage scorer failed; recall keeps the fact search's own order.");
            if (trace is not null)
                TraceSelect(trace, select && _lineJudge is not null ? "FactSelectionReader" : "PassageScorer",
                    select && _lineJudge is not null ? "reader_failed" : "scorer_failed", facts, searchTop, started,
                    "fell_back_to_search_top", "max_facts_cut:" + keep);
            return Top(searchTop);
        }
    }

    /// <summary>READERS-TOGETHER: the facts the relation anchor must not add again, the pool and the lane's, once the lane is read.</summary>
    private static async Task<IReadOnlyList<Fact>> HeldAfterLaneAsync(IReadOnlyList<Fact> pool, Task<LaneLines?> laneRead) =>
        await laneRead.ConfigureAwait(false) is { } lane ? [.. pool, .. lane.Facts] : pool;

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
    /// the pool's.
    /// <paramref name="cancellationToken"/> is the caller's: <paramref name="token"/> may also end with the latency budget.
    /// </summary>
    private async Task<IReadOnlyList<Fact>> SelectFactsAsync(string question, IReadOnlyList<Fact> facts,
        IReadOnlyList<string> passages, int keep, IReadOnlyList<Fact> searchTop, CancellationToken token, bool picksOnly = false,
        FactSelectionOutcome? outcome = null, CancellationToken cancellationToken = default, bool complete = false, int pickCap = 0,
        RecallTrace? trace = null, MemoryProjectionOptions? historyNotes = null)
    {
        var started = trace is null ? 0 : IdentityTrace.Start();
        var pooled = facts.Count;
        LaneLines? lane;
        AnchoredLines? anchored;
        if (outcome is { Together: true })
        {
            // READERS-TOGETHER: the anchor's request does not need the lane's reply; only its evidence read, after its call,
            // needs the facts the lane brought.
            var pool = facts;
            var laneRead = ReadReferentLaneAsync(question, pool, outcome, token, cancellationToken);
            var anchorRead = ReadRelationAnchorAsync(question, HeldAfterLaneAsync(pool, laneRead), outcome, token, cancellationToken);
            await Task.WhenAll(laneRead, anchorRead).ConfigureAwait(false);
            lane = await laneRead.ConfigureAwait(false);
            anchored = await anchorRead.ConfigureAwait(false);
        }
        else
        {
            lane = await ReadReferentLaneAsync(question, facts, outcome, token, cancellationToken).ConfigureAwait(false);
            anchored = null;
        }
        if (lane is not null)
        {
            facts = [.. facts, .. lane.Facts];
            passages = [.. passages, .. lane.Facts.Select(NamesakeLineJudge.FactText)];
            outcome!.Lane = lane.Facts;
        }
        var told = lane?.About;
        if (outcome is not { Together: true })
            anchored = await ReadRelationAnchorAsync(question, Task.FromResult(facts), outcome, token, cancellationToken).ConfigureAwait(false);
        if (anchored is not null)
        {
            facts = [.. facts, .. anchored.Facts];
            passages = [.. passages, .. anchored.Facts.Select(NamesakeLineJudge.FactText)];
            outcome!.Lane = [.. outcome.Lane, .. anchored.Facts];
            if (anchored.About.Count > 0) told = RelationAnchor.Merge(anchored.About, lane?.About);
        }
        // HISTORY-NOTES (RecallOptions.FactSelectionHistoryNotes): each line with the supersession note the prompt will give it,
        // so a line holding an old value does not read as the present; off, the lines as before.
        var (shown, noted) = historyNotes is null ? (passages, 0) : await WithHistoryNotesAsync(facts, passages, historyNotes, token).ConfigureAwait(false);
        // READER-COMPLETE (RecallOptions.FactSelectionComplete): the same request with the complete text; off, as before.
        var instructions = complete ? FactSelectionReader.CompleteInstructions : FactSelectionReader.Instructions;
        var reply = await TimedAsync("memory.recall.fact_select", () => _lineJudge!.GetDecisionAsync(new IdentityAdjudicationRequest
        {
            SystemInstructions = told is null ? instructions : ReferentLane.WithAbout(instructions),
            DataJson = FactSelectionReader.Data(question, shown, told),
            MaxOutputTokens = FactSelectionReader.OutputTokens,
            VerdictReply = true,
        }, token)).ConfigureAwait(false);
        if (FactSelectionReader.Read(reply, facts.Count) is not { } read)
        {
            Activity.Current?.SetTag("memory.recall.fact_select.unreadable", true);
            if (trace is not null)
                TraceSelect(trace, "FactSelectionReader", "unreadable", facts, searchTop, started, "unreadable_reply", "fell_back_to_search_top",
                    "max_facts_cut:" + keep, "pool:" + pooled);
            return searchTop;
        }
        // PICK-CAP (RecallOptions.FactSelectionPickCap): under picks-only, the reader's picks past the search's keep, up to the cap.
        var kept = picksOnly && pickCap > keep ? pickCap : keep;
        var chosen = FactSelectionReader.Choose(facts.Count, read.Use, read.Other, kept, pad: !picksOnly, padCount: pooled).Select(i => facts[i]).ToArray();
        // PROFILE-GATE: the reader's own picks among the kept facts (its numbers are the shown lines, from 1; fill does not count).
        if (outcome is not null)
        {
            var own = read.Use.Where(n => n >= 1 && n <= facts.Count).Select(n => facts[n - 1]).ToHashSet();
            outcome.PicksKept = chosen.Count(own.Contains);
        }
        if (lane is not null) Activity.Current?.SetTag("memory.recall.referent_lane.picked", chosen.Count(f => lane.Facts.Contains(f)));
        if (anchored is not null) Activity.Current?.SetTag("memory.recall.relation_anchor.picked", chosen.Count(f => anchored.Facts.Contains(f)));
        if (picksOnly) Activity.Current?.SetTag("memory.recall.fact_select.picks_only", true);
        Activity.Current?.SetTag("memory.recall.fact_select.pool", facts.Count);
        Activity.Current?.SetTag("memory.recall.fact_select.picked", read.Use.Count);
        Activity.Current?.SetTag("memory.recall.fact_select.other", read.Other.Count);
        Activity.Current?.SetTag("memory.recall.fact_select.changed", chosen.Count(f => !searchTop.Contains(f)));
        if (trace is not null)
        {
            var ownIds = read.Use.Where(n => n >= 1 && n <= facts.Count).Select(n => facts[n - 1].FactId).ToHashSet(StringComparer.Ordinal);
            var ownKept = chosen.Count(f => ownIds.Contains(f.FactId));
            var reasons = new List<string>(10)
            {
                "pool:" + pooled, "shown:" + facts.Count, "limit:" + kept, "reader_picks:" + ownIds.Count, "reader_other:" + read.Other.Count,
                "own_kept:" + ownKept, "filled_from_search:" + (chosen.Length - ownKept),
            };
            if (ownKept < ownIds.Count) reasons.Add("picks_dropped:" + (ownIds.Count - ownKept));
            if (picksOnly) reasons.Add("picks_only");
            if (complete) reasons.Add("complete_instructions");
            if (lane is not null) reasons.Add("referent_lane_added:" + lane.Facts.Count);
            if (anchored is not null) reasons.Add("relation_anchor_added:" + anchored.Facts.Count);
            if (historyNotes is not null) reasons.Add("history_notes:" + noted);
            TraceSelect(trace, "FactSelectionReader", "picked", facts, chosen, started, [.. reasons]);
        }
        return chosen;
    }

    /// <summary>
    /// HISTORY-NOTES: <paramref name="lines"/> (one per fact of <paramref name="facts"/>, in the same order) with each fact's
    /// supersession note appended, as <see cref="Projection.SupersessionProjectionFeature"/> will render it in the prompt, and
    /// how many lines got one. Only when that feature is registered and on for <paramref name="projection"/>: otherwise the
    /// prompt shows no note, and neither does the reader. A failed read leaves the lines bare (the reader still runs).
    /// </summary>
    private async Task<(IReadOnlyList<string> Lines, int Noted)> WithHistoryNotesAsync(IReadOnlyList<Fact> facts,
        IReadOnlyList<string> lines, MemoryProjectionOptions projection, CancellationToken token)
    {
        var feature = _projector.Features.OfType<Projection.SupersessionProjectionFeature>().FirstOrDefault();
        if (feature is null || !feature.IsEnabled(projection))
        {
            _logger.LogDebug("Fact reader: history notes are on but the supersession projection is off; the lines are shown bare.");
            return (lines, 0);
        }
        IReadOnlyDictionary<string, string> notes;
        try
        {
            notes = await feature.NotesAsync(facts, projection.MaxSupersessionChain, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Fact reader: reading the pool's supersession history failed; the lines are shown bare.");
            return (lines, 0);
        }
        var shown = lines.Select((line, i) => notes.TryGetValue(facts[i].FactId, out var note) ? line + " " + note : line).ToArray();
        var noted = facts.Count(f => notes.ContainsKey(f.FactId));
        _logger.LogDebug("Fact reader: history notes on {Noted} of {Lines} lines.", noted, lines.Count);
        return (shown, noted);
    }
}
