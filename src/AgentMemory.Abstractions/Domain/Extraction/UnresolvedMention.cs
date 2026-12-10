namespace AgentMemory.Abstractions.Domain;

/// <summary>
/// R9-RECORD: a mention of a turn that fits stored entities but that no identity path kept (a refused implied reference, or
/// a listed name no decision of the turn covers), with the entities it fits, ranked. A record only: it is not an entity, has
/// no name, vector or decision, and never creates or changes an entity, a decision, a binding or an alias. Written by
/// evidence-based identity when <c>LlmExtractionOptions.MemoryWriterUnresolvedMentions</c> is on (opt-in), in the turn's
/// identity transaction, for owned writes only.
/// </summary>
public sealed record UnresolvedMention
{
    /// <summary>A refused implied reference.</summary>
    public const string RefusedOrigin = "refused";

    /// <summary>
    /// "unresolved-mention-" and the SHA-256 of the owner, the message and <see cref="SaidCanonical"/>: a retried turn
    /// writes the same record, and a replay gives the same id.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>The owner whose write this was (records are owned only).</summary>
    public required string OwnerId { get; init; }

    /// <summary>The words as said, at most 120 characters.</summary>
    public required string Said { get; init; }

    /// <summary>The canonical form of <see cref="Said"/> (lower case, single spaces): one record per message and form.</summary>
    public required string SaidCanonical { get; init; }

    /// <summary>The type the words were said or shown as, or null when unknown.</summary>
    public string? SaidType { get; init; }

    /// <summary>Where the words start in the message (inclusive).</summary>
    public int QuoteStart { get; init; }

    /// <summary>Where the words end in the message (exclusive).</summary>
    public int QuoteEnd { get; init; }

    /// <summary>When the message was said; null when unknown.</summary>
    public DateTimeOffset? SaidAtUtc { get; init; }

    /// <summary>When the record was first written.</summary>
    public DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>The message the words were said in (stored as <c>identity_source_ids</c>, which import rewrites).</summary>
    public IReadOnlyList<string> SourceMessageIds { get; init; } = Array.Empty<string>();

    /// <summary>At most five live entities of the owner the words fit, best first; a live, owned pointer first of all.</summary>
    public IReadOnlyList<string> CandidateIds { get; init; } = Array.Empty<string>();

    /// <summary>
    /// The entity a refused reference pointed at (or a listing call's reference), kept only when it is a live entity of the
    /// owner (then also the first candidate); null for the scan.
    /// </summary>
    public string? PointerId { get; init; }

    /// <summary><see cref="RefusedOrigin"/>, <see cref="ListedMention.ScanOrigin"/> or <see cref="ListedMention.ListedOrigin"/>.</summary>
    public required string Origin { get; init; }

    /// <summary>For a refused reference, the code of the identity check that refused it; null otherwise.</summary>
    public string? RefusalCode { get; init; }

    /// <summary>The facts written in the same turn whose subject or object is <see cref="Said"/>: each gets a link to the record.</summary>
    public IReadOnlyList<string> FactIds { get; init; } = Array.Empty<string>();
}
