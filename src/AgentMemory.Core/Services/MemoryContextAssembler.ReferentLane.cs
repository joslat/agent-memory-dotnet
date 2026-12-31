using System.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Resolution;
using Microsoft.Extensions.Logging;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    /// <summary>REFERENT-LANE: the owner's lines about the owner, and the words that mean the owner.</summary>
    internal sealed record OwnerLines(IReadOnlyList<Fact> Lines, ReferentLane.Owner Owner);

    /// <summary>REFERENT-LANE: the referent's facts the reader's pool lacks, and what the reader is told about whom they are.</summary>
    internal sealed record LaneLines(IReadOnlyList<Fact> Facts, IReadOnlyList<ReferentLane.Referent> About);

    /// <summary>
    /// REFERENT-LANE: the rows each owner read asks for. The read finds the facts whose subject or object CONTAINS a word; only
    /// those whose end is the owner are kept, so it asks for twice the lines kept.
    /// </summary>
    private const int OwnerReadLimit = 2 * RecallOptions.MaxReferentLaneOwnerLines;

    /// <summary>
    /// REFERENT-LANE: the rows the referent read asks for. The read finds the facts whose subject or object CONTAINS a name, the
    /// closest first; the whole-word test and the pool's texts then leave some out, so it asks for four times the lane and 40.
    /// </summary>
    private static int LaneReadLimit(int size) => (int)Math.Min(1000L, 4L * size + 40);

    /// <summary>
    /// REFERENT-LANE (<see cref="RecallOptions.FactSelectionReferentLane"/>), first half, started beside the fact search: the
    /// owner's live facts whose subject or object is the owner, in the store's order (oldest first), each text once, at most
    /// <see cref="RecallOptions.MaxReferentLaneOwnerLines"/>. The store-aware writer calls the owner "user" until a stored naming
    /// fact gives a plain name, and by that name after; so the name of the latest such fact (as the writer reads it) means the
    /// owner too, and the facts under it are read in a second read.
    /// </summary>
    private async Task<OwnerLines> ReadOwnerLinesAsync(MemoryScope scope, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var read = await TimedAsync("memory.recall.referent_lane.owner", () => _longTerm.FindOwnerFactsMentioningAsync(
            [ReferentLane.OwnerWord], null, [], OwnerReadLimit, now, scope, cancellationToken)).ConfigureAwait(false);
        var naming = read
            .Where(f => MemoryUserNames.IsSelf(f.Subject) && MemoryUserNames.IsNamingPredicate(f.Predicate) && !string.IsNullOrWhiteSpace(f.Object))
            .OrderByDescending(f => f.CreatedAtUtc).FirstOrDefault();
        var name = MemoryUserNames.PlainName(naming?.Object);
        var owner = new ReferentLane.Owner(name);
        IReadOnlyList<Fact> rows = read;
        if (name is not null)
        {
            var spelled = name.ToLowerInvariant();
            var named = await TimedAsync("memory.recall.referent_lane.owner", () => _longTerm.FindOwnerFactsMentioningAsync(
                [.. owner.Forms.Where(f => f != ReferentLane.OwnerWord).Concat(spelled.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Distinct(StringComparer.Ordinal)],
                null, [], OwnerReadLimit, now, scope, cancellationToken)).ConfigureAwait(false);
            // The store's order across both reads, as each read orders its own rows.
            rows = [.. read.Concat(named).DistinctBy(f => f.FactId)
                .OrderBy(f => f.CreatedAtUtc)
                .ThenBy(f => f.Subject.ToLowerInvariant(), StringComparer.Ordinal).ThenBy(f => f.Predicate.ToLowerInvariant(), StringComparer.Ordinal)
                .ThenBy(f => f.Object.ToLowerInvariant(), StringComparer.Ordinal).ThenBy(f => f.FactId, StringComparer.Ordinal)];
        }
        return new OwnerLines(
            [.. rows.Where(f => Live(f, now) && owner.Holds(f)).DistinctBy(NamesakeLineJudge.FactText).Take(RecallOptions.MaxReferentLaneOwnerLines)],
            owner);
    }

    /// <summary>REFERENT-LANE: not closed and not ended, as the connection hop reads a person's facts; the store reads so too.</summary>
    private static bool Live(Fact fact, DateTimeOffset now) => fact.InvalidatedAtUtc is null && (fact.ValidUntil is null || fact.ValidUntil > now);

    /// <summary>
    /// REFERENT-LANE, second half, in the fact selection reader's first read: one pick-only call through the reader's judge
    /// chooses the owner lines that say whom the question refers to; the names on their other end (and the names and aliases of
    /// a stored entity with that name) are the referent's forms. A question that holds none of them gets the owner's live facts
    /// that name them and that <paramref name="pool"/> lacks, the closest to the question first, at most the option's value.
    /// Null, and the reader reads its pool as without the option, when nothing was read, the reply names nobody, the
    /// question names the referent, no such fact is left, a read or the call fails, a store cannot read facts by name, or
    /// <paramref name="token"/> ends with the latency budget.
    /// </summary>
    private async Task<LaneLines?> ReadReferentLaneAsync(string question, IReadOnlyList<Fact> pool, FactSelectionOutcome? outcome,
        CancellationToken token, CancellationToken cancellationToken)
    {
        if (outcome is not { OwnerLines: { } ownerRead, LaneSize: > 0, Scope: { } scope } || _lineJudge is null) return null;
        var size = outcome.LaneSize;
        // TRACE-2b: the recall's trace (null with no sink), its clock, and the stored entities the referent's names were found as.
        var trace = outcome.Trace;
        var started = trace is null ? 0 : IdentityTrace.Start();
        List<string>? matched = trace is null ? null : [];
        try
        {
            var mine = await ownerRead.WaitAsync(token).ConfigureAwait(false);
            if (mine.Lines.Count == 0)
            {
                trace?.Emit(IdentityTraceStage.Connect, "ReferentLane", "nobody", reasonCodes: ["no_owner_lines"], started: started);
                return null;
            }
            var reply = await TimedAsync("memory.recall.referent_lane.anchor", () => _lineJudge.GetDecisionAsync(new IdentityAdjudicationRequest
            {
                SystemInstructions = ReferentLane.AnchorInstructions,
                DataJson = FactSelectionReader.Data(question, [.. mine.Lines.Select(NamesakeLineJudge.FactText)]),
                MaxOutputTokens = ReferentLane.AnchorOutputTokens,
                VerdictReply = true,
            }, token)).ConfigureAwait(false);
            var refs = ReferentLane.ReadRefs(reply, mine.Lines.Count);
            var names = refs.SelectMany(r => r.Lines).Distinct().ToDictionary(n => n, n => ReferentLane.Names(mine.Lines[n - 1], mine.Owner));
            var spellings = await SpellingsAsync(names.Values.SelectMany(n => n), scope, token, matched).ConfigureAwait(false);

            var forms = new List<ReferentLane.Name>();
            var about = new List<ReferentLane.Referent>();
            foreach (var reference in refs)
            {
                var each = reference.Lines.Select(n => ReferentLane.Forms(names[n], mine.Owner, spellings)).ToArray();
                if (each.All(f => f.Count == 0)) continue;
                forms.AddRange(each.SelectMany(f => f));
                about.Add(new ReferentLane.Referent(reference.Said,
                    [.. each.Select(ReferentLane.Longest).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]));
            }
            Activity.Current?.SetTag("memory.recall.referent_lane.refs", about.Count);
            var folded = forms.Select(f => f.Form).ToHashSet(StringComparer.Ordinal);
            if (folded.Count == 0)
            {
                if (trace is not null)
                    trace.Emit(IdentityTraceStage.Connect, "ReferentLane", "nobody", inputIds: RecallTrace.Ids(mine.Lines),
                        reasonCodes: ["no_referent", "refs:" + refs.Count], started: started);
                return null;
            }
            if (ReferentLane.HoldsForm(question, folded))
            {
                Activity.Current?.SetTag("memory.recall.referent_lane.gated", true);
                if (trace is not null)
                {
                    var (gatedChosen, gatedCandidates) = RecallTrace.Entities(matched!, "referent_name");
                    trace.Emit(IdentityTraceStage.Connect, "ReferentLane", "gated", gatedChosen, RecallTrace.Ids(mine.Lines),
                        reasonCodes: ["question_names_referent", "refs:" + about.Count], candidates: gatedCandidates, started: started);
                }
                return null;
            }

            var held = pool.Select(NamesakeLineJudge.FactText).ToHashSet(StringComparer.Ordinal);
            var now = _clock.GetUtcNow();
            var found = await TimedAsync("memory.recall.referent_lane.facts", () => _longTerm.FindOwnerFactsMentioningAsync(
                ReferentLane.SearchNames(forms), outcome.QueryEmbedding, [.. pool.Select(f => f.FactId)], LaneReadLimit(size),
                now, scope, token)).ConfigureAwait(false);
            var lane = found
                .Where(f => Live(f, now) && (ReferentLane.HoldsForm(f.Subject, folded) || ReferentLane.HoldsForm(f.Object, folded)))
                .Where(f => held.Add(NamesakeLineJudge.FactText(f)))
                .Take(size).ToArray();
            Activity.Current?.SetTag("memory.recall.referent_lane.lane", lane.Length);
            if (trace is not null)
            {
                var (chosen, candidates) = RecallTrace.Entities(matched!, "referent_name");
                trace.Emit(IdentityTraceStage.Connect, "ReferentLane", "referent", chosen,
                    RecallTrace.Ids(refs.SelectMany(r => r.Lines).Distinct().Select(n => mine.Lines[n - 1])), RecallTrace.Ids(lane),
                    lane.Length == 0 ? ["refs:" + about.Count, "no_new_facts"] : ["refs:" + about.Count, "lane:" + lane.Length, "size:" + size],
                    candidates, started);
            }
            return lane.Length == 0 ? null : new LaneLines(lane, about);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Activity.Current?.SetTag("memory.recall.referent_lane.expired", true);
            trace?.Emit(IdentityTraceStage.Connect, "ReferentLane", "expired", reasonCodes: ["latency_budget_spent"], started: started);
            return null;
        }
        catch (NotSupportedException)
        {
            trace?.Emit(IdentityTraceStage.Connect, "ReferentLane", "unsupported", reasonCodes: ["store_cannot_read_facts_by_name"], started: started);
            return null;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "Reading whom the question refers to failed; the fact selection reader reads its pool alone.");
            trace?.Emit(IdentityTraceStage.Connect, "ReferentLane", "failed", reasonCodes: ["read_failed"], started: started);
            return null;
        }
    }

    /// <summary>
    /// REFERENT-LANE: the names and aliases of the stored entities each name is, by its folded form: one entity read for each
    /// way a name was written.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> SpellingsAsync(
        IEnumerable<ReferentLane.Name> names, MemoryScope scope, CancellationToken token, ICollection<string>? matched = null)
    {
        var spellings = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var name in names.DistinctBy(n => n.Written, StringComparer.Ordinal))
        {
            var entities = await _longTerm.GetEntitiesByNameAsync(name.Written, includeAliases: false, scope, token).ConfigureAwait(false);
            foreach (var entity in entities.Where(e => ReferentLane.Words(e.Name) == name.Form))
            {
                matched?.Add(entity.EntityId);
                if (!spellings.TryGetValue(name.Form, out var known)) spellings[name.Form] = known = [];
                known.AddRange(entity.Aliases.Prepend(entity.Name).Where(s => !string.IsNullOrWhiteSpace(s)));
            }
        }
        return spellings.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)[.. p.Value.Distinct(StringComparer.Ordinal)], StringComparer.Ordinal);
    }
}
