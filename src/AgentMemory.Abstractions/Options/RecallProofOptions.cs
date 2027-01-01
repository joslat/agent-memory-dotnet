namespace AgentMemory.Abstractions.Options;

/// <summary>
/// Recall's proof-based gates: what keeps a wrong-person line out of the prompt on every lane, not only the lane where it was
/// found. <b>What off costs: nothing.</b> No query, request, prompt or trace record is added, and each lane behaves as before.
/// </summary>
public sealed record RecallProofOptions
{
    /// <summary>
    /// One gate on every lane. (1) A fact the namesake line judge marks as another person's takes its source messages with it:
    /// a recalled past message that is a source of a dropped fact line and of no judged line that stays leaves the context too
    /// (needs <see cref="RecallOptions.NamesakeLineJudge"/>; a judge that fails or runs out of time drops nothing, as before).
    /// (2) With <see cref="Domain.RecallRequest.AskedIdentity"/>, the host key's veto, which filtered the fact lane only,
    /// reaches the entities, the relationships and the past messages that belong to an identity the keys set apart, using only
    /// what the fact pass already read. Each item dropped is traced. Off by default.
    /// </summary>
    public bool OneGateEveryLane { get; init; }
}
