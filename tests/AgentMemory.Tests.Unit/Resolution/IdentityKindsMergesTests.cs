using System.Runtime.CompilerServices;
using System.Text.Json;
using AgentMemory.Scenarios;
using AgentMemory.Scenarios.PublicGold;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// W9 (wiring audit 45): a run with the copy join lists the joins it made as <c>identity.merges</c> (copy to survivor). The
/// store merged the copy away, so the scorer reads a decision that names the copy as the survivor's, as the Python scorers do
/// (<c>a_common.py</c> survivor()). A store without the list is counted exactly as before.
/// </summary>
public sealed class IdentityKindsMergesTests
{
    private static string Folder([CallerFilePath] string? source = null) =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source!)!, "../../../tools/AgentMemory.Scenarios/scenarios/identity-kinds"));

    private static readonly Scenario WhosWho = Scenario.Load(Path.Combine(Folder(), "whos-who-v1.json"));
    private static readonly IdentityKindsGold Key = IdentityKindsGold.Load(Path.Combine(Folder(), "whos-who-v1.gold.json"));
    private static string Said(int statement) => WhosWho.Turns().Select(t => t.Text).ToList()[statement - 1];

    private static object Decision(string entity, string name, string type, int statement, int status, string? confirmed = null)
    {
        var id = "m" + statement.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new
        {
            Observation = new { EntityId = entity, Name = name, Type = type },
            Context = new { SourceMessageIds = new[] { id }, Sources = new[] { new { SourceId = id, Text = Said(statement) } } },
            Status = status,
            ConfirmedEntityId = confirmed,
        };
    }

    // Valentina Ríos (statement 8) as p1; "Vale" (statement 11) kept apart as c11: one real thing held by two identities.
    private static readonly object[] Decisions =
    [
        Decision("p1", "Valentina Ríos", "PERSON", 8, status: 2),
        Decision("c11", "Vale", "PERSON", 11, status: 2),
    ];

    private static JsonElement Store(object[]? merges, object[]? decisions = null) => JsonSerializer.SerializeToElement(merges is null
        ? new { identity = (object)new { decisions = decisions ?? Decisions }, entities = new { entities = Array.Empty<object>(), sameAs = Array.Empty<object>() } }
        : new { identity = (object)new { decisions = decisions ?? Decisions, merges }, entities = new { entities = Array.Empty<object>(), sameAs = Array.Empty<object>() } });

    [Fact]
    public void Without_a_merges_list_a_copy_is_a_split_as_before()
    {
        var score = IdentityKindsScorer.Score(Key, WhosWho, Store(null), IdentityGoldScorer.DecisionsView);

        score.Splits.Should().BeGreaterThan(0);
        score.Mentions.Select(m => m.Identity).Should().Contain("c11");
    }

    [Fact]
    public void With_merges_a_copy_counts_with_its_survivor()
    {
        var before = IdentityKindsScorer.Score(Key, WhosWho, Store(null), IdentityGoldScorer.DecisionsView);
        var after = IdentityKindsScorer.Score(Key, WhosWho, Store([new { source = "c11", target = "p1", word = "vale" }]), IdentityGoldScorer.DecisionsView);

        after.Splits.Should().BeLessThan(before.Splits);
        after.Mentions.Select(m => m.Identity).Should().NotContain("c11");
        after.Mentions.Where(m => m.Identity == "p1").Select(m => m.Statement).Should().Contain([8, 11]);
    }

    [Fact]
    public void Chains_are_followed_and_a_loop_ends()
    {
        var chained = Store([new { source = "c11", target = "x", word = "a" }, new { source = "x", target = "p1", word = "b" }]);
        var looped = Store([new { source = "c11", target = "x", word = "a" }, new { source = "x", target = "c11", word = "b" }]);

        IdentityKindsScorer.Score(Key, WhosWho, chained, IdentityGoldScorer.DecisionsView).Mentions.Select(m => m.Identity).Should().NotContain("c11");
        var act = () => IdentityKindsScorer.Score(Key, WhosWho, looped, IdentityGoldScorer.DecisionsView);
        act.Should().NotThrow();
    }

    [Fact]
    public void A_confirmed_decision_that_names_a_copy_is_read_as_the_survivor()
    {
        object[] decisions =
        [
            Decision("p1", "Valentina Ríos", "PERSON", 8, status: 2),
            Decision("o11", "Vale", "PERSON", 11, status: 0, confirmed: "c11"),
        ];

        var score = IdentityKindsScorer.Score(Key, WhosWho, Store([new { source = "c11", target = "p1", word = "vale" }], decisions),
            IdentityGoldScorer.DecisionsView);

        score.Mentions.Select(m => m.Identity).Should().NotContain(["c11", "o11"]);
    }
}
