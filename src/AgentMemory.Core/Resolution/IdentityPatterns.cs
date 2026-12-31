namespace AgentMemory.Core.Resolution;

/// <summary>
/// The one bound on identity's name patterns (relation cues, unresolved-mention records, name filings,
/// fact ends, the gated reader's name checks, the identity policy). A bound keeps a pathological input from hanging a write;
/// a match that runs out of it still fails the ingestion, as before. It was 50 ms at each site, which a busy host reached on
/// an ordinary turn (identity integration cases failed while the machine was loaded). Results are
/// the same whenever no match runs out of time.
/// </summary>
internal static class IdentityPatterns
{
    /// <summary>One second a match.</summary>
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
}
