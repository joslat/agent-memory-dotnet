using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Services;

namespace AgentMemory.Scenarios;

/// <summary>
/// AREAS-K-COUNTS K1: the answer judge's requests (the adjudicator calls whose data carries numbered recalled lines),
/// each with the tool's current scope, the lines as the judge read them, and its reply, written to <c>judge.jsonl</c> in
/// the run's folder, beside report.json (which holds the prompts); scripts read it and print counts only. Identity's own
/// adjudicator calls pass through unrecorded. Only with <c>--recall-line-judge</c>.
/// </summary>
internal sealed class JudgeTrace(IIdentityAdjudicator inner) : IIdentityAdjudicator
{
    private static readonly object Gate = new();

    /// <summary>The file the judge's requests go to; null: no trace.</summary>
    internal static string? Path { get; set; }

    /// <summary>The scope of the asking in progress (the variants loop sets it); empty when none.</summary>
    internal static string Scope { get; set; } = "";

    public async Task<string?> GetDecisionAsync(IdentityAdjudicationRequest request, CancellationToken cancellationToken = default)
    {
        var reply = await inner.GetDecisionAsync(request, cancellationToken).ConfigureAwait(false);
        if (Path is { } path && request.DataJson is { } data && data.Contains("\"lines\"", StringComparison.Ordinal))
        {
            try
            {
                using var doc = JsonDocument.Parse(data);
                if (doc.RootElement.TryGetProperty("lines", out var lines) && lines.ValueKind == JsonValueKind.Array)
                {
                    var texts = lines.EnumerateArray()
                        .Select(l => l.ValueKind == JsonValueKind.String ? l.GetString()
                            : l.TryGetProperty("line", out var t) ? t.GetString() : null)
                        .ToArray();
                    var row = JsonSerializer.Serialize(new { scope = Scope, n = texts.Length, lines = texts, reply });
                    lock (Gate) File.AppendAllText(path, row + "\n");
                }
            }
            catch (JsonException)
            {
                // Not a judge request after all: identity's own calls carry other data.
            }
        }
        return reply;
    }
}
