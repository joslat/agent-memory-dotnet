namespace AgentMemory.Abstractions.Domain;

/// <summary>
/// Machine-readable outcome of one memory item at one ingestion stage (#101). A single logical item
/// (e.g. one fact) may have more than one outcome across the pipeline -- e.g. a
/// <see cref="IngestionStage.Persistence"/> success followed by a <see cref="IngestionStage.Provenance"/>
/// failure -- since each stage's result is independently meaningful for retries and auditing.
/// </summary>
public sealed record IngestionItemOutcome
{
    /// <summary>The kind of item this outcome describes.</summary>
    public required MemoryItemKind Kind { get; init; }

    /// <summary>The pipeline stage this outcome was recorded at.</summary>
    public required IngestionStage Stage { get; init; }

    /// <summary>Whether the item succeeded, was skipped, or failed at this stage.</summary>
    public required IngestionItemStatus Status { get; init; }

    /// <summary>
    /// A human-readable identifier for the item, for correlating this outcome back to the source data
    /// (e.g. an entity name, or "Subject Predicate Object" for a fact). Not a persisted identifier.
    /// </summary>
    public string? SourceKey { get; init; }

    // The writer kept the observed name and declined to identify it by
    // reference. This is a notice on a surviving operation, not a second
    // operation. Only the identity store can establish the actual person.
    internal bool RetainedRepeatedName { get; init; }

    /// <summary>The persisted node/edge id, when the item reached persistence successfully.</summary>
    public string? PersistedId { get; init; }

    /// <summary>A stable, machine-readable error code (see <c>MemoryErrorCodes</c>), when <see cref="Status"/> is not <see cref="IngestionItemStatus.Succeeded"/>.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>
    /// A diagnostic message, when applicable. Must not include prompts, complete memory contents,
    /// secrets, connection strings, or provider credentials.
    /// </summary>
    public string? ErrorMessage { get; init; }

    /// <summary>Whether retrying this item (e.g. via fail-fast + re-submission) is expected to be safe/useful.</summary>
    public bool Retryable { get; init; }

    /// <summary>
    /// G4 (PLAN 40.48): what a successful write did (created, already stored) or, for a skipped duplicate, that it was
    /// folded into another item. <see cref="MemoryWriteEffect.Unreported"/> where the write path does not know.
    /// </summary>
    public MemoryWriteEffect Effect { get; init; }

    /// <summary>
    /// G4: the ids of the memories this write closed (a change or a correction it superseded): a fact's, and a preference's
    /// closed by the update judge (<c>IMemoryUpdateJudge</c>). A strictly paired writer replacement
    /// reports both the prior fact and prior relationship on the fact outcome. Empty when it closed nothing.
    /// </summary>
    public IReadOnlyList<string> Closed { get; init; } = [];

    /// <summary>
    /// At write time this fact's subject still needed identity review, so the
    /// requested correction was left open without asking the update judge.
    /// Only reported with the pending-subject deferral option. False alone
    /// does not establish a replacement. Check <see cref="Closed"/> for that.
    /// Reviewing an identity does not automatically retry the correction.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CorrectionNeedsIdentityReview { get; init; }
}
