using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentMemory.Scenarios;

/// <summary>
/// R9-REPLAY (wave 59, M1 table n): the model replies a stored run recorded, served again for the same requests, so a run
/// can be repeated without paying for what was already asked. The key is the exact request body the metered handler
/// recorded (after its own caps), with one allowance: identifiers a run makes up (hex ids and hashes of 32 digits or more, GUIDs) differ between
/// runs, so they are matched by their order of first appearance, and the recorded reply's identifiers are rewritten to the
/// new run's before it is served. Requests that repeat within a run get their recorded replies in order; past the last
/// one, the last is served again, and the summary counts it under "reused" (WIRING-AUDIT W10).
/// </summary>
/// <remarks>
/// <see cref="ReplayMisses.Fail"/> refuses any request the recording does not hold, so nothing leaves the machine and
/// nothing is reserved: it measures how much of a run replays (a dry replay). <see cref="ReplayMisses.Live"/> sends only
/// the misses to the provider, metered and paced as any call.
/// </remarks>
internal sealed class RecordedReplies
{
    // An identifier never starts inside a JSON escape (\u0022 before an id would otherwise join it), and starts either after
    // a whole escape or after a character that is not a hex digit.
    private static readonly Regex Identifier = new(
        @"(?<!\\u[0-9a-fA-F]{0,3})(?:(?<=\\u[0-9a-fA-F]{4})|(?<![0-9a-fA-F]))" +
        "(?:[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}|[0-9a-f]{32,})",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly ConcurrentDictionary<string, Queue<(string[] Ids, string Reply)>> _replies = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string[] Ids, string Reply)> _last = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _hits = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _misses = new(StringComparer.Ordinal);
    // WIRING-AUDIT W10: past a shape's recorded replies its last one is served again; counted, so an exact-looking replay shows it.
    private readonly ConcurrentDictionary<string, int> _reused = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string[] Ids, string Reply)> _served = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>
    /// R9-SAME-REPEATS (<c>--replay-same-repeats</c>): once set, a request already answered since (recorded or live) gets that
    /// same reply again, so variants asked one after another over the same store get the same replies for the same requests,
    /// and differ only where their requests do. Unset, repeats take the recorded replies in order, as before.
    /// </summary>
    public bool SameRepeats { get; set; }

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
                var (shape, ids) = Shape(request);
                _replies.GetOrAdd(shape, _ => new Queue<(string[], string)>()).Enqueue((ids, response));
                _last[shape] = (ids, response);
                Recorded++;
            }
        }
    }

    public ReplayMisses Misses { get; }

    /// <summary>Replies read from the recordings.</summary>
    public int Recorded { get; }

    /// <summary>R9-SAME-REPEATS: a live reply to <paramref name="request"/>, served again to its repeats while <see cref="SameRepeats"/> is set.</summary>
    public void Answered(string request, string response)
    {
        if (!SameRepeats) return;
        lock (_gate)
        {
            var (shape, ids) = Shape(request);
            _served.TryAdd(shape, (ids, response));
        }
    }

    /// <summary>The recorded reply to this exact request, if there is one; counts a hit or a miss for <paramref name="role"/>.</summary>
    public bool TryReply(string role, string request, out string response)
    {
        lock (_gate)
        {
            var (shape, ids) = Shape(request);
            if (SameRepeats && _served.TryGetValue(shape, out var served))
            {
                response = Rename(served.Reply, served.Ids, ids);
                _hits.AddOrUpdate(role, 1, (_, n) => n + 1);
                return true;
            }
            if (_replies.TryGetValue(shape, out var queue))
            {
                if (queue.Count == 0) _reused.AddOrUpdate(role, 1, (_, n) => n + 1);
                var (recordedIds, reply) = queue.Count > 0 ? queue.Dequeue() : _last[shape];
                if (SameRepeats) _served[shape] = (recordedIds, reply);
                response = Rename(reply, recordedIds, ids);
                _hits.AddOrUpdate(role, 1, (_, n) => n + 1);
                return true;
            }
            _misses.AddOrUpdate(role, 1, (_, n) => n + 1);
            response = "";
            return false;
        }
    }

    /// <summary>
    /// The request with each distinct identifier replaced by its order of first appearance, and the identifiers. A chat
    /// message whose content is a JSON object with a "candidates" list has that list put in a fixed order first (by each
    /// candidate with its identifiers masked): the library orders candidates partly by identifiers a run makes up, so two
    /// runs can list the same candidates in different orders.
    /// </summary>
    internal static (string Shape, string[] Ids) Shape(string request)
    {
        request = Canonical(request);
        var ids = new List<string>();
        var shape = Identifier.Replace(request, match =>
        {
            var at = ids.IndexOf(match.Value);
            if (at < 0) { ids.Add(match.Value); at = ids.Count - 1; }
            return "<id" + at + ">";
        });
        return (shape, ids.ToArray());
    }

    private static string Canonical(string request)
    {
        if (!request.Contains("candidates", StringComparison.Ordinal)) return request;
        try
        {
            if (JsonNode.Parse(request) is not JsonObject root || root["messages"] is not JsonArray messages) return request;
            var changed = false;
            foreach (var message in messages.OfType<JsonObject>())
            {
                if (message["content"] is not JsonValue value || !value.TryGetValue<string>(out var content) ||
                    !content.TrimStart().StartsWith('{') || JsonNode.Parse(content) is not JsonObject data ||
                    data["candidates"] is not JsonArray candidates || candidates.Count < 2) continue;
                var ordered = candidates.Select(node => node!.ToJsonString())
                    .OrderBy(json => Identifier.Replace(json, "<id>"), StringComparer.Ordinal).ToList();
                candidates.Clear();
                foreach (var json in ordered) candidates.Add(JsonNode.Parse(json));
                message["content"] = data.ToJsonString();
                changed = true;
            }
            return changed ? root.ToJsonString() : request;
        }
        catch (JsonException)
        {
            return request;
        }
    }

    /// <summary>The recorded reply with the recorded run's identifiers replaced by the new run's, matched by position.</summary>
    internal static string Rename(string reply, string[] recorded, string[] now)
    {
        if (recorded.Length == 0) return reply;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < recorded.Length && i < now.Length; i++) map[recorded[i]] = now[i];
        return Identifier.Replace(reply, match => map.TryGetValue(match.Value, out var renamed) ? renamed : match.Value);
    }

    /// <summary>Hits and misses by role, for the run's report.</summary>
    public object Summary => new
    {
        recorded = Recorded,
        misses = Misses.ToString().ToLowerInvariant(),
        hits = _hits.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value),
        missed = _misses.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value),
        reused = _reused.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value),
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
