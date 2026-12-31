namespace AgentMemory.Abstractions.Domain;

/// <summary>The identity capabilities a trace record belongs to (design 49, section 2).</summary>
public enum IdentityTraceStage
{
    /// <summary>A message's memory operations written, or dropped.</summary>
    Store,
    /// <summary>A mention matched against candidate entities: confirmed, pending, new or refused.</summary>
    Identify,
    /// <summary>A held-record or copy-join decision, or a revision.</summary>
    Link,
    /// <summary>A fact's participant bindings, and the mentions left unbound.</summary>
    File,
    /// <summary>A question interpreted into a request: a time window, an as-of recall, the relations it names (TRACE-2b).</summary>
    Ask,
    /// <summary>An anchor or relation traversal: whom the question refers to and the facts that brought into the context (TRACE-2b).</summary>
    Connect,
    /// <summary>A pool reduced to the reader's picks (TRACE-2b).</summary>
    Select,
    /// <summary>Picks turned into final prompt lines: lines a judge or editor dropped, and the recall's final context (TRACE-2b).</summary>
    Judge,
}

/// <summary>One candidate entity a decision considered.</summary>
/// <param name="EntityId">The candidate's id.</param>
/// <param name="Score">The strongest candidate-generation similarity in [0,1] (fuzzy, semantic or context); 0 when it had none.</param>
/// <param name="Rank">Its place among the candidates considered, from 1.</param>
/// <param name="Reason">Why it was a candidate, as codes (fuzzy, semantic, context, context_rooted, writer_offered, verified_key).</param>
public sealed record IdentityTraceCandidate(string EntityId, double Score, int Rank, string Reason);

/// <summary>
/// TRACE-2a: one write-time identity decision (TRACE-2b adds question-time ones, grouped by <see cref="RecallId"/>), for an observer (<see cref="Services.IIdentityTraceSink"/>).
/// Ids and codes only: a record never holds a mention name, a fact, a quote or any message text. Text stays in the store and is
/// joined, where a view may show it, by id; this keeps a trace file free of conversation content, so it can be kept, shared
/// and compared without being a second copy of the memory.
/// </summary>
public sealed record IdentityTraceRecord
{
    /// <summary>The capability the decision belongs to.</summary>
    public required IdentityTraceStage Stage { get; init; }
    /// <summary>The code path that decided (a class or step name), not text.</summary>
    public required string Component { get; init; }
    /// <summary>The owner whose store the decision is in, when there is one.</summary>
    public string? OwnerId { get; init; }
    /// <summary>The message or fragment id the decision rests on.</summary>
    public string? SourceId { get; init; }
    /// <summary>The mention's observation key (a hash), never its text.</summary>
    public string? MentionKey { get; init; }
    /// <summary>The candidates considered, best first, with their scores.</summary>
    public IReadOnlyList<IdentityTraceCandidate> Candidates { get; init; } = Array.Empty<IdentityTraceCandidate>();
    /// <summary>The outcome code: confirmed, pending, new, refused, merged, bound, unbound, add, replace, skip and the like.</summary>
    public required string Decision { get; init; }
    /// <summary>The diagnostics codes that led to it (for example <c>writer_reference_*</c>, <c>gated_*</c>).</summary>
    public IReadOnlyList<string> ReasonCodes { get; init; } = Array.Empty<string>();
    /// <summary>The entity the mention was confirmed or linked into, when it was.</summary>
    public string? ChosenEntityId { get; init; }
    /// <summary>The ids the decision read (for example a closed fact, or a copy).</summary>
    public IReadOnlyList<string> InputIds { get; init; } = Array.Empty<string>();
    /// <summary>The ids the decision produced or bound (decisions, facts, survivors).</summary>
    public IReadOnlyList<string> OutputIds { get; init; } = Array.Empty<string>();
    /// <summary>Milliseconds spent on the decision, when measured.</summary>
    public double ElapsedMs { get; init; }
    /// <summary>When the decision was made, by the library's clock (<see cref="TimeProvider"/>).</summary>
    public DateTimeOffset TimestampUtc { get; init; }
    /// <summary>
    /// TRACE-2b: groups the records of one assembled recall (a new random id per recall); null on a write-time record. Ids only.
    /// </summary>
    public string? RecallId { get; init; }
    /// <summary>
    /// TRACE-2b: joins a recall's records to its question without the text: the lowercase hex SHA-256 of the question's UTF-8
    /// text exactly as the assembler received it; null on a write-time record.
    /// </summary>
    public string? QuestionKey { get; init; }
}
