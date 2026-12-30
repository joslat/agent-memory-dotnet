namespace AgentMemory.Abstractions.Options;

/// <summary>
/// The new-person review (NEW-PERSON-REVIEW in the identity register): at the end of a conversation session, each person the
/// session stored as someone new is put to a reader with that session's messages and the owner's people stored before it
/// (their names and a few of their earlier facts). When the reader says it is one of them (called by another form of the name
/// or by a description), the new entity joins that person through the entity merge every other path uses, and the answer is
/// kept on the graph (<c>CONSIDERED</c> edges to every person shown). Captured with the other identity switches.
/// <b>What off costs: nothing.</b> The pass is not registered, no query is issued, nothing is asked or moved.
/// </summary>
public sealed record NewPersonReviewOptions
{
    /// <summary>
    /// The key of the <c>IIdentityAdjudicator</c> the review asks when the host registered one under it (a keyed service), so
    /// the review can use another model than the writer's; without one it asks the default adjudicator.
    /// </summary>
    public const string AdjudicatorKey = "new-person-review";

    /// <summary>
    /// Registers <see cref="Services.INewPersonReviewPass"/> (needs identity to run and an adjudicator). Off by default: the
    /// service does not exist, so a host that never calls it, and a host that has not switched it on, pay nothing.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>The entity types reviewed. People by default: the case the review was measured on.</summary>
    public IReadOnlyList<string> Types { get; set; } = ["PERSON"];

    /// <summary>
    /// At most this many earlier people are shown for one new person: the most recently mentioned first (their latest evidence
    /// message before the session). 1 to 200.
    /// </summary>
    public int MaxPeople { get; set; } = 60;

    /// <summary>At most this many facts are shown for each earlier person: facts it is the subject of, said before the session, oldest first. 0 to 20.</summary>
    public int FactsPerPerson { get; set; } = 4;

    /// <summary>At most this many new people of one session are reviewed in one run (by creation time, then id).</summary>
    public int MaxReviewsPerSession { get; set; } = 40;

    /// <summary>
    /// Join only an answer the reader calls sure. Off by default: the mechanism test joined every "same" answer (32 right, 0
    /// wrong in 105 decisions, 10 of the right ones unsure).
    /// </summary>
    public bool SurePicksOnly { get; set; }

    /// <summary>
    /// NPR-PENDING-END: people known only through a held mention (the observation of a Pending decision) are stored people the
    /// reader is shown, and can be reviewed as new. Off by default: the review leaves them out as shadows, as it was measured
    /// (on v24s they were 53 of 96 stored people, and the only right partner in 5 of 13 should-join cases).
    /// </summary>
    public bool IncludePendingIdentities { get; set; }

    /// <summary>The reasoning effort the request names ("none", "low", "medium", "high", "extra-high"), or null to send none.</summary>
    public string? ReasoningEffort { get; set; }

    /// <summary>The longest wait for one reader call; null uses the identity default (<c>AdjudicationTimeout</c>).</summary>
    public TimeSpan? AdjudicationTimeout { get; set; }

    /// <summary>The model the reader is, for the answer's reason on the graph (a label only; null says "reader model unknown").</summary>
    public string? ReaderModelId { get; set; }
}
