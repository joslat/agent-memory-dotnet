namespace AgentMemory.Abstractions.Domain;

/// <summary>Typed result of one model call that extracts every supported memory category.</summary>
public sealed record UnifiedExtractionResult
{
    // Preserve the original operation before a type filter or merge drops either proposal.
    internal IReadOnlyList<(string FactId, string RelationshipId)> PairedReplacements { get; init; } = [];

    /// <summary>Extracted entities.</summary>
    public IReadOnlyList<ExtractedEntity> Entities { get; init; } = Array.Empty<ExtractedEntity>();
    /// <summary>Extracted facts.</summary>
    public IReadOnlyList<ExtractedFact> Facts { get; init; } = Array.Empty<ExtractedFact>();
    /// <summary>Extracted preferences.</summary>
    public IReadOnlyList<ExtractedPreference> Preferences { get; init; } = Array.Empty<ExtractedPreference>();
    /// <summary>Extracted entity relationships.</summary>
    public IReadOnlyList<ExtractedRelationship> Relationships { get; init; } = Array.Empty<ExtractedRelationship>();

    /// <summary>
    /// Stored facts, by id, that a store-aware writer said the turn says again (its "confirm"): reinforced as a
    /// repeated write is (one more mention, confidence by <c>MemoryOptions.ConfidenceReinforcementAlpha</c>), never stored twice.
    /// </summary>
    public IReadOnlyList<string> ConfirmedFactIds { get; init; } = Array.Empty<string>();

    /// <summary>Stored preferences, by id, the turn says again: reinforced, never stored twice.</summary>
    public IReadOnlyList<string> ConfirmedPreferenceIds { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Proposed items the extractor could not keep, reported instead of lost (for example a writer operation whose quote is
    /// not in the message after its bounded correction). Empty unless the extractor reports them; the extraction stage
    /// adds them to the ingestion outcomes.
    /// </summary>
    public IReadOnlyList<IngestionItemOutcome> Outcomes { get; init; } = Array.Empty<IngestionItemOutcome>();

    /// <summary>
    /// R9-RECORD: the names a store-aware writer listed in the turn's last message, for evidence-based identity's
    /// unresolved-mention records (<c>LlmExtractionOptions.MemoryWriterUnresolvedMentions</c>, opt-in). Null when the option is
    /// off or does not apply (every other writer, extractor and path); an empty list when it is on and nothing was listed.
    /// Nothing is decided from it.
    /// </summary>
    public IReadOnlyList<ListedMention>? ListedMentions { get; init; }
}
