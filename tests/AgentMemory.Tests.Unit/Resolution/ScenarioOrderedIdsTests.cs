using AgentMemory.Scenarios;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// REPLAY-TIES: a store rebuilt from a recorded run must make the same ids in the same order. Ids feed content hashes (an
/// identity connection's id hashes its source message ids), and store reads end ties on the id: with ids drawn from the wall
/// clock and a per-process number, two connections written in one script minute came back in either order on each rebuild,
/// and a replay missed its recorded requests from there on. The stores of one run share a database, so two stores must
/// never make the same id.
/// </summary>
public class ScenarioOrderedIdsTests
{
    private static string[] Ids(AgentMemory.Abstractions.Services.IIdGenerator generator, int count) =>
        [.. Enumerable.Range(0, count).Select(_ => generator.GenerateId())];

    [Fact]
    public void Two_runs_number_their_stores_alike_and_each_store_makes_the_same_ids_in_the_same_order()
    {
        var firstRun = new ScenarioIds { Reproducible = true };
        var secondRun = new ScenarioIds { Reproducible = true };

        var a = (Main: Ids(firstRun.CreateOrdered(), 5), Other: Ids(firstRun.CreateOrdered(), 5));
        var b = (Main: Ids(secondRun.CreateOrdered(), 5), Other: Ids(secondRun.CreateOrdered(), 5));

        secondRun.RunSuffix().Should().Be(firstRun.RunSuffix());
        b.Main.Should().Equal(a.Main);
        b.Other.Should().Equal(a.Other);
        a.Main.Should().BeInAscendingOrder(StringComparer.Ordinal as IComparer<string>).And.OnlyHaveUniqueItems();
        a.Main.Concat(a.Other).Should().OnlyContain(id => id.Length == 32 && id.All(char.IsAsciiHexDigitLower));
    }

    [Fact]
    public void Two_stores_of_one_run_never_make_the_same_id()
    {
        var run = new ScenarioIds { Reproducible = true };

        var main = Ids(run.CreateOrdered(), 50);
        var other = Ids(run.CreateOrdered(), 50);

        main.Intersect(other).Should().BeEmpty("both owners' stores live in one database");
    }

    [Fact]
    public void Off_its_own_database_a_run_keeps_its_ids_and_owners_apart_from_every_other_run()
    {
        var first = new ScenarioIds();
        var second = new ScenarioIds();

        second.RunSuffix().Should().NotBe(first.RunSuffix());
        Ids(second.CreateOrdered(), 5).Intersect(Ids(first.CreateOrdered(), 5)).Should().BeEmpty();
    }
}
