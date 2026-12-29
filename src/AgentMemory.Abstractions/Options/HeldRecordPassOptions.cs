namespace AgentMemory.Abstractions.Options;

/// <summary>
/// The held-record pass (design 41): at the end of a conversation session, each unresolved-mention record the session left
/// held (<c>LlmExtractionOptions.MemoryWriterUnresolvedMentions</c>) is decided by a reader model, and a pick is linked to the stored entity it
/// refers to through the same decision-and-review path any later link takes. Captured with the other identity switches.
/// <b>What off costs: nothing.</b> The pass is not registered, no query is issued, no model is called, no request text moves.
/// </summary>
public sealed record HeldRecordPassOptions
{
    /// <summary>
    /// The key of the <c>IIdentityAdjudicator</c> the reader decider asks when the host registered one under it (a keyed
    /// service), so the pass can use another model than the writer's; without one it asks the default adjudicator.
    /// </summary>
    public const string AdjudicatorKey = "held-record-pass";

    /// <summary>
    /// Registers <see cref="Services.IHeldRecordPass"/> (needs identity to run and a decider). Off by default: the service
    /// does not exist, so a host that never calls it, and a host that has not switched it on, pay nothing.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// link only a pick the reader calls "sure". On by default (the unsure picks began too many wrong
    /// links in the offline measurement); off links any listed pick.
    /// </summary>
    public bool SurePicksOnly { get; set; } = true;

    /// <summary>
    /// How many candidates a record must still have, after the candidates are filtered (first mentioned earlier than the
    /// record, one per first-mention message, live and the owner's), to be decided. 1 decides every record with a candidate; 2
    /// decides shared names only.
    /// </summary>
    public int MinCandidates { get; set; } = 1;

    /// <summary>At most this many records of one session are decided in one run (the first, by message time then id).</summary>
    public int MaxRecordsPerSession { get; set; } = 40;

    /// <summary>
    /// the reasoning effort the request names ("none", "low", "medium", "high", "extra-high"), or null to
    /// send none and leave the client's own default. Only a reasoning model accepts one.
    /// </summary>
    public string? ReasoningEffort { get; set; }

    /// <summary>
    /// the longest wait for one reader call, or null (default) for <c>IdentityResolutionOptions.AdjudicationTimeout</c>.
    /// A call that times out leaves its record held.
    /// </summary>
    public TimeSpan? AdjudicationTimeout { get; set; }

    /// <summary>
    /// a label for the reader model, written into each link's review reason. The pass cannot read it from
    /// the adjudicator, so a host that uses another model for the pass (a keyed <c>IIdentityAdjudicator</c> named
    /// "held-record-pass") says which here. Never sent to a model.
    /// </summary>
    public string? ReaderModelId { get; set; }
}
