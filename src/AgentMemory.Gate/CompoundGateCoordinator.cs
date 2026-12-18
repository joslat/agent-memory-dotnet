using System.Diagnostics;
using AgentMemory.Abstractions.Services;

namespace AgentMemory.Gate;

/// <summary>Adds bounded, same-pool part admissions while retaining the completed baseline decision.</summary>
internal static class CompoundGateCoordinator
{
    internal const int MaxParts = 3;
    internal const int MaxPartCharacters = 512;
    internal const int MaxQuestionCharacters = 4096;
    internal const int MaxConversationCharacters = 4096;
    internal const int MaxCandidates = 300;
    internal const int MaxCandidateCharacters = 65536;

    public static async Task<(MemoryGateDecision Decision, CompoundQuestionTrace Trace)> ExpandAsync(
        MemoryGateRequest request, MemoryGateDecision baseline, IMemoryGate gate,
        ICompoundQuestionPlanner? planner, double defaultThreshold, CancellationToken deadline,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var watch = Stopwatch.StartNew();
        var planned = 0;
        var completed = 0;
        var calls = 0;
        var scores = new Dictionary<string, double>(baseline.Probabilities, StringComparer.Ordinal);
        var bars = baseline.Thresholds is null ? new Dictionary<string, double>(StringComparer.Ordinal)
            : new Dictionary<string, double>(baseline.Thresholds, StringComparer.Ordinal);
        var answered = new HashSet<string>(baseline.AnsweredBy.Split('+', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

        (MemoryGateDecision, CompoundQuestionTrace) Finish(string outcome, string? reason = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (completed == 0 ? baseline : baseline with
                {
                    Probabilities = scores, Thresholds = bars.Count == 0 ? null : bars,
                    AnsweredBy = string.Join("+", answered.Order(StringComparer.Ordinal)),
                },
                new CompoundQuestionTrace
                {
                    Outcome = outcome, Reason = reason, PlannedParts = planned, CompletedParts = completed,
                    AdditionalGateDecisions = calls, ElapsedMilliseconds = watch.ElapsedMilliseconds,
                });
        }

        if (planner is null) return Finish("baseline", "planner-unavailable");
        if (request.Turn.Length > MaxQuestionCharacters ||
            request.Conversation.Sum(t => (long)t.Text.Length) > MaxConversationCharacters ||
            request.Candidates.Count > MaxCandidates ||
            request.Candidates.Sum(c => (long)c.Text.Length) > MaxCandidateCharacters)
            return Finish("baseline", "input-limit");

        string? failure = null;
        try
        {
            deadline.ThrowIfCancellationRequested();
            var parts = await planner.PlanAsync(new CompoundQuestionRequest
            {
                Question = request.Turn, Conversation = request.Conversation, NowUtc = request.Now,
            }, deadline).WaitAsync(deadline).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            deadline.ThrowIfCancellationRequested();
            if (parts is { Count: 0 }) return Finish("not-needed");
            if (!ValidParts(parts)) return Finish("baseline", "invalid-plan");
            planned = parts.Count;
            var keys = request.Candidates.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
            var companions = request.Candidates.Where(c => c.Companion).Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var part in parts)
            {
                deadline.ThrowIfCancellationRequested();
                try
                {
                    calls++;
                    var focused = request with
                    {
                        Turn = $"Original question (all constraints still apply): {request.Turn}\n"
                            + $"Retrieval focus for this part of the reply: {part.Trim()}",
                    };
                    var decision = await gate.DecideAsync(focused, deadline).WaitAsync(deadline).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    deadline.ThrowIfCancellationRequested();
                    if (!CompleteDecision(decision, keys))
                    {
                        failure = "invalid-part";
                        continue;
                    }
                    foreach (var (key, score) in decision.Probabilities)
                    {
                        // Different judges may have answered this part. An approval wins
                        // over a refusal, even with a lower score. Companions are scored
                        // for their host, which applies its own threshold to the maximum.
                        double bar = decision.Thresholds?.GetValueOrDefault(key, defaultThreshold) ?? defaultThreshold;
                        if (scores.TryGetValue(key, out var previous))
                        {
                            bool companion = companions.Contains(key);
                            bool approved = !companion && score >= bar;
                            bool kept = !companion && previous >= bars.GetValueOrDefault(key, defaultThreshold);
                            bool preferPart = approved != kept ? approved : score > previous;
                            if (!preferPart) continue;
                        }
                        scores[key] = score;
                        if (bar == defaultThreshold) bars.Remove(key);
                        else bars[key] = bar;
                    }
                    answered.UnionWith(decision.AnsweredBy.Split('+', StringSplitOptions.RemoveEmptyEntries));
                    completed++;
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested || cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception)
                {
                    failure = "part-failed";
                }
            }
            return Finish(completed == planned ? "split" : completed > 0 ? "partial" : "baseline", failure);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Finish(completed > 0 ? "partial" : "baseline", "timeout");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            return Finish(completed > 0 ? "partial" : "baseline", "planner-failed");
        }
    }

    internal static bool CompleteDecision(MemoryGateDecision decision, IReadOnlySet<string> keys) =>
        decision.Probabilities.Count == keys.Count &&
        decision.Probabilities.All(p => keys.Contains(p.Key) && p.Value is >= 0 and <= 1) &&
        (decision.Thresholds is null || decision.Thresholds.All(p => keys.Contains(p.Key) && p.Value is >= 0 and <= 1));

    internal static bool ValidParts(IReadOnlyList<string>? parts) => parts is { Count: >= 2 and <= MaxParts } &&
        parts.All(p => !string.IsNullOrWhiteSpace(p) && p.Length <= MaxPartCharacters) &&
        parts.Select(p => p.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == parts.Count;
}
