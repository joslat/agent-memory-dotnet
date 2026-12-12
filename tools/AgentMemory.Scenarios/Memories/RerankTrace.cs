using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentMemory.Abstractions.Services;

namespace AgentMemory.Scenarios;

/// <summary>
/// AREAS-P3-E2E, why: every call of the local cross-encoder, written to <c>rerank.jsonl</c> in the run's folder as hashes
/// and scores only (the question's and each passage's SHA-256, first 16 hex; no text), so a script can compare the
/// library's pool and scores with the offline arm's on the same recording. Only with <c>--rerank-model</c>.
/// </summary>
internal sealed class RerankTrace(IPassageRelevanceScorer inner) : IPassageRelevanceScorer
{
    private static readonly object Gate = new();

    /// <summary>The file the calls go to; null: no trace.</summary>
    internal static string? Path { get; set; }

    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();

    public async Task<IReadOnlyList<float>> ScoreAsync(string question, IReadOnlyList<string> passages, CancellationToken cancellationToken = default)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var scores = await inner.ScoreAsync(question, passages, cancellationToken).ConfigureAwait(false);
        if (Path is { } path)
        {
            var line = JsonSerializer.Serialize(new
            {
                q = Hash(question),
                ms = Math.Round(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds),
                p = passages.Select(Hash),
                s = scores.Select(s => Math.Round(s, 4)),
            });
            lock (Gate) File.AppendAllText(path, line + "\n");
        }
        return scores;
    }
}
