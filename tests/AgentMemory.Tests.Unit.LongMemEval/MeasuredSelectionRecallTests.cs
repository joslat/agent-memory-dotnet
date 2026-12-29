using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.LongMemEval;
using FluentAssertions;
using Microsoft.Extensions.AI;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.LongMemEval;

/// <summary>
/// LME-READ attempt 5 (29 Dec 2026): the adapter builds its own <see cref="RecallOptions"/> for every question, and a
/// request's options replace the configured ones, so <c>--preset evidence-selection</c> never reached recall: the reader made
/// no call and both arms returned the same items. The arm now carries the measured selection stack on its request, and an
/// arm whose reader never ran is not accepted.
/// </summary>
public sealed class MeasuredSelectionRecallTests
{
    [Fact]
    public async Task MeasuredSelection_RequestCarriesExactlyTheSelectionStack()
    {
        var plain = await CaptureAsync(new LongMemEvalAdapterOptions());
        var selected = await CaptureAsync(new LongMemEvalAdapterOptions { MeasuredSelection = true });

        selected.FactSelectionReader.Should().BeTrue();
        selected.FactSelectionRelationAnchor.Should().BeTrue();
        selected.PastConversationMessages.Should().Be(10);
        selected.Should().Be(plain.WithMeasuredSelection());
    }

    [Fact]
    public async Task FactSelectionComplete_AddsOnlyThatSwitchToTheSelectionStack()
    {
        var plain = await CaptureAsync(new LongMemEvalAdapterOptions());
        var complete = await CaptureAsync(new LongMemEvalAdapterOptions { MeasuredSelection = true, FactSelectionComplete = true });

        complete.Should().Be(plain.WithMeasuredSelection() with { FactSelectionComplete = true });
    }

    [Fact]
    public void FactSelectionComplete_NeedsTheEvidenceSelectionPreset()
    {
        var parse = () => LongMemEvalPreparedPairProgram.Parse(["--prepared-pair", "--fact-selection-complete"]);

        parse.Should().Throw<ArgumentException>().WithMessage("*evidence-selection preset*");
    }

    [Fact]
    public async Task FactSelectionFill_TurnsOnlyPicksOnlyOffInTheSelectionStack()
    {
        var plain = await CaptureAsync(new LongMemEvalAdapterOptions());
        var fill = await CaptureAsync(new LongMemEvalAdapterOptions { MeasuredSelection = true, FactSelectionFill = true });

        fill.Should().Be(plain.WithMeasuredSelection() with { FactSelectionPicksOnly = false });
    }

    [Fact]
    public void FactSelectionFill_NeedsTheEvidenceSelectionPreset()
    {
        var parse = () => LongMemEvalPreparedPairProgram.Parse(["--prepared-pair", "--fact-selection-fill"]);

        parse.Should().Throw<ArgumentException>().WithMessage("*evidence-selection preset*");
    }

    [Fact]
    public async Task WithoutMeasuredSelection_RequestIsTheHarnessOwn()
    {
        var plain = await CaptureAsync(new LongMemEvalAdapterOptions());

        plain.FactSelectionReader.Should().BeFalse();
        plain.PastConversationMessages.Should().Be(new RecallOptions().PastConversationMessages);
    }

    [Theory]
    [InlineData("EvidenceSelection", 0, 30, true)]
    [InlineData("EvidenceSelection", 12, 30, false)]
    [InlineData("Recommended", 0, 30, false)]
    [InlineData("EvidenceSelection", 0, 0, false)]
    public void SelectionReaderIssue_RefusesAnEvidenceSelectionArmWhoseReaderNeverRan(
        string preset, int readerCalls, int questions, bool refused)
    {
        var issue = LongMemEvalPreparedPairProgram.SelectionReaderIssue(Enum.Parse<LongMemEvalPreset>(preset), readerCalls, questions);

        if (refused) issue.Should().NotBeNullOrWhiteSpace();
        else issue.Should().BeNull();
    }

    private static async Task<RecallOptions> CaptureAsync(LongMemEvalAdapterOptions options)
    {
        var memory = Substitute.For<IMemoryService>();
        RecallRequest? captured = null;
        memory.AddMessagesAsync(Arg.Any<IEnumerable<Message>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<IEnumerable<Message>>().ToArray());
        memory.RecallAsync(Arg.Any<RecallRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                captured = call.Arg<RecallRequest>();
                return new RecallResult
                {
                    Context = new MemoryContext
                    {
                        SessionId = captured.SessionId,
                        AssembledAtUtc = DateTimeOffset.UnixEpoch,
                        RelevantMessages = new MemoryContextSection<Message>
                        {
                            Items =
                            [
                                new Message
                                {
                                    MessageId = "m1", SessionId = captured.SessionId, ConversationId = captured.SessionId, Role = "assistant",
                                    Content = "Alice moved to Zurich in March.", TimestampUtc = DateTimeOffset.UnixEpoch
                                }
                            ]
                        }
                    },
                    TotalItemsRetrieved = 1
                };
            });
        var chat = Substitute.For<IChatClient>();
        chat.GetResponseAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Zurich.")));

        var adapter = new AgentMemoryLongMemEvalAdapter(memory, chat, "test-run", options);
        await adapter.ResetSessionAsync();
        adapter.InjectConversationHistory([("Alice moved to Zurich in March.", "Noted.")]);
        await adapter.InvokeAsync("Where does Alice live?");

        captured.Should().NotBeNull();
        return captured!.Options;
    }
}
