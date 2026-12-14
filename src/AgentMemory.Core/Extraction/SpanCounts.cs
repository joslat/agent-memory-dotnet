using System.Diagnostics;

namespace AgentMemory.Core.Extraction;

/// <summary>
/// ER-YARD-TRACE: counts kept as tags on a span, so a drop that changes no stored count still leaves a number in the run's
/// trace. Nothing is counted when no listener records the span.
/// </summary>
internal static class SpanCounts
{
    /// <summary>Adds <paramref name="by"/> to the integer tag <paramref name="tag"/> of <paramref name="activity"/>.</summary>
    public static void Add(Activity? activity, string tag, int by = 1)
    {
        if (activity is null || by <= 0) return;
        activity.SetTag(tag, (activity.GetTagItem(tag) as int? ?? 0) + by);
    }

    /// <summary>
    /// Adds to the current span only when it is <paramref name="operationName"/>: a helper that has no span of its own counts
    /// on its caller's, never on whatever span happens to be current.
    /// </summary>
    public static void AddToCurrent(string operationName, string tag, int by = 1)
    {
        if (Activity.Current is { } current && current.OperationName == operationName) Add(current, tag, by);
    }
}
