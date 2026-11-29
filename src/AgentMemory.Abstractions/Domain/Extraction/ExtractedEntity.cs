namespace AgentMemory.Abstractions.Domain;

/// <summary>
/// An entity extracted from text, before persistence.
/// </summary>
public sealed record ExtractedEntity
{
    /// <summary>
    /// Name of the entity.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Type classification.
    /// </summary>
    public required string Type { get; init; }

    /// <summary>
    /// Optional subtype.
    /// </summary>
    public string? Subtype { get; init; }

    /// <summary>
    /// Optional description.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// Confidence score (0.0 to 1.0).
    /// </summary>
    public double Confidence { get; init; } = 1.0;

    /// <summary>
    /// Alternative names or aliases.
    /// </summary>
    public IReadOnlyList<string> Aliases { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Additional attributes.
    /// </summary>
    public IReadOnlyDictionary<string, object> Attributes { get; init; } =
        new Dictionary<string, object>();

    /// <summary>
    /// Optional writer claim that this mention names a stored entity it was shown. Null unless a store-aware writer in
    /// event-identity mode sets it; read only by evidence-based identity, never as identity proof.
    /// </summary>
    public ExtractedEntityReference? Reference { get; init; }

    /// <summary>
    /// IBP-5: a mention a store-aware writer added for a name its fact gives, where two or more stored entities it was shown
    /// share that name. It carries no reference: evidence-based identity puts it to its adjudicator like any mention and
    /// keeps it only when that confirms one stored entity; otherwise it is dropped, with no decision and no proposal, and
    /// the fact stays as it was. Every other path ignores it.
    /// </summary>
    public bool ConfirmOnly { get; init; }
}
