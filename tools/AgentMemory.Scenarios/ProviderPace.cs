using System.Globalization;
using System.Text;

namespace AgentMemory.Scenarios;

/// <summary>
/// A machine-wide pace towards one inference provider, so that our runs never look like an attack. On 3 December 2026
/// Bitdeer's firewall throttled this machine (error 1015) after about 60,000 calls that day, and banned its Python client
/// (error 1010) after the scenario tool, which sends no retries, met the throttle with 1,000 refused calls in a minute.
/// Every call is admitted here first: at most <see cref="Limits.PerMinute"/> in any 60 seconds, <see cref="Limits.InFlight"/>
/// at once in this process, <see cref="Limits.PerHour"/> in any hour (waiting when reached) and <see cref="Limits.PerDay"/>
/// in a UTC day (refusing when reached). A 429 or 403 pauses every tool on the machine, at least as long as the provider's
/// Retry-After, 60 seconds doubling with each refusal in a row up to 10 minutes. The counts and the pause live in one folder
/// (AGENTMEMORY_PACE_DIR, by default LocalAppData\AgentMemory\provider-pace), which the Python twin
/// strategy/designs/entity/h2h/provider_pace.py reads and writes the same way: calls-YYYYMMDD.log holds one line per
/// admitted call ("unix-seconds tool"), pause-until one unix time, refusals.log one line per refusal.
/// </summary>
internal sealed class ProviderPace
{
    internal sealed record Limits(int PerMinute = 120, int PerHour = 4000, int PerDay = 40000, int InFlight = 4,
        double FirstPauseSeconds = 60, double MaxPauseSeconds = 600)
    {
        public static Limits FromEnvironment()
        {
            int I(string name, int fallback) =>
                int.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : fallback;
            var d = new Limits();
            return new(I("AGENTMEMORY_PACE_PER_MINUTE", d.PerMinute), I("AGENTMEMORY_PACE_PER_HOUR", d.PerHour),
                I("AGENTMEMORY_PACE_PER_DAY", d.PerDay), I("AGENTMEMORY_PACE_IN_FLIGHT", d.InFlight));
        }
    }

    private readonly string _folder;
    private readonly string _tool;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SemaphoreSlim _inFlight;
    private readonly object _gate = new();
    private readonly List<double> _calls = []; // unix seconds, ascending, the last 25 hours
    private double _loadedAt = double.NegativeInfinity;
    private int _refusedInARow;

    public ProviderPace(string tool, Limits? limits = null, string? folder = null,
        Func<DateTimeOffset>? now = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _tool = tool.Replace(' ', '-');
        Settings = limits ?? new Limits();
        _folder = folder ?? DefaultFolder();
        Directory.CreateDirectory(_folder);
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _delay = delay ?? ((wait, token) => Task.Delay(wait, token));
        _inFlight = new SemaphoreSlim(Settings.InFlight, Settings.InFlight);
    }

    public Limits Settings { get; }

    public static string DefaultFolder() =>
        Environment.GetEnvironmentVariable("AGENTMEMORY_PACE_DIR") is { Length: > 0 } configured ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentMemory", "provider-pace");

    /// <summary>Waits until a call may go out and counts it; dispose the result when its answer is in. Throws past the day's cap.</summary>
    public async Task<IDisposable> AdmitAsync(CancellationToken cancellationToken = default)
    {
        await _inFlight.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                var wait = TryAdmit();
                if (wait <= TimeSpan.Zero) return new Release(_inFlight);
                await _delay(wait, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            _inFlight.Release();
            throw;
        }
    }

    /// <summary>A refusal (429 or 403) pauses every tool on the machine; a success resets the doubling.</summary>
    public void Answered(int status, TimeSpan? retryAfter = null)
    {
        lock (_gate)
        {
            if (status is >= 200 and < 300) { _refusedInARow = 0; return; }
            if (status is not (429 or 403)) return;
            _refusedInARow++;
            var seconds = Math.Min(Settings.FirstPauseSeconds * Math.Pow(2, _refusedInARow - 1), Settings.MaxPauseSeconds);
            seconds = Math.Max(seconds, retryAfter?.TotalSeconds ?? 0);
            var now = Unix(_now());
            var until = Math.Max(ReadPauseUntil(), now + seconds);
            WriteShared(Path.Combine(_folder, "pause-until"), until.ToString("F3", CultureInfo.InvariantCulture), append: false);
            WriteShared(Path.Combine(_folder, "refusals.log"),
                string.Create(CultureInfo.InvariantCulture, $"{now:F3} {_tool} {status} pause {seconds:F0}s\n"), append: true);
        }
    }

