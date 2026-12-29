namespace AgentMemory.Abstractions.Options;

/// <summary>
/// The whole decision record (design 44, phase 1): every held identity record keeps, on the graph, all the candidates weighed for
/// it and the messages it was said in, and every answer the held-record pass gave it, linked or not. A held record gets a
/// <c>CONSIDERED</c> edge (rank, by) to each of the owner's candidates it keeps and a <c>SAID_IN</c> edge to each source
/// message; the held-record pass writes <c>identity_answer</c>, <c>identity_answer_by</c>, <c>identity_answer_reason</c>,
/// <c>identity_answer_pick</c> and <c>identity_answer_count</c> on the record, and a label and whether it was shown on each
/// <c>CONSIDERED</c> edge. Nothing reads these edges or properties: recall, resolution and decisions are unchanged. Captured with
/// the other identity switches.
/// <b>What off costs: nothing.</b> No query is added, no edge or property is written.
/// </summary>
public sealed record WholeRecordOptions
{
    /// <summary>Writes the whole record. Off by default.</summary>
    public bool Enabled { get; set; }
}
