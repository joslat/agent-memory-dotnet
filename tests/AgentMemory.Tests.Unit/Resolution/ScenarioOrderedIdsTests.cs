using AgentMemory.Scenarios;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// REPLAY-TIES: a store rebuilt from a recorded run must make the same ids in the same order. Ids feed content hashes (an
/// identity connection's id hashes its source message ids), and store reads end ties on the id: with ids drawn from the wall
/// clock and a per-process number, two connections written in one script minute came back in either order on each rebuild,
/// and a replay missed its recorded requests from there on.
/// </summary>
public class ScenarioOrderedIdsTests
{
    [Fact]
    public void Two_stores_built_with_ordered_ids_make_the_same_ids_in_the_same_order()
    {
        var first = ScenarioIds.CreateOrdered();
        var second = ScenarioIds.CreateOrdered();

        var a = Enumerable.Range(0, 5).Select(_ => first.GenerateId()).ToArray();
        var b = Enumerable.Range(0, 5).Select(_ => second.GenerateId()).ToArray();

        b.Should().Equal(a);
        a.Should().BeInAscendingOrder(StringComparer.Ordinal as IComparer<string>).And.OnlyHaveUniqueItems();
        a.Should().OnlyContain(id => id.Length == 32 && id.All(char.IsAsciiHexDigitLower));
    }
}