    /// <summary>Zero when the call was admitted and counted; otherwise how long to wait before asking again.</summary>
    internal TimeSpan TryAdmit()
    {
        lock (_gate)
        {
            var now = Unix(_now());
            var pause = ReadPauseUntil();
            if (pause > now) return TimeSpan.FromSeconds(pause - now);
            if (now - _loadedAt > 30) Load(now);
            var midnight = Unix(new DateTimeOffset(_now().UtcDateTime.Date, TimeSpan.Zero));
            if (Count(midnight) >= Settings.PerDay)
                throw new InvalidOperationException(
                    $"The provider pace's day cap of {Settings.PerDay} calls is reached (UTC day); no request was sent.");
            var hour = Wait(now, 3600, Settings.PerHour);
            var minute = Wait(now, 60, Settings.PerMinute);
            var wait = hour > minute ? hour : minute;
            if (wait > TimeSpan.Zero) return wait;
            _calls.Add(now);
            WriteShared(CallsFile(now), string.Create(CultureInfo.InvariantCulture, $"{now:F3} {_tool}\n"), append: true);
            return TimeSpan.Zero;
        }
    }

    private TimeSpan Wait(double now, double window, int cap)
    {
        var first = LowerBound(now - window);
        var inWindow = _calls.Count - first;
        if (inWindow < cap) return TimeSpan.Zero;
        // The window frees a place once its oldest counted call leaves it; a few milliseconds over avoids a busy loop.
        return TimeSpan.FromSeconds(_calls[_calls.Count - cap] + window - now + 0.005);
    }

    private int Count(double since) => _calls.Count - LowerBound(since);

    private int LowerBound(double value)
    {
        int lo = 0, hi = _calls.Count;
        while (lo < hi) { var mid = (lo + hi) / 2; if (_calls[mid] <= value) lo = mid + 1; else hi = mid; }
        return lo;
    }

    /// <summary>Reads the last 25 hours of every tool's calls from the shared folder (other processes count too).</summary>
    private void Load(double now)
    {
        _calls.Clear();
        foreach (var day in new[] { now - 86400, now })
        {
            var path = CallsFile(day);
            if (!File.Exists(path)) continue;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                var space = line.IndexOf(' ');
                if (double.TryParse(space < 0 ? line : line[..space], NumberStyles.Float, CultureInfo.InvariantCulture, out var at)
                    && at > now - 90000 && at <= now + 5)
                    _calls.Add(at);
            }
        }
        _calls.Sort();
        _loadedAt = now;
    }

    private double ReadPauseUntil()
    {
        var path = Path.Combine(_folder, "pause-until");
        try
        {
            if (!File.Exists(path)) return 0;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return double.TryParse(reader.ReadToEnd().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var until) ? until : 0;
        }
        catch (IOException) { return 0; }
    }

    private string CallsFile(double unix) =>
        Path.Combine(_folder, $"calls-{DateTimeOffset.FromUnixTimeMilliseconds((long)(unix * 1000)).UtcDateTime:yyyyMMdd}.log");

    private static void WriteShared(string path, string text, bool append)
    {
        // Another process (the Python twin) may hold the file for a moment: share it, and retry a short while.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                var bytes = Encoding.UTF8.GetBytes(text);
                stream.Write(bytes, 0, bytes.Length);
                return;
            }
            catch (IOException) when (attempt < 20) { Thread.Sleep(25); }
        }
    }

    private static double Unix(DateTimeOffset at) => at.ToUnixTimeMilliseconds() / 1000.0;

    private sealed class Release(SemaphoreSlim gate) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) gate.Release(); }
    }
}
