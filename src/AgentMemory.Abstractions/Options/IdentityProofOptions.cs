namespace AgentMemory.Abstractions.Options;

/// <summary>
/// The said form of each person mention: where the message says the name the writer wrote, kept on the graph as an
/// <c>IdentityMention</c> beside the decision that names the person, linked to the message, the decision and each fact end it
/// names. Found by code from the message and the writer's own names: no model is called and no word list is read. Nothing reads
/// these nodes: recall, resolution, decisions and bindings are unchanged. Needs identity to run and the
/// <c>identity-evidence</c> store extension. Captured with the other identity switches.
/// <b>What off costs: nothing.</b> No query is added, no node, edge or property is written, and no request changes.
/// </summary>
public sealed record IdentityProofOptions
{
    /// <summary>Writes the said form of every person mention of an ingestion. Off by default.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// A review below the decision's current authority rank changes nothing: a model (an actor starting <c>system:</c>) may not
    /// undo what the user (the owner as actor) or a reviewer the host authorized decided. The ranks are the ones written with
    /// <see cref="Enabled"/>: host key 6, user 5, reviewer 4, proved rule 3, model 2, presumed rule 1; equal or higher rank
    /// may change the decision, and a decision with no stored rank may be changed by anyone. A refused review writes no revision
    /// and returns <c>IdentityReviewResult.RefusedCode</c> <c>authority_rank</c>. Needs <see cref="Enabled"/>; without it nothing
    /// is refused. Off by default. <b>What off costs: nothing.</b> No query is added.
    /// </summary>
    public bool RefuseLowerRank { get; set; }
}
