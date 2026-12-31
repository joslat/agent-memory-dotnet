using System.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;
using Microsoft.Extensions.Logging;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    private static readonly Task<IReadOnlyList<(Message Message, double Score, bool Corrected)>> NoPastMessages =
        Task.FromResult<IReadOnlyList<(Message Message, double Score, bool Corrected)>>([]);

    /// <summary>
    /// For <see cref="RecallOptions.PastConversationMessages"/>, first half: the search of the owner's messages
    /// from their other conversations, with each one's claim status, started beside recall's other searches. It reads only
    /// conversations the owner's writes stamped as theirs, in every isolation mode. Empty, with nothing read, when the option
    /// is off, the selection reader is off or missing, the recall has no owner or question, the short-term service cannot
    /// search the owner's past or <paramref name="remaining"/> is spent; empty, with recall going on, when the search fails
    /// or runs out of time.
    /// </summary>
    private Task<IReadOnlyList<(Message Message, double Score, bool Corrected)>> SearchPastMessagesAsync(RecallOptions recallOpts,
        MemoryScope? scope, string sessionId, string? question, float[] queryEmbedding, double minScore, DateTimeOffset? asOfUtc,
        TimeSpan? remaining, CancellationToken cancellationToken)
    {
        if (recallOpts.PastConversationMessages <= 0 || !recallOpts.FactSelectionReader || _lineJudge is null
            || scope?.OwnerId is not { Length: > 0 } owner || string.IsNullOrWhiteSpace(question)
            || _shortTerm is not IOwnerPastMessageSearch search || remaining is { } left && left <= TimeSpan.Zero)
            return NoPastMessages;
        return SearchPastAsync(recallOpts.PastConversationMessages, search, owner, sessionId, queryEmbedding, minScore, asOfUtc,
            remaining, recallOpts.PastMessagesWithheldWhenPartlyCorrected, cancellationToken);
    }

    private async Task<IReadOnlyList<(Message Message, double Score, bool Corrected)>> SearchPastAsync(int limit,
        IOwnerPastMessageSearch search, string owner, string sessionId, float[] queryEmbedding, double minScore,
        DateTimeOffset? asOfUtc, TimeSpan? remaining, bool partly, CancellationToken cancellationToken)
    {
        using var expiry = remaining is not null ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        if (expiry is not null) expiry.CancelAfter(remaining!.Value);
        try
        {
            if (!partly)
                return await TimedAsync("memory.recall.past_messages", () => search.SearchOwnerPastMessagesAsync(
                    owner, sessionId, queryEmbedding, limit, minScore, asOfUtc, expiry?.Token ?? cancellationToken)).ConfigureAwait(false);
            // STALE-SOURCE: a message with any closed fact is withheld as a fully corrected one is (the reader never sees it).
            var found = await TimedAsync("memory.recall.past_messages", () => search.SearchOwnerPastMessageClosuresAsync(
                owner, sessionId, queryEmbedding, limit, minScore, asOfUtc, expiry?.Token ?? cancellationToken)).ConfigureAwait(false);
            Activity.Current?.SetTag("memory.recall.past_messages.partly_corrected", found.Count(m => m.PartlyCorrected && !m.Corrected));
            return found.Select(m => (m.Message, m.Score, m.Corrected || m.PartlyCorrected)).ToArray();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Activity.Current?.SetTag("memory.recall.past_messages.expired", true);
            return [];
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "Searching the owner's past messages failed; recall goes on without them.");
            return [];
        }
    }

    /// <summary>
    /// Second half: of the searched messages, those whose every recorded fact was closed are never shown;
    /// one selection-reader call chooses from the rest for the question, at most <paramref name="kept"/>
    /// (<see cref="RecallOptions.PastMessagesKept"/>), in its order. Called once recall's other reader calls are done (the
    /// fact selection reader's included), so it never contends
    /// with them for the adjudicator. Empty, with recall going on, when nothing was found, the call fails, the reply cannot
    /// be read or <paramref name="remaining"/> is spent.
    /// </summary>
    private async Task<IReadOnlyList<(Message Message, double Score)>> ReadPastMessagesAsync(
        Task<IReadOnlyList<(Message Message, double Score, bool Corrected)>> searched, string? question, TimeSpan? remaining,
        CancellationToken cancellationToken, int kept = PastMessageReader.Kept, RecallTrace? trace = null, bool partly = false)
    {
        var started = trace is null ? 0 : IdentityTrace.Start();
        var found = await searched.ConfigureAwait(false);
        if (found.Count == 0 || string.IsNullOrWhiteSpace(question) || _lineJudge is null)
        {
            trace?.Emit(IdentityTraceStage.Select, "PastMessageReader", "none", reasonCodes: ["no_candidates"], started: started);
            return [];
        }
        var pool = found.Where(m => !m.Corrected).ToArray();
        Activity.Current?.SetTag("memory.recall.past_messages.found", found.Count);
        Activity.Current?.SetTag("memory.recall.past_messages.corrected", found.Count - pool.Length);
        string[]? candidates = null;
        List<string>? codes = null;
        if (trace is not null)
        {
            candidates = [.. found.Select(m => m.Message.MessageId)];
            codes = [];
            if (found.Count > pool.Length) codes.Add(partly ? "withheld_partly_corrected" : "withheld_corrected");
        }
        if (pool.Length == 0)
        {
            trace?.Emit(IdentityTraceStage.Select, "PastMessageReader", "none", inputIds: candidates, reasonCodes: [.. codes!, "all_withheld"],
                started: started);
            return [];
        }
        if (remaining is { } left && left <= TimeSpan.Zero)
        {
            Activity.Current?.SetTag("memory.recall.past_messages.expired", true);
            trace?.Emit(IdentityTraceStage.Select, "PastMessageReader", "failed", inputIds: candidates, reasonCodes: [.. codes!, "latency_budget_spent"],
                started: started);
            return [];
        }
        using var expiry = remaining is not null ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        if (expiry is not null) expiry.CancelAfter(remaining!.Value);
        try
        {
            var reply = await TimedAsync("memory.recall.past_messages.select", () => _lineJudge.GetDecisionAsync(new IdentityAdjudicationRequest
            {
                SystemInstructions = PastMessageReader.Instructions,
                DataJson = FactSelectionReader.Data(question!, pool.Select(m => PastMessageReader.Line(m.Message)).ToArray()),
                MaxOutputTokens = FactSelectionReader.OutputTokens,
                VerdictReply = true,
            }, expiry?.Token ?? cancellationToken)).ConfigureAwait(false);
            if (FactSelectionReader.Read(reply, pool.Length) is not { } read)
            {
                Activity.Current?.SetTag("memory.recall.past_messages.unreadable", true);
                trace?.Emit(IdentityTraceStage.Select, "PastMessageReader", "failed", inputIds: candidates, reasonCodes: [.. codes!, "unreadable_reply"],
                    started: started);
                return [];
            }
            var chosen = FactSelectionReader.Choose(pool.Length, read.Use, read.Other, PastMessageReader.KeptFor(kept), pad: false);
            Activity.Current?.SetTag("memory.recall.past_messages.kept", chosen.Count);
            var picked = chosen.Select(i => (pool[i].Message, pool[i].Score)).ToArray();
            if (trace is not null)
            {
                if (read.Use.Count > chosen.Count) codes!.Add("cap");
                trace.Emit(IdentityTraceStage.Select, "PastMessageReader", picked.Length > 0 ? "picked" : "none", inputIds: candidates,
                    outputIds: [.. picked.Select(p => p.Message.MessageId)],
                    reasonCodes: picked.Length > 0 ? codes! : [.. codes!, "nothing_kept"], started: started);
            }
            return picked;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Activity.Current?.SetTag("memory.recall.past_messages.expired", true);
            trace?.Emit(IdentityTraceStage.Select, "PastMessageReader", "failed", inputIds: candidates, reasonCodes: [.. codes!, "latency_budget_spent"],
                started: started);
            return [];
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "Reading the owner's past messages failed; recall goes on without them.");
            trace?.Emit(IdentityTraceStage.Select, "PastMessageReader", "failed", inputIds: candidates, reasonCodes: [.. codes!, "read_failed"],
                started: started);
            return [];
        }
    }

    /// <summary>The session's relevant messages, then the past picks not already among them (and their scores, when kept).</summary>
    private static (IReadOnlyList<Message> Messages, IReadOnlyList<(Message Message, double Score)> Scores) WithPastMessages(
        IReadOnlyList<Message> messages, IReadOnlyList<(Message Message, double Score)> scores,
        IReadOnlyList<(Message Message, double Score)> past)
    {
        if (past.Count == 0) return (messages, scores);
        var held = messages.Select(m => m.MessageId).ToHashSet(StringComparer.Ordinal);
        var added = past.Where(p => held.Add(p.Message.MessageId)).ToArray();
        return ([.. messages, .. added.Select(p => p.Message)], scores.Count == 0 ? scores : [.. scores, .. added]);
    }
}
