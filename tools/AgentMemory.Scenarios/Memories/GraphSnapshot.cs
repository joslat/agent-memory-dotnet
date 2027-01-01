namespace AgentMemory.Scenarios.Memories;

/// <summary>What a written store holds for its owner, read straight from Neo4j (<c>GraphMemory.SnapshotAsync</c>), as the report keeps it.</summary>
internal sealed record GraphSnapshot(
    IReadOnlyList<StoredFact> Facts,
    IReadOnlyList<string> Closed,
    IReadOnlyList<string> Entities,
    IReadOnlyList<string> Relationships,
    IReadOnlyList<string> Preferences)
{
    /// <summary>CLOSED-CHOOSE: the closed facts with their sources, reason and successors (empty in older reports).</summary>
    public IReadOnlyList<ClosedFact> ClosedFacts { get; init; } = [];

    /// <summary>
    /// CLASS-AWARE-CLOSE: the closes held on a store written with <c>--class-aware-close</c> (<c>POSSIBLY_REPLACED_BY</c>); null, and
    /// left out of the report, for every other store, so a report written without the switch is as before.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<HeldClose>? HeldCloses { get; init; }
}

/// <summary>A held close: the old fact that stays live, the new fact that would have closed it, and what the close would have rested on.</summary>
internal sealed record HeldClose(string OldFactId, string NewFactId, string? Source, string? ClosedClass, string? ClosingClass, string? SameIdentity);

/// <summary>A closed fact as the snapshot keeps it: the fact (with its sources), why it was closed, and the facts it was superseded by.</summary>
internal sealed record ClosedFact(StoredFact Fact, string? Reason, IReadOnlyList<string> SupersededBy);
