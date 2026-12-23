using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Stubs;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Stubs;

/// <summary>DETERMINISTIC-IDS: ids that sort in the order they were made, so store ties end the same on every rebuild.</summary>
public class OrderedIdGeneratorTests
{
    private sealed class HeldClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly DateTimeOffset Start = new(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Ids_made_in_one_millisecond_sort_in_the_order_they_were_made()
    {
        var generator = new OrderedIdGenerator(new HeldClock(Start), 7);

        var ids = Enumerable.Range(0, 500).Select(_ => generator.GenerateId()).ToList();

        ids.Should().OnlyHaveUniqueItems();
        ids.Should().Equal(ids.OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public void Ids_keep_their_order_across_milliseconds_and_when_the_clock_goes_back()
    {
        var clock = new HeldClock(Start);
        var generator = new OrderedIdGenerator(clock, 7);

        var ids = new List<string> { generator.GenerateId(), generator.GenerateId() };
        clock.Now = Start.AddMilliseconds(5);
        ids.Add(generator.GenerateId());
        clock.Now = Start.AddSeconds(-30);
        ids.Add(generator.GenerateId());
        ids.Add(generator.GenerateId());
        clock.Now = Start.AddSeconds(1);
        ids.Add(generator.GenerateId());

        ids.Should().OnlyHaveUniqueItems();
        ids.Should().Equal(ids.OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public void Two_rebuilds_order_their_ids_alike_whatever_their_clocks_and_numbers()
    {
        // What a store ties on: the rank of each item's id among the others. Equal for two rebuilds of the same writes.
        static IReadOnlyList<int> Ranks(IIdGenerator generator)
        {
            var ids = Enumerable.Range(0, 40).Select(_ => generator.GenerateId()).ToList();
            var sorted = ids.OrderBy(id => id, StringComparer.Ordinal).ToList();
            return ids.Select(id => sorted.IndexOf(id)).ToList();
        }

        var first = Ranks(new OrderedIdGenerator(new HeldClock(Start), 1));
        var second = Ranks(new OrderedIdGenerator(new HeldClock(Start.AddDays(3)), 0xFFFF_FFFF));

        first.Should().Equal(second);
        first.Should().Equal(Enumerable.Range(0, 40));
    }

    [Fact]
    public void Ids_are_32_lowercase_hexadecimal_characters_that_read_as_a_guid()
    {
        var id = new OrderedIdGenerator().GenerateId();

        id.Should().HaveLength(32).And.MatchRegex("^[0-9a-f]{32}$");
        Guid.TryParseExact(id, "N", out _).Should().BeTrue();
    }

    [Fact]
    public void Two_generators_made_in_the_same_millisecond_do_not_repeat_each_other()
    {
        var clock = new HeldClock(Start);
        var a = new OrderedIdGenerator(clock, 1);
        var b = new OrderedIdGenerator(clock, 2);

        var ids = Enumerable.Range(0, 50).SelectMany(_ => new[] { a.GenerateId(), b.GenerateId() }).ToList();

        ids.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Ids_made_from_many_threads_are_unique()
    {
        var generator = new OrderedIdGenerator();

        var batches = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            Enumerable.Range(0, 2_000).Select(_ => generator.GenerateId()).ToList())));

        batches.SelectMany(b => b).Should().OnlyHaveUniqueItems().And.HaveCount(16_000);
    }
}
