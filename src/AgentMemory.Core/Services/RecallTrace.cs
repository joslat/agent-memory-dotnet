using System.Security.Cryptography;
using System.Text;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Services;

namespace AgentMemory.Core.Services;

/// <summary>
/// TRACE-2b: the question-time identity trace of ONE assembled recall. Created only when an <see cref="IIdentityTraceSink"/> is
/// registered (<see cref="Begin"/> returns null otherwise, and every capture point tests that null before it builds anything),
/// so with no sink there is no record, no hash, no id and no extra work. Every record it emits carries the recall's id and the
/// question's hash, so a view can group a recall's records and join them to its question without any text; a record holds ids,
/// hashes, counts and codes only. It observes: it reads collections the assembler already holds and never changes control flow
/// (a failing sink is swallowed by <see cref="IdentityTrace.Emit"/>).
/// </summary>
internal sealed class RecallTrace
{
    private readonly IIdentityTraceSink _sink;
    private readonly TimeProvider _clock;
    private readonly long _started = IdentityTrace.Start();

    private RecallTrace(IIdentityTraceSink sink, TimeProvider clock, string question)
    {
        _sink = sink;
        _clock = clock;
        RecallId = Guid.NewGuid().ToString("N");
        QuestionKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(question))).ToLowerInvariant();
    }

    /// <summary>A new correlation id for this recall.</summary>
    public string RecallId { get; }

    /// <summary>The lowercase hex SHA-256 of the question text as the assembler received it.</summary>
    public string QuestionKey { get; }

    /// <summary>The owner of the recall's scope, once the assembler has resolved it.</summary>
    public string? OwnerId { get; set; }

    /// <summary>The trace of a recall, or null when no sink is registered (tracing off: nothing is built).</summary>
    public static RecallTrace? Begin(IIdentityTraceSink? sink, TimeProvider clock, string? question) =>
        sink is null ? null : new RecallTrace(sink, clock, question ?? string.Empty);

    /// <summary>Emits one record of this recall. <paramref name="started"/> is an <see cref="IdentityTrace.Start"/> stamp, or 0 when not measured.</summary>
    public void Emit(IdentityTraceStage stage, string component, string decision, string? chosenEntityId = null,
        IReadOnlyList<string>? inputIds = null, IReadOnlyList<string>? outputIds = null, IReadOnlyList<string>? reasonCodes = null,
        IReadOnlyList<IdentityTraceCandidate>? candidates = null, long started = 0, string? sourceId = null)
    {
        try
        {
            IdentityTrace.Emit(_sink, new IdentityTraceRecord
            {
                Stage = stage,
                Component = component,
                Decision = decision,
                OwnerId = OwnerId,
                SourceId = sourceId,
                ChosenEntityId = chosenEntityId,
                InputIds = inputIds ?? [],
                OutputIds = outputIds ?? [],
                ReasonCodes = reasonCodes ?? [],
                Candidates = candidates ?? [],
                ElapsedMs = started == 0 ? 0 : IdentityTrace.ElapsedMs(started),
                TimestampUtc = _clock.GetUtcNow(),
                RecallId = RecallId,
                QuestionKey = QuestionKey,
            });
        }
        catch (Exception)
        {
            // A trace is an observer: building a record never fails a recall.
        }
    }

    /// <summary>
    /// The entity a connect step resolved: its id when exactly one distinct entity was found, otherwise null; and every distinct
    /// entity as a candidate (rank in the order found, <paramref name="reason"/> as the code).
    /// </summary>
    public static (string? Chosen, IReadOnlyList<IdentityTraceCandidate> Candidates) Entities(IEnumerable<string> ids, string reason)
    {
        var distinct = ids.Distinct(StringComparer.Ordinal).ToArray();
        var candidates = new IdentityTraceCandidate[distinct.Length];
        for (var i = 0; i < distinct.Length; i++) candidates[i] = new IdentityTraceCandidate(distinct[i], 0, i + 1, reason);
        return (distinct.Length == 1 ? distinct[0] : null, candidates);
    }

    /// <summary>The ids of facts, in the order given.</summary>
    public static string[] Ids(IEnumerable<Fact> facts) => [.. facts.Select(f => f.FactId)];

    /// <summary>
    /// The fact ids of a context, in the order its sections hold them: the relevant facts, then the due, expiring, window,
    /// upcoming and overlapping ones, each id once.
    /// </summary>
    public static string[] FactIds(MemoryContext context) =>
    [
        .. context.RelevantFacts.Items.Concat(context.DueFacts.Items).Concat(context.ExpiringFacts.Items)
            .Concat(context.WindowFacts.Items).Concat(context.UpcomingFacts.Items).Concat(context.OverlappingFacts.Items)
            .Select(f => f.FactId).Distinct(StringComparer.Ordinal),
    ];

    /// <summary>The recall's end: what the question was read as (Ask) and the facts that reached the returned context (Final).</summary>
    public void Finish(MemoryContext context, bool asOf)
    {
        var ask = new List<string>(4);
        if (asOf) ask.Add("as_of");
        if (context.ResolvedTimeWindow is not null) ask.Add("time_window");
        foreach (var relation in context.ResolvedQueryRelations) ask.Add("relation:" + relation);
        if (ask.Count > 0)
            Emit(IdentityTraceStage.Ask, "RecallRequest", "interpreted", reasonCodes: ask);

        var reasons = new List<string>(8)
        {
            "facts:" + context.RelevantFacts.Items.Count,
        };
        if (context.DueFacts.Items.Count > 0) reasons.Add("due:" + context.DueFacts.Items.Count);
        if (context.ExpiringFacts.Items.Count > 0) reasons.Add("expiring:" + context.ExpiringFacts.Items.Count);
        if (context.WindowFacts.Items.Count > 0) reasons.Add("window:" + context.WindowFacts.Items.Count);
        if (context.UpcomingFacts.Items.Count > 0) reasons.Add("upcoming:" + context.UpcomingFacts.Items.Count);
        if (context.OverlappingFacts.Items.Count > 0) reasons.Add("overlapping:" + context.OverlappingFacts.Items.Count);
        if (context.EditedEvidence.Count > 0) reasons.Add("edited_evidence:" + context.EditedEvidence.Count);
        if (context.Truncated) reasons.Add("truncated");
        if (context.LatencyBudgetExceeded) reasons.Add("latency_budget_exceeded");
        Emit(IdentityTraceStage.Judge, "MemoryContext", "final", outputIds: FactIds(context), reasonCodes: reasons, started: _started);
    }
}
