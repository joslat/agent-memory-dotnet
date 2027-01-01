using System.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;
using Microsoft.Extensions.Logging;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    private int _lineJudgeMissingWarned;

    /// <summary>
    /// <see cref="RecallOptions.NamesakeLineJudge"/>: on the context as it will reach the prompt, the
    /// identity reader lists the recalled lines about a different person or thing that only shares a name with the one the
    /// question asks about, and those lines leave (<see cref="NamesakeLineJudge"/>). One read of the lines' source messages
    /// and one call; none when no adjudicator is registered, the question names no one, no recalled line says a name in
    /// play, or the latency budget is spent. Any failure, a reply it cannot read included, leaves the context unchanged.
    /// </summary>
    private async Task<MemoryContext> JudgeNamesakeLinesAsync(string question, MemoryContext context, bool turns, bool preferences,
        QuestionResolution? resolved, MemoryScope? scope, CancellationToken cancellationToken, TimeSpan? remaining,
        RecallTrace? trace = null, bool verdictFollowsSource = false)
    {
        if (_lineJudge is null)
        {
            // R9-FIX-DOCS: switched on with no adjudicator registered, the judge used to do nothing in silence. Said once
            // per assembler; the context is returned unchanged, as before.
            if (Interlocked.Exchange(ref _lineJudgeMissingWarned, 1) == 0)
                _logger.LogWarning(
                    "RecallOptions.NamesakeLineJudge is on but no IIdentityAdjudicator is registered, so recalled lines are "
                    + "not judged. Register an identity adjudicator (evidence-based identity with a chat client) or turn "
                    + "the option off.");
            return context;
        }
        if (string.IsNullOrWhiteSpace(question)) return context;
        if (remaining is { } left && left <= TimeSpan.Zero) return context;
        var words = NamesakeLineJudge.NameWords(question,
            context.RelevantEntities.Items.SelectMany(e => e.Aliases.Prepend(e.Name)));
        if (words.Count == 0) return context;
        var lines = NamesakeLineJudge.Lines(context, words, turns, preferences);
        Activity.Current?.SetTag("memory.recall.line_judge.lines", lines.Count);
        if (lines.Count == 0) return context;

        using var expiry = remaining is not null ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        if (expiry is not null) expiry.CancelAfter(remaining!.Value);
        var token = expiry?.Token ?? cancellationToken;
        var started = trace is null ? 0 : IdentityTrace.Start();
        try
        {
            IReadOnlyDictionary<string, string> sources = new Dictionary<string, string>(StringComparer.Ordinal);
            var ids = lines.SelectMany(l => l.SourceMessageIds).Distinct(StringComparer.Ordinal).Take(100).ToList();
            if (_messages is not null && ids.Count > 0)
            {
                var read = await TimedAsync("memory.recall.line_judge.sources",
                    () => _messages.GetByIdsAsync(ids, token)).ConfigureAwait(false);
                sources = read.GroupBy(m => m.MessageId, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.First().Content, StringComparer.Ordinal);
            }
            // R9-QUESTION-RESOLVE: whom recall resolved the question's contested names to, when it resolved any.
            var resolution = resolved is { Chosen.Count: > 0 } ? resolved : null;
            var links = resolution is not null ? await LineLinksAsync(lines, scope, token).ConfigureAwait(false) : null;
            var marks = resolution is not null
                ? NamesakeLineJudge.Marks(lines, links ?? [], [.. resolution.Chosen.Keys], resolution.Different) : null;
            var asked = resolution?.Names.Where(r => r.Chosen is not null)
                .Select(r => new NamesakeLineJudge.Asked(r.Name, Describe(resolution.Chosen[r.Chosen!]))).ToList();
            var reply = await TimedAsync("memory.recall.line_judge", () => _lineJudge.GetDecisionAsync(new IdentityAdjudicationRequest
            {
                SystemInstructions = NamesakeLineJudge.InstructionsFor(asked is { Count: > 0 }),
                DataJson = NamesakeLineJudge.Data(question, lines, sources, words, asked, marks),
                MaxOutputTokens = NamesakeLineJudge.OutputTokens,
                VerdictReply = true,
            }, token)).ConfigureAwait(false);
            var different = NamesakeLineJudge.Different(reply, lines.Count);
            Activity.Current?.SetTag("memory.recall.line_judge.dropped", different.Count);
            if (trace is not null) TraceLineJudge(trace, lines, different, resolution is not null, started);
            var kept = NamesakeLineJudge.Drop(context, lines, different);
            if (!verdictFollowsSource) return kept;
            // OneGateEveryLane: a message that is a source of a fact the judge dropped, and of no line it left in, goes with it.
            var sourced = LaneGate.VerdictSources(kept, lines, different);
            foreach (var drop in sourced)
                trace?.Emit(IdentityTraceStage.Judge, "NamesakeLineJudge", "dropped", inputIds: [drop.Id],
                    reasonCodes: ["gate:verdict_source", "lane:" + drop.Lane]);
            return LaneGate.Without(kept, sourced);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Activity.Current?.SetTag("memory.recall.line_judge.expired", true);
            trace?.Emit(IdentityTraceStage.Judge, "NamesakeLineJudge", "expired", inputIds: LineIds(lines),
                reasonCodes: ["latency_budget_spent", "kept_all"], started: started);
            return context;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "The namesake line judge failed; the recalled context is kept as it was.");
            trace?.Emit(IdentityTraceStage.Judge, "NamesakeLineJudge", "failed", inputIds: LineIds(lines),
                reasonCodes: ["judge_failed", "kept_all"], started: started);
            return context;
        }
    }

    /// <summary>A judged line's id: its fact, entity, preference, relationship or message id; a profile line by its place in the block.</summary>
    private static string LineId(NamesakeLineJudge.Line line) =>
        line.Kind == NamesakeLineJudge.LineKind.Profile ? "profile:" + line.Key : line.Key;

    private static string[] LineIds(IReadOnlyList<NamesakeLineJudge.Line> lines) => [.. lines.Select(LineId)];

    /// <summary>
    /// The line judge's records: one for the judgement (the lines shown, the lines kept) and one for each line it
    /// dropped, with its reason code. Only called with a trace in hand.
    /// </summary>
    private static void TraceLineJudge(RecallTrace trace, IReadOnlyList<NamesakeLineJudge.Line> lines, IReadOnlySet<int> different,
        bool resolved, long started)
    {
        var reasons = new List<string>(4) { "lines:" + lines.Count, "dropped:" + different.Count };
        if (resolved) reasons.Add("question_resolved");
        trace.Emit(IdentityTraceStage.Judge, "NamesakeLineJudge", "judged", inputIds: LineIds(lines),
            outputIds: [.. lines.Where((_, i) => !different.Contains(i + 1)).Select(LineId)], reasonCodes: reasons, started: started);
        foreach (var n in different.Order())
        {
            var line = lines[n - 1];
            trace.Emit(IdentityTraceStage.Judge, "NamesakeLineJudge", "dropped", inputIds: [LineId(line)],
                reasonCodes: ["namesake_different", "kind:" + line.Kind.ToString().ToLowerInvariant()]);
        }
    }

    /// <summary>"Ana Ruiz (PERSON), known as: sister".</summary>
    private static string Describe(PersonHolder holder) => holder.KnownAs.Count == 0
        ? $"{holder.Entity.Name} ({holder.Entity.Type})"
        : $"{holder.Entity.Name} ({holder.Entity.Type}), known as: {string.Join("; ", holder.KnownAs.Take(2))}";

    /// <summary>
    /// Whom identity places the judged fact and turn lines with; null when there
    /// are none, and when the read fails (the judge then reads the lines' text only).
    /// </summary>
    private async Task<IReadOnlyList<RecalledItemEntity>?> LineLinksAsync(
        IReadOnlyList<NamesakeLineJudge.Line> lines, MemoryScope? scope, CancellationToken token)
    {
        var facts = lines.Where(l => l.Kind == NamesakeLineJudge.LineKind.Fact).Select(l => l.Key).ToList();
        var turns = lines.Where(l => l.Kind == NamesakeLineJudge.LineKind.Turn).Select(l => l.Key).ToList();
        if (facts.Count + turns.Count == 0) return null;
        try
        {
            return await TimedAsync("memory.recall.line_judge.identity",
                () => _longTerm.GetRecalledItemEntitiesAsync(facts, turns, scope, token)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "Reading the judged lines' identity failed; the judge reads their text only.");
            return null;
        }
    }
}
