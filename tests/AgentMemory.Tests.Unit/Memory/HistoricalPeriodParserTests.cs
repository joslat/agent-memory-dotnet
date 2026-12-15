using AgentMemory.Core.Memory;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Memory;

public sealed class HistoricalPeriodParserTests
{
    private static readonly TimeSpan Offset = TimeSpan.FromMinutes(330);
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 9, 0, 0, Offset);

    [Theory]
    [InlineData("What changed in 2024?", 2024, 1, 1, 2025, 1, 1)]
    [InlineData("During 2024 what did we launch?", 2024, 1, 1, 2025, 1, 1)]
    [InlineData("What did we launch back in 2024?", 2024, 1, 1, 2025, 1, 1)]
    [InlineData("What was happening in March?", 2026, 3, 1, 2026, 4, 1)]
    [InlineData("What changed in Feb. 2024?", 2024, 2, 1, 2024, 3, 1)]
    [InlineData("What changed DURING February 2024?", 2024, 2, 1, 2024, 3, 1)]
    [InlineData("What happened last week?", 2026, 11, 23, 2026, 11, 30)]
    [InlineData("We were reviewing plans last week. What did we decide?", 2026, 11, 23, 2026, 11, 30)]
    [InlineData("What did we do last month?", 2026, 11, 1, 2026, 12, 1)]
    [InlineData("What did we ship last year?", 2025, 1, 1, 2026, 1, 1)]
    [InlineData("Who was there last summer?", 2025, 6, 1, 2025, 9, 1)]
    [InlineData("What did we learn yesterday?", 2026, 12, 3, 2026, 12, 4)]
    [InlineData("What happened on Thursday, Feb 29, 2024?", 2024, 2, 29, 2024, 3, 1)]
    [InlineData("What happened on the 29th of February 2024?", 2024, 2, 29, 2024, 3, 1)]
    [InlineData("What happened on November 30?", 2026, 11, 30, 2026, 12, 1)]
    [InlineData("What happened between November 28 and 30?", 2026, 11, 28, 2026, 12, 1)]
    [InlineData("What happened between 25 and 29 February 2024?", 2024, 2, 25, 2024, 3, 1)]
    [InlineData("What happened from Dec 28 to Jan 3, 2026?", 2025, 12, 28, 2026, 1, 4)]
    public void ACompletedPeriodUsesItsWholeCalendarWindow(
        string question,
        int startYear, int startMonth, int startDay,
        int nextYear, int nextMonth, int nextDay)
    {
        var window = HistoricalPeriodParser.Resolve(question, Now);

        AssertWindow(window, Midnight(startYear, startMonth, startDay), Midnight(nextYear, nextMonth, nextDay));
    }

    [Theory]
    [InlineData("What was happening in October?")]
    [InlineData("How were things back in October?")]
    [InlineData("What happened during October?")]
    public void PastWordingCanResolveAYearlessMonthToThePreviousYear(string question)
    {
        var now = new DateTimeOffset(2026, 4, 8, 12, 0, 0, Offset);

        var window = HistoricalPeriodParser.Resolve(question, now);

        AssertWindow(window, Midnight(2025, 10, 1), Midnight(2025, 11, 1));
    }

    [Fact]
    public void ThePreviousWeekCrossesNewYearInTheCallersOffset()
    {
        // Local time is already Monday even though UTC is still Sunday.
        var now = Midnight(2024, 1, 1).AddMinutes(30);

        var window = HistoricalPeriodParser.Resolve("What happened last week?", now);

        AssertWindow(window, Midnight(2023, 12, 25), Midnight(2024, 1, 1));
    }

    [Fact]
    public void ThePreviousMonthIncludesLeapDay()
    {
        var now = Midnight(2024, 3, 1);

        var window = HistoricalPeriodParser.Resolve("What happened last month?", now);

        AssertWindow(window, Midnight(2024, 2, 1), now);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("Tell me about March")]
    [InlineData("What was decided in 2024 units of stock?")]
    [InlineData("What was priced in 2024 euros?")]
    [InlineData("Was the agreement valued in 2024.50?")]
    [InlineData("How many were stored in 2024-2025?")]
    [InlineData("What happened in March-based companies?")]
    [InlineData("Where did things stand in March 19?")]
    [InlineData("Where did things stand in March 20240?")]
    [InlineData("Did we do anything around March?")]
    [InlineData("What happened the last week of November?")]
    [InlineData("What happened in the last week?")]
    [InlineData("What has changed since yesterday?")]
    [InlineData("What had we shipped as of yesterday?")]
    [InlineData("What did we do after last month?")]
    [InlineData("What happened outside last week?")]
    [InlineData("What did we do last year or last month?")]
    [InlineData("What did we do in March or April?")]
    [InlineData("What did we do in March, April, and May?")]
    [InlineData("What happened in March and in April?")]
    [InlineData("What changed in 2024 and 2025?")]
    [InlineData("What did we finish yesterday and today?")]
    [InlineData("What did we finish yesterday compared with two days ago?")]
    [InlineData("What changed on November 30 and December 1?")]
    [InlineData("What changed between November 25 and 30 and on December 1?")]
    [InlineData("What changed from November 25 to 30 October 2026?")]
    [InlineData("What changed yesterday on December 3?")]
    [InlineData("What happens in 2026?")]
    [InlineData("What happens in December?")]
    [InlineData("What happened in December?")]
    [InlineData("What happened on December 4?")]
    [InlineData("What happened between December 3 and 4?")]
    [InlineData("What happens on December 5?")]
    [InlineData("What happens in March 2027?")]
    [InlineData("What happens in 2027?")]
    [InlineData("What is on January 5?")]
    [InlineData("What happens next week?")]
    [InlineData("What is on today?")]
    [InlineData("What happened in launch week?")]
    [InlineData("What happened three weeks ago?")]
    [InlineData("What happened in the past 90 days?")]
    [InlineData("What happened on February 29, 2025?")]
    [InlineData("What happened on January 32, 2025?")]
    [InlineData("What happened on Friday, February 29, 2024?")]
    [InlineData("What happened on November 30, 2199?")]
    [InlineData("What happened from December 1 to November 30, 2027?")]
    [InlineData("What happened from Feb 29 to Feb 27, 2024?")]
    public void AnUnrecognizedAmbiguousOrUnfinishedPeriodLeavesRecallUnchanged(string? question)
    {
        HistoricalPeriodParser.Resolve(question, Now).Should().BeNull();
    }

    [Theory]
    [InlineData("What is planned in October?")]
    [InlineData("What did I say I would do in October?")]
    [InlineData("Where did I say I'd be in October?")]
    public void AYearlessMonthStillAheadDoesNotRollBackForFutureOrAmbiguousWording(string question)
    {
        var now = Midnight(2026, 4, 8);

        HistoricalPeriodParser.Resolve(question, now).Should().BeNull();
    }

    [Theory]
    [InlineData("What happened yesterday?")]
    [InlineData("What happened last week?")]
    [InlineData("What happened last month?")]
    [InlineData("What happened last summer?")]
    [InlineData("What happened last year?")]
    public void AnUnrepresentablePeriodAtTheBeginningOfTheCalendarDoesNotThrow(string question)
    {
        HistoricalPeriodParser.Resolve(question, DateTimeOffset.MinValue).Should().BeNull();
    }

    [Fact]
    public void ACompletedPeriodCanResolveNearTheEndOfTheCalendar()
    {
        var now = Midnight(9999, 12, 4);

        var window = HistoricalPeriodParser.Resolve("What happened last month?", now);

        AssertWindow(window, Midnight(9999, 11, 1), Midnight(9999, 12, 1));
    }

    private static DateTimeOffset Midnight(int year, int month, int day) =>
        new(year, month, day, 0, 0, 0, Offset);

    private static void AssertWindow(TemporalWindowQuery? window, DateTimeOffset first, DateTimeOffset next)
    {
        window.Should().NotBeNull();
        window!.Start.Should().Be(first);
        window.End.Should().Be(next.AddTicks(-1));
        window.Start!.Value.Offset.Should().Be(first.Offset);
        window.End!.Value.Offset.Should().Be(next.Offset);
        window.Anchor.Should().BeNull();
        window.Span.Should().Be(TemporalWindowSpan.Exact);
    }
}
