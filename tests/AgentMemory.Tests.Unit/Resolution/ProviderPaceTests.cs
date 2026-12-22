using System.Net;
using System.Text;
using AgentMemory.Inference;
using AgentMemory.Scenarios;
using FluentAssertions;
using Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// The machine-wide provider pace (4 Dec 2026, after Bitdeer throttled and then banned this machine's Python client):
/// caps a minute, an hour and a day, a cap in flight, and a pause on the first refusal that every process sees.
/// </summary>
public sealed class ProviderPaceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "provider-pace-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _clock = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    private readonly List<TimeSpan> _waits = [];

    private ProviderPace Pace(ProviderPace.Limits limits, string tool = "test") =>
        new(tool, limits, _folder, () => _clock, (wait, _) => { _waits.Add(wait); _clock += wait; return Task.CompletedTask; });

    [Fact]
    public async Task The_minute_cap_waits_until_the_oldest_call_leaves_the_window()
    {
        var pace = Pace(new(PerMinute: 3));
        for (var i = 0; i < 3; i++) { (await pace.AdmitAsync()).Dispose(); _clock += TimeSpan.FromSeconds(1); }
        _waits.Should().BeEmpty();
        (await pace.AdmitAsync()).Dispose();
        _waits.Should().ContainSingle().Which.TotalSeconds.Should().BeApproximately(57, 0.1, "the first call was 3 s ago");
    }

    [Fact]
    public async Task The_hour_cap_waits_and_the_day_cap_refuses_without_counting()
    {
        var hourly = Pace(new(PerMinute: 1000, PerHour: 2));
        (await hourly.AdmitAsync()).Dispose(); (await hourly.AdmitAsync()).Dispose();
        (await hourly.AdmitAsync()).Dispose();
        _waits.Should().ContainSingle().Which.TotalSeconds.Should().BeApproximately(3600, 0.1);

        var daily = Pace(new(PerMinute: 1000, PerHour: 1000, PerDay: 3), "second-tool");
        var refused = async () => (await daily.AdmitAsync()).Dispose();
        await refused.Should().ThrowAsync<InvalidOperationException>().WithMessage("*day cap of 3*");
        File.ReadAllLines(Path.Combine(_folder, "calls-20261204.log")).Should().HaveCount(3, "the refused call was not counted");
    }

    [Fact]
    public async Task Counts_are_shared_with_another_process_through_the_folder()
    {
        var first = Pace(new(PerMinute: 2), "first");
        (await first.AdmitAsync()).Dispose(); (await first.AdmitAsync()).Dispose();
        var second = Pace(new(PerMinute: 2), "second");
        second.TryAdmit().Should().BeGreaterThan(TimeSpan.FromSeconds(59), "the other tool's two calls count");
    }

    [Fact]
    public void A_refusal_pauses_every_tool_doubling_in_a_row_and_honouring_a_longer_retry_after()
    {
        var refused = Pace(new());
        var other = Pace(new(), "other");
        refused.Answered(429);
        other.TryAdmit().TotalSeconds.Should().BeApproximately(60, 0.01);
        refused.Answered(403);
        other.TryAdmit().TotalSeconds.Should().BeApproximately(120, 0.01, "60 s doubled, from the second refusal's time");
        refused.Answered(429, TimeSpan.FromSeconds(900));
        other.TryAdmit().TotalSeconds.Should().BeApproximately(900, 0.01, "the provider's Retry-After is longer than 240 s");
        _clock += TimeSpan.FromSeconds(901);
        refused.Answered(200);
        refused.Answered(429);
        other.TryAdmit().TotalSeconds.Should().BeApproximately(60, 0.01, "a success resets the doubling");
        File.ReadAllLines(Path.Combine(_folder, "refusals.log")).Should().HaveCount(4);
    }

    [Fact]
    public async Task At_most_the_in_flight_cap_is_out_at_once()
    {
        var pace = Pace(new(InFlight: 2));
        var a = await pace.AdmitAsync(); var b = await pace.AdmitAsync();
        var third = pace.AdmitAsync();
        await Task.Delay(50);
        third.IsCompleted.Should().BeFalse();
        a.Dispose();
        (await third.WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
        b.Dispose();
    }

    [Fact]
    public async Task The_bounded_clients_wait_out_a_refusal_before_the_next_call()
    {
        var hits = 0;
        var settings = new InferenceProviderSettings
        {
            Provider = InferenceProvider.Bitdeer, Endpoint = IdentityValidationClients.Endpoint, ApiKey = "fake-not-a-live-key",
            Model = IdentityValidationClients.ChatModel, EmbeddingModel = IdentityValidationClients.EmbeddingModel, EmbeddingDimensions = 1024,
        };
        using var clients = new IdentityValidationClients(settings, Path.Combine(_folder, "campaign.jsonl"), Path.Combine(_folder, "calls.jsonl"),
            _ => new Answering(() => ++hits == 1
                ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("error code: 1015", Encoding.UTF8, "text/plain") }
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"id\":\"t\",\"object\":\"chat.completion\",\"created\":0,\"model\":\"zai-org/GLM-5.3-Flash\",\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":\"{}\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":2,\"completion_tokens\":1,\"total_tokens\":3}}", Encoding.UTF8, "application/json"),
                }),
            pace: Pace(new()));
        var first = () => clients.Writer.GetResponseAsync([new ChatMessage(ChatRole.User, "one")]);
        await first.Should().ThrowAsync<Exception>();
        _waits.Should().BeEmpty();
        await clients.Answer.GetResponseAsync([new ChatMessage(ChatRole.User, "two")]);
        hits.Should().Be(2);
        _waits.Should().ContainSingle().Which.TotalSeconds.Should().BeApproximately(60, 0.01, "the refusal paused the next call");
    }

    private static readonly InferenceProviderSettings Bitdeer = new()
    {
        Provider = InferenceProvider.Bitdeer, Endpoint = IdentityValidationClients.Endpoint, ApiKey = "fake-not-a-live-key",
        Model = IdentityValidationClients.ChatModel, EmbeddingModel = IdentityValidationClients.EmbeddingModel, EmbeddingDimensions = 1024,
    };

    private static HttpResponseMessage Ok() => new(HttpStatusCode.OK)
    {
        Content = new StringContent("{\"id\":\"t\",\"object\":\"chat.completion\",\"created\":0,\"model\":\"zai-org/GLM-5.3-Flash\",\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":\"{}\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":2,\"completion_tokens\":1,\"total_tokens\":3}}", Encoding.UTF8, "application/json"),
    };

    [Fact]
    public async Task A_wait_for_the_pace_does_not_count_against_the_request_timeout()
    {
        // v17s read G, 22 Dec 2026: the hour cap filled, the next call waited for the pace inside the HTTP client, and the
        // client's 45 s timeout ended the whole read. The pace may wait as long as it must; only the request is timed.
        var hits = 0;
        var pace = new ProviderPace("test", new(PerMinute: 1), _folder, () => _clock,
            async (wait, token) => { _waits.Add(wait); _clock += wait; await Task.Delay(TimeSpan.FromMilliseconds(600), token); });
        using var clients = new IdentityValidationClients(Bitdeer, Path.Combine(_folder, "campaign.jsonl"), Path.Combine(_folder, "calls.jsonl"),
            _ => new Answering(() => { hits++; return Ok(); }), pace: pace, requestTimeout: TimeSpan.FromMilliseconds(250));
        await clients.Writer.GetResponseAsync([new ChatMessage(ChatRole.User, "one")]);
        await clients.Answer.GetResponseAsync([new ChatMessage(ChatRole.User, "two")]);
        hits.Should().Be(2);
        _waits.Should().ContainSingle("the second call waited for the minute cap, longer than the request timeout");
    }

    [Fact]
    public async Task A_slow_reply_still_times_out_as_an_http_timeout_and_is_recorded_as_failed()
    {
        var clients = new IdentityValidationClients(Bitdeer, Path.Combine(_folder, "campaign.jsonl"), Path.Combine(_folder, "calls.jsonl"),
            _ => new Slow(TimeSpan.FromSeconds(5)), pace: Pace(new()), requestTimeout: TimeSpan.FromMilliseconds(200));
        var ask = () => clients.Answer.GetResponseAsync([new ChatMessage(ChatRole.User, "one")]);
        var thrown = await ask.Should().ThrowAsync<OperationCanceledException>();
        thrown.Which.InnerException.Should().BeOfType<TimeoutException>("the scenario tool treats a timed-out answer as a recorded failure and goes on");
        clients.Dispose();
        File.ReadAllText(Path.Combine(_folder, "calls.jsonl")).Should().Contain("\"phase\":\"failed\"");
    }

    private sealed class Slow(TimeSpan delay) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(delay, cancellationToken);
            return Ok();
        }
    }

    private sealed class Answering(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer());
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }
}
