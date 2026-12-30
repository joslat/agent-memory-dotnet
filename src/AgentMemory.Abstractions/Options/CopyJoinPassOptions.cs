namespace AgentMemory.Abstractions.Options;

/// <summary>
/// The copy-join pass: at the end of a conversation session, a stored entity known only by one word ("Ana") joins the single
/// stored entity of the same type whose full name starts with that word ("Ana Lopez"), when the two were never said in one
/// message. No model is asked; the join is the entity merge every other path uses, so mentions, facts, relationships and identity
/// records follow the survivor, and the copy is retired. Two or more full names with the word, or none, leave the copy alone.
/// Captured with the other identity switches.
/// <b>What off costs: nothing.</b> The pass is not registered, no query is issued, nothing moves.
/// </summary>
public sealed record CopyJoinPassOptions
{
    /// <summary>
    /// Registers <see cref="Services.ICopyJoinPass"/> (needs identity to run). Off by default: the service does not exist, so a
    /// host that never calls it, and a host that has not switched it on, pay nothing.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The entity types whose copies are joined. People by default: a first name standing for a full name is how people are
    /// named, and it is the case the pass was measured on.
    /// </summary>
    public IReadOnlyList<string> Types { get; set; } = ["PERSON"];

    /// <summary>
    /// Also joins identities kept apart by a Pending decision (COPY-JOIN-PENDING, REGISTER 30 Dec 2026). A Pending decision
    /// preserves a separate identity with a reviewable proposal, so its observation can be a copy or a holder like any other
    /// identity; only a Confirmed decision's observation (a duplicate of the identity it joined) stays out. The merge carries the
    /// decision and its fact bindings to the survivor, where the proposal stays reviewable. Off by default: the pass reads
    /// <see cref="Repositories.IIdentityDecisionRepository.ListLiveIdentitiesAsync"/>, which leaves both kinds of observation out.
    /// </summary>
    public bool JoinPendingIdentities { get; set; }
}
