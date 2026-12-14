using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Neo4j.Driver;

namespace AgentMemory.Tests.Integration.Repositories;

/// <summary>
/// R9-DETERMINISTIC-ORDER: memories written in one turn share one creation time, and the reads the memory writer and
/// recall are shown broke that tie by the memory's id, which a run makes up. Two runs given the same replies then showed
/// the model the same memories in another order, and a recorded run could not be replayed past its first turns. Ties are
/// now broken by what the memory says (its name, kind or text); the id decides only between two that say the same.
/// Each test writes the same memories under ids in the opposite order to their content, and reads the same order.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class DeterministicOrderIntegrationTests : IAsyncLifetime
{
    private static readonly DateTimeOffset At = new(2026, 12, 10, 21, 0, 0, TimeSpan.Zero);
    private readonly Neo4jIntegrationFixture _fixture;
    private readonly MemoryScope _owner = MemoryScope.For("owner-order", includeShared: false);

    public DeterministicOrderIntegrationTests(Neo4jIntegrationFixture fixture) => _fixture = fixture;

    public Task InitializeAsync() => _fixture.CleanDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private Neo4jFactRepository Facts => new(_fixture.TransactionRunner, NullLogger<Neo4jFactRepository>.Instance);
    private Neo4jPreferenceRepository Preferences => new(_fixture.TransactionRunner, NullLogger<Neo4jPreferenceRepository>.Instance);
    private Neo4jEntityRepository Entities => new(_fixture.TransactionRunner, NullLogger<Neo4jEntityRepository>.Instance);
    private Neo4jRelationshipRepository Relationships => new(_fixture.TransactionRunner, NullLogger<Neo4jRelationshipRepository>.Instance);

    private static Fact AnaFact(string id, string predicate, string obj) => new()
    {
        FactId = id, Subject = "Ana", Predicate = predicate, Object = obj, Confidence = 0.9, CreatedAtUtc = At, OwnerId = "owner-order",
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Facts_of_one_turn_that_name_a_person_come_in_the_order_of_what_they_say(bool idsReversed)
    {
        var ids = idsReversed ? new[] { "f-c", "f-b", "f-a" } : ["f-a", "f-b", "f-c"];
        await Facts.UpsertAsync(AnaFact(ids[0], "lives in", "Bilbao"));
        await Facts.UpsertAsync(AnaFact(ids[1], "likes", "jazz"));
        await Facts.UpsertAsync(AnaFact(ids[2], "works at", "Atlas"));

        var all = await Facts.FindMentioningAsync(["ana"], _owner, limit: 10);
        var two = await Facts.FindMentioningAsync(["ana"], _owner, limit: 2);

        all.Select(f => f.Predicate).Should().Equal("likes", "lives in", "works at");
        two.Select(f => f.Predicate).Should().Equal("likes", "lives in");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Preferences_of_one_turn_that_name_a_person_come_in_the_order_of_what_they_say(bool idsReversed)
    {
        var ids = idsReversed ? new[] { "p-b", "p-a" } : ["p-a", "p-b"];
        await Preferences.UpsertAsync(new Preference
        {
            PreferenceId = ids[0], Category = "social", PreferenceText = "Tapas with Ana on Fridays", Confidence = 0.9,
            CreatedAtUtc = At, OwnerId = "owner-order",
        });
        await Preferences.UpsertAsync(new Preference
        {
            PreferenceId = ids[1], Category = "social", PreferenceText = "Running with Ana on Sundays", Confidence = 0.9,
            CreatedAtUtc = At, OwnerId = "owner-order",
        });

        var one = await Preferences.FindMentioningAsync(["ana"], _owner, limit: 1);

        one.Single().PreferenceText.Should().Be("Running with Ana on Sundays");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Connections_of_one_turn_come_in_the_order_of_their_names_and_kind(bool idsReversed)
    {
        foreach (var name in new[] { "Ana", "Atlas", "Bilbao", "Carmen" })
            await Entities.UpsertAsync(new Entity
            {
                EntityId = "e-" + name, Name = name, Type = "PERSON", Confidence = 1, CreatedAtUtc = At, OwnerId = "owner-order",
            });
        // Written in both orders (and under ids in both orders), so the store's own row order cannot pass for the rule:
        // the read before this change had no last key at all and returned rows as the store walked them.
        (string Type, string Target)[] written = [("works_at", "e-Atlas"), ("lives_in", "e-Bilbao"), ("friend_of", "e-Carmen")];
        if (idsReversed) written = [.. written.Reverse()];
        var ids = idsReversed ? new[] { "r-c", "r-b", "r-a" } : ["r-a", "r-b", "r-c"];
        for (var i = 0; i < written.Length; i++)
            await Rel(ids[i], "e-Ana", written[i].Type, written[i].Target);

        var around = await Relationships.GetLiveAroundAsync(["e-Ana"], [], 10, At.AddDays(1), _owner);
        var two = await Relationships.GetLiveAroundAsync(["e-Ana"], [], 2, At.AddDays(1), _owner);

        around.Select(r => r.Relationship.RelationshipType).Should().Equal("friend_of", "lives_in", "works_at");
        two.Select(r => r.Relationship.RelationshipType).Should().Equal("friend_of", "lives_in");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task People_seen_under_one_name_come_in_the_order_of_their_names(bool idsReversed)
    {
        var ids = idsReversed ? new[] { "e-2", "e-1" } : ["e-1", "e-2"];
        foreach (var (id, name) in new[] { (ids[0], "Valentina Ríos"), (ids[1], "Valeria Soto") })
            await Entities.UpsertAsync(new Entity
            {
                EntityId = id, Name = name, Type = "PERSON", Confidence = 1, CreatedAtUtc = At, OwnerId = "owner-order",
            });
        await using (var session = _fixture.Driver.AsyncSession())
            await (await session.RunAsync("MATCH (e:Entity {owner_id: 'owner-order'}) SET e.identity_surfaces = ['Vale']")).ConsumeAsync();

        var seen = await Entities.FindLiveBySeenNameAsync("Vale", _owner, 1);

        seen.Single().Name.Should().Be("Valentina Ríos");
    }

    private Task<Relationship> Rel(string id, string source, string type, string target) =>
        Relationships.UpsertAsync(new Relationship
        {
            RelationshipId = id, SourceEntityId = source, TargetEntityId = target, RelationshipType = type,
            Confidence = 0.9, CreatedAtUtc = At, OwnerId = "owner-order",
        });
}
