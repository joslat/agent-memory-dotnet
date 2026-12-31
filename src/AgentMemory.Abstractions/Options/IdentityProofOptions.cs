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
}
