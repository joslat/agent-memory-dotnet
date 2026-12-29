using AgentMemory.Abstractions.Services;
using AgentMemory.Extraction.Llm;
using AgentMemory.LongMemEval;
using FluentAssertions;
using Microsoft.Extensions.AI;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.LongMemEval;

/// <summary>
/// The Recommended preset's update judge is named write work, counted apart from the extraction batches.
/// </summary>
/// <remarks>
/// LME-READ attempt 3 (29 Dec 2026) died at question 8 of 30, 227 of 364 planned calls in, on "13 unified-batch calls and
/// 1 other call". Persistence asks <c>ChatModelUpdateJudge</c> to confirm the closings it proposes, and the meter had no
/// name for that call, so the cost guard read designed work as unexplained work. The judge now has its own purpose,
/// recognised from the judge's own opening sentence (never a copy of it), and both guards accept at most one judge call
/// per planned batch; an unknown purpose still fails, and judge calls never stand in for batches that did not run.
/// </remarks>
public sealed class LongMemEvalUpdateJudgeAccountingTests
{
    [Fact]
    public async Task TheUpdateJudgeIsMeteredUnderItsOwnPurpose()
    {
        using var meter = new LongMemEvalChatCallMeter(Provider());
        var request = new MemoryUpdateRequest(
            "I moved to Lisbon.", DateTimeOffset.Parse("2024-01-02T10:00:00Z"),
            [new MemoryUpdatePair("p1", "user | lives in | Lisbon", "user | lives in | Porto")]);

        using (meter.BeginScope("prepared-question-0001"))
            await meter.GetResponseAsync(ChatModelUpdateJudge.Messages(request));

        meter.SnapshotScope("prepared-question-0001").Purposes.Should().Equal(
            new Dictionary<string, long> { [LongMemEvalChatCallMeter.UpdateJudgePurpose] = 1 });
        meter.Snapshot().UpdateJudgeCalls.Should().Be(1);
    }

    [Fact]
    public void TheWholeRunGuardAcceptsJudgeCallsWithinOnePerPlannedCall()
    {
        WholeRun(calls: 681, judge: 1, splits: 0).Should().BeTrue();
    }

    [Fact]
    public void TheWholeRunGuardStillRejectsUnexplainedExcessBesideJudgeCalls()
    {
        WholeRun(calls: 682, judge: 1, splits: 0).Should().BeFalse();
    }

    [Fact]
    public void TheWholeRunGuardRejectsJudgeCallsStandingInForMissingBatches()
    {
        WholeRun(calls: 680, judge: 1, splits: 3).Should().BeFalse();
    }

    private static bool WholeRun(int calls, long judge, long splits) =>
        LongMemEvalPreparedPairProgram.IsExtractionAccountingAcceptable(
            new LongMemEvalChatCallSnapshot(calls, 0, TimeSpan.Zero)
            {
                CompletedCalls = calls,
                MaximumConcurrency = 2,
                UpdateJudgeCalls = judge
            },
            splits,
            plannedCalls: 680,
            maxConcurrency: 5);

    private static IChatClient Provider()
    {
        var provider = Substitute.For<IChatClient>();
        provider.GetResponseAsync(
                Arg.Any<IEnumerable<ChatMessage>>(),
                Arg.Any<ChatOptions?>(),
                Arg.Any<CancellationToken>())
            .Returns(new ChatResponse(new ChatMessage(ChatRole.Assistant, """{"p1": "yes"}""")));
        return provider;
    }
}
