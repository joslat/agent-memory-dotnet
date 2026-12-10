using System.Collections.Concurrent;
using System.Text.Json;

namespace AgentMemory.Scenarios;

/// <summary>
/// R9-REPLAY (wave 59, M1 table n): the model replies a stored run recorded, served again for the same requests, so a run
/// can be repeated without paying for what was already asked. The key is the exact request body the metered handler
/// recorded (after its own caps), so a reply is reused only for a byte-identical request. Requests that repeat within a
/// run get their recorded replies in order; past the last one, the last is served again.
/// </summary>
/// <remarks>
/// <see cref="ReplayMisses.Fail"/> refuses any request the recording does not hold, so nothing leaves the machine and
/// nothing is reserved: it measures how much of a run replays (a dry replay). <see cref="ReplayMisses.Live"/> sends only
/// the misses to the provider, metered and paced as any call.
/// </remarks>
internal sealed class RecordedReplies
{
    private readonly ConcurrentDictionary<string, Queue<string>> _replies = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _last = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _hits = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _misses = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public RecordedReplies(IEnumerable<string> logs, ReplayMisses misses)
    {
        Misses = misses;
        foreach (var log in logs)
        {
            foreach (var line in File.ReadLines(log))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var entry = JsonDocument.Parse(line);
                var root = entry.RootElement;
                if (!root.TryGetProperty("phase", out var phase) || phase.GetString() != "completed") continue;
                if (!root.TryGetProperty("status", out var status) || status.GetInt32() != 200) continue;
                if (root.GetProperty("request").GetString() is not { } request ||
                    root.GetProperty("response").GetString() is not { } response) continue;
                _replies.GetOrAdd(request, _ => new Queue<string>()).Enqueue(response);
                _last[request] = response;
                Recorded++;
            }
        }
    }

    public ReplayMisses Misses { get; }

    /// <summary>Replies read from the recordings.</summary>
    public int Recorded { get; }

    /// <summary>The recorded reply to this exact request, if there is one; counts a hit or a miss for <paramref name="role"/>.</summary>
    public bool TryReply(string role, string request, out string response)
    {
        lock (_gate)
        {
            if (_replies.TryGetValue(request, out var queue))
            {
                response = queue.Count > 0 ? queue.Dequeue() : _last[request];
                _hits.AddOrUpdate(role, 1, (_, n) => n + 1);
                return true;
            }
            _misses.AddOrUpdate(role, 1, (_, n) => n + 1);
            response = "";
            return false;
        }
    }

    /// <summary>Hits and misses by role, for the run's report.</summary>
    public object Summary => new
    {
        recorded = Recorded,
        misses = Misses.ToString().ToLowerInvariant(),
        hits = _hits.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value),
        missed = _misses.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value),
    };
}

/// <summary>What a replay does with a request its recordings do not hold.</summary>
internal enum ReplayMisses
{
    /// <summary>Refuse it: nothing is sent (a dry replay).</summary>
    Fail,

    /// <summary>Send it to the provider, metered and paced.</summary>
    Live,
}
