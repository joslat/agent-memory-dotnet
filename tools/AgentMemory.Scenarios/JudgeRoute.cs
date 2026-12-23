using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentMemory.Scenarios;

/// <summary>
/// MODEL-BENCH, end-to-end step (strategy REGISTER, 23 Dec 2026). The line-level bench found recall's line judge
/// model-limited, while the fact reader is not. To measure a judge model on whole prompts, a replay may send the line
/// judge's requests alone to another Bitdeer model: AM_SCENARIO_JUDGE_MODEL names it, and AM_SCENARIO_JUDGE_REASONING
/// names its effort ("omit" sends none). A routed request is never answered from the recordings, so naming the planned
/// model itself gives a live A/A arm. With neither variable set, nothing changes.
/// </summary>
internal static class JudgeRoute
{
    /// <summary>The opening of the line judge's system message (<c>NamesakeLineJudge</c>).</summary>
    internal const string JudgeOpening = "You check recalled memory lines for ONE question";

    internal static readonly string? Model = Environment.GetEnvironmentVariable("AM_SCENARIO_JUDGE_MODEL") is { Length: > 0 } m ? m : null;
    internal static readonly string? Reasoning = Environment.GetEnvironmentVariable("AM_SCENARIO_JUDGE_REASONING") is { Length: > 0 } r ? r : null;

    /// <summary>Routes a line-judge request to <paramref name="model"/>; true when it did. Every other request is untouched.</summary>
    internal static bool Apply(JsonObject request, string? model, string? reasoning)
    {
        if (string.IsNullOrEmpty(model) || !IsJudge(request)) return false;
        request["model"] = model;
        if (reasoning == "omit") request.Remove("reasoning_effort");
        else if (reasoning is not null) request["reasoning_effort"] = reasoning;
        return true;
    }

    private static bool IsJudge(JsonObject request)
    {
        if (request["messages"] is not JsonArray { Count: > 0 } messages || messages[0] is not JsonObject first) return false;
        if (first["role"]?.GetValue<string>() != "system") return false;
        var content = first["content"];
        var text = content?.GetValueKind() switch
        {
            JsonValueKind.String => content.GetValue<string>(),
            JsonValueKind.Array => (content as JsonArray)?.FirstOrDefault() is JsonObject part && part["text"] is JsonNode t ? t.GetValue<string>() : null,
            _ => null,
        };
        return text?.TrimStart().StartsWith(JudgeOpening, StringComparison.Ordinal) == true;
    }
}
