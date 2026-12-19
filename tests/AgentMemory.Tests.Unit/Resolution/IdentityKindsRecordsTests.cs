using System.Runtime.CompilerServices;
using System.Text.Json;
using AgentMemory.Scenarios;
using AgentMemory.Scenarios.PublicGold;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// R9-RECORD (strategy designs/entity/12-round9/04-record-design.md section 6): the identity kinds scorer keeps a store's
/// unresolved-mention records in a list of their own, never among the scored mentions, and counts the usable ones. On the
/// frozen whos-who-v1 conversation, with stores written here. No model, no store.
/// </summary>
public sealed class IdentityKindsRecordsTests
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

    private static object Record(string said, string? type, int statement, string origin, params string[] candidates) =>
        new { id = "u-" + said + statement, said, type, origin, refusal = (string?)null, candidates, pointer = (string?)null, text = Said(statement) };

    // Valentina Ríos (T01) is said in statements 8 ("Valentina Ríos is the designer"), 11 ("Vale finished ..."), 42 and 53;
    // the store holds her as p1 from statements 8 and 11, so p1 is her home identity.
    private static readonly object[] Decisions =
    [
        Decision("p1", "Valentina Ríos", "PERSON", 8, status: 2),
        Decision("o11", "Vale", "PERSON", 11, status: 0, confirmed: "p1"),
    ];

    private static JsonElement Store(object[]? unresolved) => JsonSerializer.SerializeToElement(unresolved is null
        ? new { identity = (object)new { decisions = Decisions }, entities = new { entities = Array.Empty<object>(), sameAs = Array.Empty<object>() } }
        : new { identity = (object)new { decisions = Decisions, unresolved }, entities = new { entities = Array.Empty<object>(), sameAs = Array.Empty<object>() } });

    private static readonly object[] Records =
    [
        Record("Valentina", "PERSON", 42, "scan", "p1", "x"),        // usable at rank 1: p1 held her in 8 and 11
        Record("Valentina Ríos", "PERSON", 8, "scan", "p1"),          // too late: nothing held her before 8 (and 8 is linked)
        Record("Vale", "PERSON", 53, "refused", "x"),                 // her home is not a candidate
        Record("Vale", "PERSON", 53, "listed", "x", "p1"),            // usable at rank 2
        Record("Zorro", null, 42, "scan", "p1"),                      // no real thing of the key
    ];

    [Fact]
    public void Records_never_move_the_score()
    {
        var without = IdentityKindsScorer.Score(Key, WhosWho, Store(null), IdentityGoldScorer.DecisionsView);
        var with = IdentityKindsScorer.Score(Key, WhosWho, Store(Records), IdentityGoldScorer.DecisionsView);

        without.Records.Should().BeNull("a store before R9-RECORD lists no records");
        with.Should().BeEquivalentTo(without, options => options.Excluding(score => score.Records));
        with.Mentions.Should().HaveCount(without.Mentions.Count, "a record is never a scored mention");
    }

    [Fact]
    public void A_record_is_usable_when_its_thing_s_home_held_it_before_and_is_a_candidate()
    {
        var records = IdentityKindsScorer.Score(Key, WhosWho, Store(Records), IdentityGoldScorer.DecisionsView).Records!;

        records.Records.Should().Be(5);
        records.Labelled.Should().Be(4, "\"Zorro\" names no thing of the key");
        records.Usable.Should().Be(2, "statement 42 at rank 1 and statement 53 at rank 2; too late and home-not-a-candidate are not");
        records.UsableAtRankOne.Should().Be(1);
        records.Covered.Should().Be(1, "statement 8 is already linked to Valentina");
        records.ByOrigin.Should().Equal(new Dictionary<string, int> { ["listed"] = 1, ["refused"] = 1, ["scan"] = 3 });
    }

    [Fact]
    public void Each_record_is_counted_by_what_binding_it_to_its_first_candidate_would_do()
    {
        var store = JsonSerializer.SerializeToElement(new
        {
            identity = new { decisions = Decisions, unresolved = Records },
            entities = new
            {
                entities = new[] { new { id = "p1", name = "Valentina Ríos" }, new { id = "x", name = "Xavier Boada" } },
                sameAs = Array.Empty<object>(),
            },
        });

        var buckets = IdentityKindsScorer.Score(Key, WhosWho, store, IdentityGoldScorer.DecisionsView).Records!.Buckets!;

        buckets.ToDictionary(b => b.Key, b => (IDictionary<string, int>)b.Value).Should().BeEquivalentTo(new Dictionary<string, IDictionary<string, int>>
        {
            ["scan|-|candidates=2|leading-words"] = new Dictionary<string, int> { ["right at rank 1"] = 1 },
            ["scan|-|candidates=1|exact"] = new Dictionary<string, int> { ["no earlier home, would bind elsewhere"] = 1 },
            ["refused|-|candidates=1|no-shared-word"] = new Dictionary<string, int> { ["home not offered"] = 1 },
            ["listed|-|candidates=2|no-shared-word"] = new Dictionary<string, int> { ["home at a lower rank"] = 1 },
            ["scan|-|candidates=1|no-shared-word"] = new Dictionary<string, int> { ["unlabelled"] = 1 },
        });
    }

    [Theory]
    [InlineData("Valentina Ríos", "Valentina Ríos", "exact")]
    [InlineData("valentina", "Valentina Ríos", "leading-words")]
    [InlineData("Ríos", "Valentina Ríos", "trailing-words")]
    [InlineData("Valentina Ríos Paz", "Valentina Ríos", "longer")]
    [InlineData("Ana Ríos", "Valentina Ríos", "shares-a-word")]
    [InlineData("my sister", "Valentina Ríos", "no-shared-word")]
    [InlineData("Vale", "", "no-candidate-name")]
    public void A_name_relation_is_a_code_never_the_words(string said, string name, string relation) =>
        IdentityKindsScorer.NameRelation(said, name).Should().Be(relation);

    [Fact]
    public void The_entities_view_reads_no_records()
    {
        var store = JsonSerializer.SerializeToElement(new
        {
            identity = (object?)null,
            entities = new { entities = Array.Empty<object>(), sameAs = Array.Empty<object>() },
        });

        IdentityKindsScorer.Score(Key, WhosWho, store, IdentityGoldScorer.EntitiesView).Records.Should().BeNull();
    }
}
