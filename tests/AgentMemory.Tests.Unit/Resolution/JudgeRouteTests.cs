using System.Text.Json.Nodes;
using AgentMemory.Scenarios;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// MODEL-BENCH, end-to-end step (strategy REGISTER, 23 Dec 2026): a replay may send recall's line-judge requests alone to
/// another provider model, so a judge model that led the line-level bench is measured on whole prompts. Every other request
/// is left exactly as it was, so it still replays from the recordings.
/// </summary>
public sealed class JudgeRouteTests
{
    private static JsonObject Request(string system, string effort = "low") => JsonNode.Parse($$"""
        {"model":"zai-org/GLM-5.3-Flash","reasoning_effort":"{{effort}}","max_completion_tokens":3000,
         "messages":[{"role":"system","content":"{{system}}"},{"role":"user","content":"{}"}]}
        """)!.AsObject();

    [Fact]
    public void A_line_judge_request_goes_to_the_named_model_with_the_named_effort()
    {
        var request = Request("You check recalled memory lines for ONE question. Each line ...");

        JudgeRoute.Apply(request, "deepseek-ai/DeepSeek-V4.1-Flash-1214", "none").Should().BeTrue();

        request["model"]!.GetValue<string>().Should().Be("deepseek-ai/DeepSeek-V4.1-Flash-1214");
        request["reasoning_effort"]!.GetValue<string>().Should().Be("none");
        request["max_completion_tokens"]!.GetValue<int>().Should().Be(3000, "only the model and its effort change");
    }

    [Fact]
    public void A_judge_request_whose_system_text_comes_as_text_parts_is_routed_too()
    {
        var request = JsonNode.Parse("""
            {"model":"zai-org/GLM-5.3-Flash","messages":[{"role":"system","content":[{"type":"text","text":"You check recalled memory lines for ONE question."}]}]}
            """)!.AsObject();

        JudgeRoute.Apply(request, "Qwen/Qwen3.8-27B", null).Should().BeTrue();

        request["model"]!.GetValue<string>().Should().Be("Qwen/Qwen3.8-27B");
        request.ContainsKey("reasoning_effort").Should().BeFalse("no effort was named, so none is added");
    }

    [Fact]
    public void Omit_removes_the_effort_the_request_named()
    {
        var request = Request("You check recalled memory lines for ONE question.");

        JudgeRoute.Apply(request, "zai-org/GLM-5.3", "omit").Should().BeTrue();

        request.ContainsKey("reasoning_effort").Should().BeFalse();
    }

    [Theory]
    [InlineData("You choose memory lines for ONE question.")]
    [InlineData("You find whom ONE question refers to.")]
    [InlineData("You decide whether two mentions name the same person.")]
    public void Every_other_request_is_left_exactly_as_it_was(string system)
    {
        var request = Request(system);
        var before = request.ToJsonString();

        JudgeRoute.Apply(request, "deepseek-ai/DeepSeek-V4.1-Flash-1214", "none").Should().BeFalse();

        request.ToJsonString().Should().Be(before);
    }

    [Fact]
    public void With_no_model_named_nothing_is_routed()
    {
        var request = Request("You check recalled memory lines for ONE question.");
        var before = request.ToJsonString();

        JudgeRoute.Apply(request, null, "none").Should().BeFalse();
        JudgeRoute.Apply(request, "", "none").Should().BeFalse();

        request.ToJsonString().Should().Be(before);
    }
}
