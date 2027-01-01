namespace AgentMemory.Neo4j.Repositories;

/// <summary>
/// Reads and writes of the identity proof schema (migration 0009): <c>IdentityMention</c>, <c>IdentityHypothesis</c>, the proof
/// properties of a decision and <c>ClosurePremise</c>. Opt-in storage: no ingestion, recall or review path calls the writes
/// yet, so a store written with every identity switch off holds none of these nodes or properties. Every write is idempotent
/// (a MERGE on the unique id), is the owner's only, and leaves existing nodes, edges and properties as they were.
/// </summary>
internal interface IIdentityProofRepository
{
    /// <summary>True when the identity-evidence extension is enabled; otherwise every write does nothing and every read is empty.</summary>
    bool IsEnabled { get; }

    /// <summary>Writes mentions and returns their ids, in order. A mention that is written again is the same node.</summary>
    Task<IReadOnlyList<string>> SaveMentionsAsync(string ownerId, IReadOnlyList<IdentityMentionRecord> mentions, CancellationToken cancellationToken = default);

    /// <summary>The owner's mentions said in one message, in the order they were said.</summary>
    Task<IReadOnlyList<IdentityMentionRecord>> ListMentionsAsync(string ownerId, string messageId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes the proof properties on the decision's revision <paramref name="revision"/> and, when that is the current one, on the
    /// decision. False when nothing was written: the decision or revision is not the owner's, or a higher authority rank holds the current state.
    /// </summary>
    Task<bool> SaveDecisionProofAsync(string ownerId, string decisionId, int revision, IdentityDecisionProof proof, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes the candidates of one revision of a decision (exactly one <c>new</c>, at most one chosen) and returns their ids in order.
    /// Empty when the decision or revision is not the owner's.
    /// </summary>
    Task<IReadOnlyList<string>> SaveHypothesesAsync(string ownerId, string decisionId, int revision, IReadOnlyList<IdentityHypothesisRecord> hypotheses,
        CancellationToken cancellationToken = default);

    /// <summary>The candidates of one revision of a decision, by rank.</summary>
    Task<IReadOnlyList<IdentityHypothesisRecord>> ListHypothesesAsync(string ownerId, string decisionId, int revision, CancellationToken cancellationToken = default);

    /// <summary>Writes premises and returns their ids, in order. A premise needs both facts to be the owner's; one that does not is not written.</summary>
    Task<IReadOnlyList<string>> SaveClosurePremisesAsync(string ownerId, IReadOnlyList<ClosurePremiseRecord> premises, CancellationToken cancellationToken = default);

    /// <summary>The premises a closed fact stands on (<c>CLOSED_ON</c>), with the decision and revision each side relied on.</summary>
    Task<IReadOnlyList<ClosurePremiseRecord>> ListClosurePremisesAsync(string ownerId, string closedFactId, CancellationToken cancellationToken = default);

    /// <summary>
    /// What a close of <paramref name="closedFactId"/> by <paramref name="closingFactId"/> is about to overwrite, and the person-subject links of
    /// both facts. Null when either fact is not the owner's. Joins the ambient write transaction when there is one, so the read and the
    /// close see the same store.
    /// </summary>
    Task<CloseContext?> ReadCloseContextAsync(string ownerId, string closedFactId, string closingFactId, CancellationToken cancellationToken = default);

    /// <summary>Removes one premise (and its edges) by its ids; false when it does not exist or is not the owner's. Undoes a premise whose close did not apply.</summary>
    Task<bool> DeleteClosurePremiseAsync(string ownerId, string closedFactId, string closingFactId, CancellationToken cancellationToken = default);

    /// <summary>
    /// ClassAwareClose: marks a held close, <c>(closed:Fact)-[:POSSIBLY_REPLACED_BY]-&gt;(closing:Fact)</c>, only between two facts of
    /// the owner. Written again for the same pair it is the same edge: its first <c>created_at</c> stays, the rest is set anew.
    /// False when either fact is not the owner's. Joins the ambient write transaction when there is one.
    /// </summary>
    Task<bool> SavePossibleReplacementAsync(string ownerId, PossibleReplacementRecord mark, CancellationToken cancellationToken = default);
}
