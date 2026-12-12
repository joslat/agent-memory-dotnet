namespace AgentMemory.Abstractions.Domain;

/// <summary>
/// R9-RECORD: a name the store-aware writer found in the last message of a turn, listed so that evidence-based identity can
/// keep a record of the mentions no identity path confirmed (<c>LlmExtractionOptions.MemoryWriterUnresolvedMentions</c>,
/// opt-in). It is not a mention: nothing is decided, created, joined or bound from it. Only identity reads it, and only to
/// write an <see cref="UnresolvedMention"/> record when the name fits a stored entity and no decision of the turn covers it.
/// </summary>
public sealed record ListedMention
{
    /// <summary>The free scan of the last message: its capitalised runs and the shown stored names it says whole.</summary>
    public const string ScanOrigin = "scan";

    /// <summary>A name a listing call gave (not built yet: R9-RECORD option 2).</summary>
    public const string ListedOrigin = "listed";

    /// <summary>The words as the message says them.</summary>
    public required string Said { get; init; }

    /// <summary>Where <see cref="Said"/> starts in the last message (inclusive).</summary>
    public int QuoteStart { get; init; }

    /// <summary>Where <see cref="Said"/> ends in the last message (exclusive).</summary>
    public int QuoteEnd { get; init; }

    /// <summary>The entity type the name was shown under, when it is a shown stored name; null when unknown.</summary>
    public string? Type { get; init; }

    /// <summary>The stored entity the listing names (a shown label's entity), or null: the scan points at nothing.</summary>
    public string? EntityId { get; init; }

    /// <summary>Where the name came from: <see cref="ScanOrigin"/> or <see cref="ListedOrigin"/>.</summary>
    public string Origin { get; init; } = ScanOrigin;
}
