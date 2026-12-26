using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Stubs;

namespace AgentMemory.Scenarios;

/// <summary>DETERMINISTIC-IDS (<c>--ordered-ids</c>): the id generator one store is built with.</summary>
internal static class ScenarioIds
{
    /// <summary>
    /// A generator whose ids sort in the order they were made and are the same on every rebuild: a held clock and a fixed
    /// generator number, so the ids are the counter alone. Ids feed content hashes (an identity connection's id hashes its
    /// source message ids) and store reads end ties on the id; with wall-clock ids and a per-process number, two
    /// connections written in one script minute came back in either order on each rebuild (REPLAY-TIES, 26 Dec).
    /// The scenario tool writes one store at a time and the library makes ids in order within a turn, so equal input
    /// makes equal ids.
    /// </summary>
    public static IIdGenerator CreateOrdered() => new OrderedIdGenerator(new HeldClock(), 0);

    private sealed class HeldClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }
}
