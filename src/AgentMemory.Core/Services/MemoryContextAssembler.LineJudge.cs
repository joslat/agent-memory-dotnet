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
    /// RECALL-LINE-JUDGE (<see cref="RecallOptions.NamesakeLineJudge"/>): on the context as it will reach the prompt, the
    /// identity reader lists the recalled lines about a different person or thing that only shares a name with the one the
    /// question asks about, and those lines leave (<see cref="NamesakeLineJudge"/>). One read of the lines' source messages
    /// and one call; none when no adjudicator is registered, the question names no one, no recalled line says a name in
    /// play, or the latency budget is spent. Any failure, a reply it cannot read included, leaves the context unchanged.
    /// </summary>
    private async Task<MemoryContext> JudgeNamesakeLinesAsync(string question, MemoryContext context, bool turns, bool identity,
        MemoryScope? scope, CancellationToken cancellationToken, TimeSpan? remaining)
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
        var lines = NamesakeLineJudge.Lines(context, words, turns);
        Activity.Current?.SetTag("memory.recall.line_judge.lines", lines.Count);
        if (lines.Count == 0) return context;

        using var expiry = remaining is not null ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        if (expiry is not null) expiry.CancelAfter(remaining!.Value);
        var token = expiry?.Token ?? cancellationToken;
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
            var labels = identity ? await LineIdentityAsync(lines, scope, token).ConfigureAwait(false) : null;
            var reply = await TimedAsync("memory.recall.line_judge", () => _lineJudge.GetDecisionAsync(new IdentityAdjudicationRequest
            {
                SystemInstructions = labels is { Count: > 0 } ? NamesakeLineJudge.IdentityInstructions : NamesakeLineJudge.Instructions,
                DataJson = NamesakeLineJudge.Data(question, lines, sources, words, labels),
                MaxOutputTokens = NamesakeLineJudge.OutputTokens,
                VerdictReply = true,
            }, token)).ConfigureAwait(false);
            var different = NamesakeLineJudge.Different(reply, lines.Count);
            Activity.Current?.SetTag("memory.recall.line_judge.dropped", different.Count);
            return NamesakeLineJudge.Drop(context, lines, different);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Activity.Current?.SetTag("memory.recall.line_judge.expired", true);
            return context;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "The namesake line judge failed; the recalled context is kept as it was.");
            return context;
        }
    }

    /// <summary>
    /// R9-JUDGE-IDENTITY: what identity recorded about the judged fact and turn lines; null when none is placed, and when the
    /// read fails (the judge then asks as without the option).
    /// </summary>
    private async Task<IReadOnlyDictionary<int, NamesakeLineJudge.LineIdentity>?> LineIdentityAsync(
        IReadOnlyList<NamesakeLineJudge.Line> lines, MemoryScope? scope, CancellationToken token)
    {
        var facts = lines.Where(l => l.Kind == NamesakeLineJudge.LineKind.Fact).Select(l => l.Key).ToList();
        var turns = lines.Where(l => l.Kind == NamesakeLineJudge.LineKind.Turn).Select(l => l.Key).ToList();
        if (facts.Count + turns.Count == 0) return null;
        try
        {
            var links = await TimedAsync("memory.recall.line_judge.identity",
                () => _longTerm.GetRecalledItemEntitiesAsync(facts, turns, scope, token)).ConfigureAwait(false);
            var labels = NamesakeLineJudge.Labels(lines, links);
            Activity.Current?.SetTag("memory.recall.line_judge.identity_lines", labels.Count);
            return labels.Count == 0 ? null : labels;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "Reading the judged lines' identity failed; the judge reads their text only.");
            return null;
        }
    }
}
