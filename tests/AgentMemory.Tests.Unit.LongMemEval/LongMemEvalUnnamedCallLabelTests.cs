using System.Diagnostics;
using AgentMemory.Abstractions.Diagnostics;
using AgentMemory.LongMemEval;
using FluentAssertions;
using Microsoft.Extensions.AI;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.LongMemEval;

/// <summary>
/// LME-READ attempts 3 and 4 (29 Dec 2026) each stopped at question 8 on one provider call the meter could not name. It
/// was read as "other" with no further trace, and attempt 3's was taken for the update judge without checking. These
/// tests pin the labels that make such a call findable without the text it carried, and that let the cost guards bound
/// write work they did not foresee.
/// </summary>
[Collection(LibrarySpanCollection.Name)]
public sealed class LongMemEvalUnnamedCallLabelTests
{
    private const string Secret = "You are a sensitive custom prompt about Anna's bakery";

    [Fact]
    public void AnUnnamedCallInsideAWriteSpanIsWriteWorkNamedByItsInnermostSpan()
    {
        using var spans = LongMemEvalChatCallMeter.ListenToLibrarySpans();
        using var persist = AgentMemoryDiagnostics.Source.StartActivity("memory.persist.total");
        using var resolution = AgentMemoryDiagnostics.Source.StartActivity("memory.extract.resolution");

        var purpose = LongMemEvalChatCallMeter.ClassifyPurpose(Messages(Secret), Activity.Current);

        purpose.Should().Be("write:memory.extract.resolution");
        LongMemEvalChatCallMeter.IsNamedWrite(purpose).Should().BeTrue();
    }

    [Fact]
    public void AnUnnamedCallUnderARecallSpanIsNotWriteWorkEvenInsideAWrite()
    {
        using var spans = LongMemEvalChatCallMeter.ListenToLibrarySpans();
        using var persist = AgentMemoryDiagnostics.Source.StartActivity("memory.persist.total");
        using var recall = AgentMemoryDiagnostics.Source.StartActivity("memory.recall");

        var purpose = LongMemEvalChatCallMeter.ClassifyPurpose(Messages(Secret), Activity.Current);

        purpose.Should().StartWith("other:memory.recall:sys");
        LongMemEvalChatCallMeter.IsNamedWrite(purpose).Should().BeFalse();
    }

    [Fact]
    public void AnUnnamedCallOutsideAnySpanCarriesAFingerprintAndNoText()
    {
        var purpose = LongMemEvalChatCallMeter.ClassifyPurpose(Messages(Secret), current: null);

        purpose.Should().MatchRegex("^other:no-span:sys" + Secret.Length + "-[0-9a-f]{8}$");
        purpose.Should().NotContain("Anna").And.NotContain("bakery");
        LongMemEvalChatCallMeter.ClassifyPurpose(Messages(Secret), current: null).Should().Be(purpose, "the label is stable");
        LongMemEvalChatCallMeter.ClassifyPurpose(Messages(Secret + " and more"), current: null).Should().NotBe(purpose);
    }

    [Fact]
    public void ACallWithNoSystemPromptSaysSo()
    {
        var purpose = LongMemEvalChatCallMeter.ClassifyPurpose([new ChatMessage(ChatRole.User, "hello")], current: null);

        purpose.Should().Be("other:no-span:no-system");
    }

    [Fact]
    public void ANamedPromptKeepsItsNameInsideAWriteSpan()
    {
        using var spans = LongMemEvalChatCallMeter.ListenToLibrarySpans();
        using var persist = AgentMemoryDiagnostics.Source.StartActivity("memory.persist.total");

        LongMemEvalChatCallMeter.ClassifyPurpose(
                Messages(AgentMemory.Extraction.Llm.ChatModelUpdateJudge.SystemOpening + " rest"), Activity.Current)
            .Should().Be(LongMemEvalChatCallMeter.UpdateJudgePurpose);
    }

    [Fact]
    public async Task TheMeterCountsWriteSpanCallsAsNamedWriteWorkAndKeepsEveryLabel()
    {
        var provider = Substitute.For<IChatClient>();
        provider.GetResponseAsync(Arg.Any<IEnumerable<ChatMessage>>(), Arg.Any<ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        using var meter = new LongMemEvalChatCallMeter(provider);
        using var spans = LongMemEvalChatCallMeter.ListenToLibrarySpans();

        using (AgentMemoryDiagnostics.Source.StartActivity("memory.persist.total"))
        {
            await meter.GetResponseAsync(Messages(Secret));
            await meter.GetResponseAsync(Messages(AgentMemory.Extraction.Llm.ChatModelUpdateJudge.SystemOpening));
        }
        await meter.GetResponseAsync(Messages(Secret));

        var snapshot = meter.Snapshot();
        snapshot.WriteSpanCalls.Should().Be(1);
        snapshot.UpdateJudgeCalls.Should().Be(1);
        snapshot.NamedWriteCalls.Should().Be(2);
        snapshot.OtherCalls.Should().Be(1);
        snapshot.Purposes.Should().ContainKey("write:memory.persist.total")
            .And.ContainKey(LongMemEvalChatCallMeter.UpdateJudgePurpose);
        snapshot.Purposes.Keys.Should().ContainSingle(key => key.StartsWith("other:no-span:sys", StringComparison.Ordinal));
        snapshot.Purposes.Keys.Should().NotContain(key => key.Contains("Anna", StringComparison.Ordinal));
    }

    [Fact]
    public void WriteSpanCallsAreBoundedByTheBatchesLikeTheUpdateJudge()
    {
        // The per-question guard passes named write work (judge plus write-span calls) as one bound.
        AgentMemoryLongMemEvalAdapter.IsBatchAccountingAcceptable(13, 12, 0, 0, 0, 12, 1).Should().BeTrue();
        AgentMemoryLongMemEvalAdapter.IsBatchAccountingAcceptable(25, 12, 0, 0, 0, 12, 13).Should().BeFalse();
        // An unnamed call outside write work still fails, recovery or not.
        AgentMemoryLongMemEvalAdapter.IsBatchAccountingAcceptable(13, 12, 1, 1, 0, 12, 0).Should().BeFalse();
    }

    private static ChatMessage[] Messages(string system) =>
        [new ChatMessage(ChatRole.System, system), new ChatMessage(ChatRole.User, "data")];
}

/// <summary>Tests that start library spans run one at a time: <c>Activity.Current</c> and listeners are process-wide.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LibrarySpanCollection
{
    public const string Name = "Library spans";
}
