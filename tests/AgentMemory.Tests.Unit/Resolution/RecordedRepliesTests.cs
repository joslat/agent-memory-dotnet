using System.Net;
using System.Text;
using AgentMemory.Inference;
using AgentMemory.Scenarios;
using FluentAssertions;
using Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// R9-REPLAY (wave 59): a stored run's recorded model replies are served again for byte-identical requests, so a run can
/// be repeated without paying for what was already asked. A dry replay sends nothing and reserves nothing; a live replay
/// sends only the misses.
/// </summary>
public sealed class RecordedRepliesTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "recorded-replies-" + Guid.NewGuid().ToString("N"));
    private int _sent;

    private static InferenceProviderSettings Settings => new()
    {
        Provider = InferenceProvider.Bitdeer, Endpoint = IdentityValidationClients.Endpoint, ApiKey = "fake-not-a-live-key",
        Model = IdentityValidationClients.ChatModel, EmbeddingModel = IdentityValidationClients.EmbeddingModel, EmbeddingDimensions = 1024,
    };

    private const string Reply =
        "{\"id\":\"r\",\"object\":\"chat.completion\",\"created\":0,\"model\":\"zai-org/GLM-5.3-Flash\",\"choices\":[{\"index\":0," +
        "\"message\":{\"role\":\"assistant\",\"content\":\"recorded\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":2,\"completion_tokens\":1,\"total_tokens\":3}}";

    private IdentityValidationClients Clients(string run, RecordedReplies? replay = null)
    {
        Directory.CreateDirectory(Path.Combine(_folder, run));
        return new IdentityValidationClients(Settings, Path.Combine(_folder, run, "campaign.jsonl"),
            Path.Combine(_folder, run, "inference-http.jsonl"),
            _ => new FakeHandler(_ =>
            {
                _sent++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Reply, Encoding.UTF8, "application/json") });
            }), replay: replay);
    }

    private static string Shared(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd();
    }

    private static Task<ChatResponse> Ask(IChatClient client, string text) =>
        client.GetResponseAsync([new ChatMessage(ChatRole.User, text)]);

    private string Recorded()
    {
        using (var recording = Clients("recorded")) Ask(recording.Writer, "Ana moved to Madrid.").GetAwaiter().GetResult();
        _sent.Should().Be(1, "the recording run sends its one request");
        _sent = 0;
        return Path.Combine(_folder, "recorded", "inference-http.jsonl");
    }

    [Fact]
    public async Task A_dry_replay_serves_a_recorded_reply_for_the_same_request_and_sends_nothing()
    {
        var replay = new RecordedReplies([Recorded()], ReplayMisses.Fail);
        using var clients = Clients("replayed", replay);

        var response = await Ask(clients.Writer, "Ana moved to Madrid.");

        response.Text.Should().Be("recorded");
        _sent.Should().Be(0);
        Shared(Path.Combine(_folder, "replayed", "campaign.jsonl")).Should().BeEmpty("a replayed reply reserves nothing");
        replay.Recorded.Should().Be(1);
    }

    [Fact]
    public async Task A_dry_replay_refuses_a_request_it_has_no_reply_for_and_sends_nothing()
    {
        var replay = new RecordedReplies([Recorded()], ReplayMisses.Fail);
        using var clients = Clients("replayed", replay);

        var act = () => Ask(clients.Writer, "Ana moved to Lisbon.");

        await act.Should().ThrowAsync<Exception>();
        _sent.Should().Be(0);
        Shared(Path.Combine(_folder, "replayed", "campaign.jsonl")).Should().BeEmpty();
    }

    [Fact]
    public async Task A_live_replay_sends_only_the_misses()
    {
        var replay = new RecordedReplies([Recorded()], ReplayMisses.Live);
        using var clients = Clients("replayed", replay);

        await Ask(clients.Writer, "Ana moved to Madrid.");
        await Ask(clients.Writer, "Ana moved to Lisbon.");

        _sent.Should().Be(1, "only the request the recording does not hold is sent");
    }

    [Fact]
    public void Identifiers_a_run_makes_up_are_matched_by_position_and_renamed_in_the_reply()
    {
        const string oldA = "0123456789abcdef0123456789abcdef", oldB = "fedcba9876543210fedcba9876543210";
        const string newA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", newB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        var (recordedShape, recordedIds) = RecordedReplies.Shape($"candidates: {oldA}, {oldB}; source {oldA}");
        var (shape, ids) = RecordedReplies.Shape($"candidates: {newA}, {newB}; source {newA}");

        shape.Should().Be(recordedShape);
        RecordedReplies.Rename($"same as {oldB}", recordedIds, ids).Should().Be($"same as {newB}");
    }

    [Fact]
    public void Candidates_listed_in_another_order_match_and_their_identifiers_are_renamed_by_candidate()
    {
        const string oldAna = "11111111111111111111111111111111", oldBea = "22222222222222222222222222222222";
        const string newAna = "33333333333333333333333333333333", newBea = "44444444444444444444444444444444";
        static string Request(string first, string firstName, string second, string secondName) =>
            System.Text.Json.JsonSerializer.Serialize(new
            {
                model = "m",
                messages = new object[]
                {
                    new { role = "user", content = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        candidates = new[] { new { id = first, name = firstName }, new { id = second, name = secondName } },
                    }) },
                },
            });
        var (recordedShape, recordedIds) = RecordedReplies.Shape(Request(oldAna, "Ana", oldBea, "Bea"));
        var (shape, ids) = RecordedReplies.Shape(Request(newBea, "Bea", newAna, "Ana"));

        shape.Should().Be(recordedShape);
        RecordedReplies.Rename($"same as {oldBea}", recordedIds, ids).Should().Be($"same as {newBea}");
    }

    private string TwoReplies()
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "repeats.jsonl");
        File.WriteAllLines(path,
        [
            System.Text.Json.JsonSerializer.Serialize(new { phase = "completed", status = 200, role = "r", request = "same request", response = "first" }),
            System.Text.Json.JsonSerializer.Serialize(new { phase = "completed", status = 200, role = "r", request = "same request", response = "second" }),
        ]);
        return path;
    }

    [Fact]
    public void Repeats_take_the_recorded_replies_in_order_by_default()
    {
        var replay = new RecordedReplies([TwoReplies()], ReplayMisses.Fail);

        replay.TryReply("r", "same request", out var first).Should().BeTrue();
        replay.TryReply("r", "same request", out var second).Should().BeTrue();

        (first, second).Should().Be(("first", "second"));
    }

    [Fact]
    public void Past_its_recorded_replies_a_repeat_gets_the_last_one_again_and_the_summary_counts_it_reused()
    {
        var replay = new RecordedReplies([TwoReplies()], ReplayMisses.Fail);

        replay.TryReply("r", "same request", out _).Should().BeTrue();
        replay.TryReply("r", "same request", out _).Should().BeTrue();
        replay.TryReply("r", "same request", out var third).Should().BeTrue();

        third.Should().Be("second");
        var summary = System.Text.Json.JsonSerializer.SerializeToElement(replay.Summary);
        summary.GetProperty("hits").GetProperty("r").GetInt32().Should().Be(3);
        summary.GetProperty("reused").GetProperty("r").GetInt32().Should().Be(1);
    }

    [Fact]
    public void Replies_taken_in_order_or_served_again_under_same_repeats_are_not_counted_reused()
    {
        var inOrder = new RecordedReplies([TwoReplies()], ReplayMisses.Fail);
        var same = new RecordedReplies([TwoReplies()], ReplayMisses.Fail) { SameRepeats = true };

        for (var i = 0; i < 2; i++) inOrder.TryReply("r", "same request", out _);
        for (var i = 0; i < 3; i++) same.TryReply("r", "same request", out _);

        System.Text.Json.JsonSerializer.SerializeToElement(inOrder.Summary).GetProperty("reused").EnumerateObject().Should().BeEmpty();
        System.Text.Json.JsonSerializer.SerializeToElement(same.Summary).GetProperty("reused").EnumerateObject().Should().BeEmpty();
    }

    [Fact]
    public void With_same_repeats_a_repeated_request_gets_the_reply_its_first_asking_got()
    {
        var replay = new RecordedReplies([TwoReplies()], ReplayMisses.Fail) { SameRepeats = true };

        replay.TryReply("r", "same request", out var first).Should().BeTrue();
        replay.TryReply("r", "same request", out var second).Should().BeTrue();

        (first, second).Should().Be(("first", "first"));
    }

    [Fact]
    public void With_same_repeats_a_live_reply_is_served_again_to_its_repeat_and_unset_nothing_is_kept()
    {
        var off = new RecordedReplies([TwoReplies()], ReplayMisses.Live);
        off.Answered("new request", "live");
        off.TryReply("r", "new request", out _).Should().BeFalse();

        var on = new RecordedReplies([TwoReplies()], ReplayMisses.Live) { SameRepeats = true };
        on.TryReply("r", "new request", out _).Should().BeFalse();
        on.Answered("new request", "live");
        on.TryReply("r", "new request", out var again).Should().BeTrue();

        again.Should().Be("live");
    }

    [Fact]
    public void A_hash_longer_than_32_digits_is_one_identifier()
    {
        var oldHash = new string('a', 64);
        var newHash = string.Concat(Enumerable.Repeat("0123456789abcdef", 4));
        RecordedReplies.Shape($"source {oldHash}").Shape.Should().Be(RecordedReplies.Shape($"source {newHash}").Shape);
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
