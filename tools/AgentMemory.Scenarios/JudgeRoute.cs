using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentMemory.Scenarios;

/// <summary>
/// MODEL-BENCH, end-to-end step (strategy REGISTER, 23 Dec 2026). The line-level bench found recall's line judge
/// model-limited, while the fact reader is not. To measure a judge model on whole prompts, a replay may send the line
/// judge's requests alone to another Bitdeer model: AM_SCENARIO_JUDGE_MODEL names it, and AM_SCENARIO_JUDGE_REASONING
/// names its effort ("omit" sends none). A routed request is never answered from the recordings, so naming the planned
/// model itself gives a live A/A arm. With neither variable set, nothing changes.
/// EDITOR-FRESH-LIB (24 Dec 2026): the evidence editor's requests alone may go to another model the same way, named by
/// AM_SCENARIO_EDITOR_MODEL and AM_SCENARIO_EDITOR_REASONING, so a replay of a store another model wrote measures the editor
/// on the model it was developed with.
/// </summary>
internal static class JudgeRoute
{
    /// <summary>The opening of the line judge's system message (<c>NamesakeLineJudge</c>).</summary>
    internal const string JudgeOpening = "You check recalled memory lines for ONE question";

    internal static readonly string? Model = Environment.GetEnvironmentVariable("AM_SCENARIO_JUDGE_MODEL") is { Length: > 0 } m ? m : null;
    internal static readonly string? Reasoning = Environment.GetEnvironmentVariable("AM_SCENARIO_JUDGE_REASONING") is { Length: > 0 } r ? r : null;

    /// <summary>The opening of the evidence editor's system message (<c>ContestedEvidenceEditor</c>).</summary>
    internal const string EditorOpening = "You prepare the evidence";

    internal static readonly string? EditorModel = Environment.GetEnvironmentVariable("AM_SCENARIO_EDITOR_MODEL") is { Length: > 0 } em ? em : null;
    internal static readonly string? EditorReasoning = Environment.GetEnvironmentVariable("AM_SCENARIO_EDITOR_REASONING") is { Length: > 0 } er ? er : null;

    /// <summary>
    /// Routes a line-judge request to <paramref name="judgeModel"/> and an evidence-editor request to
    /// <paramref name="editorModel"/>; returns the model it was sent to, or null when the request is left untouched.
    /// </summary>
    internal static string? Route(JsonObject request, string? judgeModel, string? judgeReasoning, string? editorModel,
        string? editorReasoning)
    {
        if (Apply(request, judgeModel, judgeReasoning)) return judgeModel;
        if (string.IsNullOrEmpty(editorModel) || !Opens(request, EditorOpening)) return null;
        Set(request, editorModel, editorReasoning);
        return editorModel;
    }

    /// <summary>Routes a line-judge request to <paramref name="model"/>; true when it did. Every other request is untouched.</summary>
    internal static bool Apply(JsonObject request, string? model, string? reasoning)
    {
        if (string.IsNullOrEmpty(model) || !Opens(request, JudgeOpening)) return false;
        Set(request, model, reasoning);
        return true;
    }

    private static void Set(JsonObject request, string model, string? reasoning)
    {
        request["model"] = model;
        if (reasoning == "omit") request.Remove("reasoning_effort");
        else if (reasoning is not null) request["reasoning_effort"] = reasoning;
    }

    private static bool Opens(JsonObject request, string opening)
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
        return text?.TrimStart().StartsWith(opening, StringComparison.Ordinal) == true;
    }
}
