using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Services;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.Services;

public sealed class OwnedConversationTests
{
    private static Message Turn(int n) => new()
    {
        MessageId = $"m{n}", SessionId = "room", ConversationId = "chat", Role = "user", Content = $"Note {n}.",
        TimestampUtc = DateTimeOffset.UnixEpoch.AddMinutes(n)
    };

    [Fact]
    public void Private_conversation_evidence_defaults_off() =>
        new IdentityResolutionOptions().UseOwnerOnlyConversationEvidence.Should().BeFalse();

    [Theory]
    [InlineData("automatic")]
    [InlineData("explicit")]
    [InlineData("cancelled")]
    [InlineData("no-reader")]
    [InlineData("no-owner")]
    [InlineData("mismatch")]
    [InlineData("unscoped")]
    [InlineData("shared")]
    [InlineData("duplicate")]
    [InlineData("over-limit")]
    [InlineData("future")]
    [InlineData("expired")]
    [InlineData("tool")]
    [InlineData("assistant")]
    [InlineData("other-session")]
    [InlineData("other-conversation")]
    [InlineData("missing")]
    [InlineData("same-time")]
    [InlineData("repeated")]
    [InlineData("reversed")]
    [InlineData("later")]
    [InlineData("mixed-targets")]
    public async Task Private_conversation_evidence_uses_only_the_matching_live_owner_page(string mode)
    {
        var reader = Substitute.For<IOwnedMessageReader>();
        var recent = Turn(3);
        var target = Turn(4);
        var stored = mode switch
        {
            "future" => target with { TimestampUtc = DateTimeOffset.MaxValue },
            "expired" => target with { InvalidatedAtUtc = target.TimestampUtc },
            "tool" => target with { ToolCallIds = ["call"] },
            "assistant" => target with { Role = "assistant" },
            "other-session" => target with { SessionId = "other" },
            "missing" => Turn(9),
            _ => target
        };
        var other = Turn(2) with { ConversationId = "elsewhere" };
        var tie = Turn(6) with { TimestampUtc = target.TimestampUtc };
        List<Message> items = [Turn(5), tie, stored, recent, other, Turn(1)];
        if (mode == "duplicate") items.Add(recent);
        if (mode == "over-limit") items.AddRange([Turn(7), Turn(8)]);
        reader.GetOwnedRecentAsync("owner", "room", 7, null, Arg.Any<CancellationToken>()).Returns(items);
        var service = new OwnedConversationReader(mode == "no-reader" ? null : reader, 1, 7, TimeProvider.System);
        var request = new ExtractionRequest
        {
            UserId = "owner", SessionId = "room", InputMode = ExtractionInputMode.ConversationTurn,
            ShareWithEveryone = mode == "shared",
            Messages = mode == "mixed-targets" ? [target, Turn(5) with { Role = "assistant" }] : [target],
            ContextMessages = mode switch
            {
                "other-conversation" => [other], "same-time" => [tie], "repeated" => [recent, recent],
                "reversed" => [recent, Turn(1)], "later" => [Turn(5)],
                "explicit" => [recent with { Metadata = new Dictionary<string, object> { ["unsafe"] = true } }],
                _ => []
            }
        };
        var scope = mode switch
        {
            "mismatch" => MemoryScope.For("other"), "unscoped" => MemoryScope.Global, _ => MemoryScope.For("owner")
        };
        var token = new CancellationToken(mode == "cancelled");
        Func<Task<ExtractionRequest>> read = () => service.ReadAsync(request, scope, mode == "no-owner" ? null : "owner", token);
        if (mode is "automatic" or "explicit")
        {
            var result = await read();
            result.Messages.Should().ContainSingle().Which.Should().BeSameAs(stored);
            result.ContextMessages.Should().ContainSingle().Which.Should().BeSameAs(recent);
        }
        else if (mode == "cancelled") await read.Should().ThrowAsync<OperationCanceledException>();
        else await read.Should().ThrowAsync<InvalidOperationException>();
        var skipped = mode is "no-reader" or "cancelled" or "mismatch" or "unscoped" or "no-owner" or "shared" or "mixed-targets";
        await reader.Received(skipped ? 0 : 1).GetOwnedRecentAsync("owner", "room", 7, null, token);
    }

    private sealed class LaggingClock(int readyOnRead) : TimeProvider
    {
        public int Reads { get; private set; }
        public override DateTimeOffset GetUtcNow()
        {
            Reads++;
            var now = Turn(4).TimestampUtc;
            return Reads >= readyOnRead ? now : now.AddMilliseconds(-2);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(int.MaxValue)]
    public async Task Private_conversation_evidence_never_assumes_a_short_clock_lead_is_safe(int readyOnRead)
    {
        var clock = new LaggingClock(readyOnRead);
        var target = Turn(4);
        var reader = Substitute.For<IOwnedMessageReader>();
        reader.GetOwnedRecentAsync("owner", "room", 7, null, Arg.Any<CancellationToken>()).Returns(new[] { target });
        var service = new OwnedConversationReader(reader, 1, 7, clock);
        var request = new ExtractionRequest
        {
            UserId = "owner", SessionId = "room", InputMode = ExtractionInputMode.ConversationTurn, Messages = [target]
        };
        Func<Task<ExtractionRequest>> read = () => service.ReadAsync(request, MemoryScope.For("owner"), "owner");
        if (readyOnRead < int.MaxValue) (await read()).Messages.Should().ContainSingle().Which.Should().BeSameAs(target);
        else await read.Should().ThrowAsync<InvalidOperationException>();
        clock.Reads.Should().Be(Math.Min(3, readyOnRead));
    }
}
