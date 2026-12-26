using System.Security.Cryptography;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Stubs;

namespace AgentMemory.Scenarios;

/// <summary>
/// DETERMINISTIC-IDS (<c>--ordered-ids</c>): the ids one run's stores make. Ids and owner ids feed content hashes (an
/// identity connection's or observation's id hashes its owner and its source message ids), and store reads end ties on the
/// id: with wall-clock ids, a per-process number and a random owner suffix, two connections written in one script minute
/// came back in either order on each rebuild (REPLAY-TIES, 26 Dec). <see cref="Reproducible"/> (ordered ids on the run's own
/// disposable database) makes them the same on every rebuild: a held clock, so an id is its store's counter and the store's
/// number (given in the order the run creates its stores, so two stores never make the same id), and a fixed owner suffix.
/// The scenario tool creates its stores and writes them in a fixed order, so equal input makes equal ids. On any other
/// database the ids stay apart from every other run's: wall-clock ids and a random suffix.
/// </summary>
internal sealed class ScenarioIds
{
    private int _stores;

    /// <summary>The run's numbering.</summary>
    public static ScenarioIds Run { get; } = new();

    /// <summary>Ordered ids on the run's own disposable database: the same ids on every rebuild.</summary>
    public bool Reproducible { get; set; }

    /// <summary>The suffix that keeps this run's owners apart from other runs' in one database.</summary>
    public string RunSuffix() => Reproducible ? "00000000" : Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));

    /// <summary>The next store's generator: its ids sort in the order they were made.</summary>
    public IIdGenerator CreateOrdered() => Reproducible
        ? new OrderedIdGenerator(new HeldClock(), (uint)(Interlocked.Increment(ref _stores) - 1))
        : new OrderedIdGenerator();

    private sealed class HeldClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }
}
