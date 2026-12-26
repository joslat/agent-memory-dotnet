using AgentMemory.Gate;

namespace AgentMemory.Scenarios;

/// <summary>
/// RECALL-GATE (<c>--recall-gate</c>, strategy review 11 step 1): Recommended is defined by its retrieval gate (a judge
/// picks what reaches the prompt; <c>MemoryPresetChoice</c>), so a recall arm named for Recommended means little without
/// it. On, an arm with no gate of its own gets the gate on recall only: the judge mode of Recommended's gate half, with its
/// update judge off, so the write path, and the store it writes, stay exactly the recorded ones and a recorded store can
/// be asked again under the real baseline. Off (the default), every arm is as it was.
/// </summary>
internal static class RecallGate
{
    /// <summary>Whether arms without a gate of their own get the recall-only gate.</summary>
    public static bool On { get; set; }

    /// <summary>The recall-only setting, applied after <see cref="MemoryGateOptions.ApplyRecommended"/>.</summary>
    public static readonly Action<MemoryGateOptions> RecallOnly = g => g.UpdateJudge = false;

    /// <summary>The gate an arm runs: its own when it has one, else the recall-only gate when <see cref="On"/>, else none.</summary>
    public static Action<MemoryGateOptions>? For(Action<MemoryGateOptions>? own) => own ?? (On ? RecallOnly : null);
}
