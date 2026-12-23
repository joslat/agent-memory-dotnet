using AgentMemory.Abstractions.Services;

namespace AgentMemory.Core.Stubs;

/// <summary>
/// DETERMINISTIC-IDS (opt-in): an <see cref="IIdGenerator"/> whose ids sort, in ordinal string order, in the order they
/// were made. Like <see cref="GuidIdGenerator"/>'s, each id is 32 lowercase hexadecimal characters (so it also reads as a
/// GUID in the "N" format): the wall-clock millisecond (12 digits, never going back), a counter within that millisecond
/// (12 digits) and a number drawn once for the generator (8 digits), which keeps two processes' ids apart.
/// </summary>
/// <remarks>
/// <para>
/// Store queries end their ties on the id: the items one turn writes share one <c>created_at</c>, and an ordering such as
/// <c>ORDER BY r.created_at DESC, r.id LIMIT $limit</c> then cuts the tie by id. With random ids a store rebuilt from the
/// same conversation and the same model replies keeps a different subset there, so the writer is shown other stored items
/// and the two stores drift apart (iteration REPLAY-DETERMINISM: a replay of a recorded sealed read first differed at its
/// 932nd writer call, every call before it replayed). With these ids the tie resolves in write order, the same on every
/// rebuild, so equal input builds an equal store and a recorded run replays exactly (with
/// <c>Neo4jOptions.ExactVectorScores</c>, which removes the vector index's approximate scores).
/// </para>
/// <para>
/// Register it before the memory services to use it (<c>services.AddSingleton&lt;IIdGenerator, OrderedIdGenerator&gt;()</c>;
/// the library adds <see cref="GuidIdGenerator"/> only when no generator is registered). Ids made by one generator sort in
/// its order of making; ids of two processes interleave by their wall-clock millisecond. An id says roughly when it was made.
/// </para>
/// </remarks>
public sealed class OrderedIdGenerator : IIdGenerator
{
    private const long MaxCounter = 0xFFFF_FFFF_FFFFL;
    private readonly TimeProvider _clock;
    private readonly uint _instance;
    private readonly object _gate = new();
    private long _lastMillisecond = -1;
    private long _counter;

    /// <summary>Uses the system's wall clock.</summary>
    public OrderedIdGenerator() : this(TimeProvider.System, (uint)Random.Shared.NextInt64(0, 1L << 32)) { }

    /// <summary>For tests: the clock the millisecond is read from, and the generator's own number.</summary>
    public OrderedIdGenerator(TimeProvider clock, uint instance)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        _instance = instance;
    }

    /// <inheritdoc/>
    public string GenerateId()
    {
        long millisecond, counter;
        lock (_gate)
        {
            var now = Math.Max(0, _clock.GetUtcNow().ToUnixTimeMilliseconds());
            if (now > _lastMillisecond)
            {
                _lastMillisecond = now;
                _counter = 0;
            }
            else if (++_counter > MaxCounter)
            {
                // A clock held back (or 2^48 ids in one millisecond): move to the next millisecond, never repeat.
                _lastMillisecond++;
                _counter = 0;
            }
            millisecond = _lastMillisecond;
            counter = _counter;
        }
        return string.Create(32, (millisecond, counter, _instance), static (span, state) =>
        {
            state.millisecond.TryFormat(span[..12], out _, "x12");
            state.counter.TryFormat(span.Slice(12, 12), out _, "x12");
            state.Item3.TryFormat(span[24..], out _, "x8");
        });
    }
}
