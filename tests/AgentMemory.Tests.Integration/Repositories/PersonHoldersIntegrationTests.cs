using AgentMemory.Abstractions.Options;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Neo4j.Driver;

namespace AgentMemory.Tests.Integration.Repositories;

/// <summary>
/// R9-QUESTION-RESOLVE: the read of a contested name's holders: each live person in scope with whether it is confirmed,
/// what its own facts say it is and whom an open decision pairs it with among the holders asked about; in name order,
/// another owner's never.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class PersonHoldersIntegrationTests : IAsyncLifetime
{
    private readonly Neo4jIntegrationFixture _fixture;

    public PersonHoldersIntegrationTests(Neo4jIntegrationFixture fixture) => _fixture = fixture;

    public Task InitializeAsync() => _fixture.CleanDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task The_holders_come_with_what_they_are_known_as_and_whom_they_are_paired_with()
    {
        await using (var session = _fixture.Driver.AsyncSession())
            await (await session.RunAsync("""
                CREATE (ruiz:Entity {id: 'ruiz', name: 'Ana Ruiz', type: 'PERSON', owner_id: 'o'}),
                       (gomez:Entity {id: 'gomez', name: 'Ana Gómez', type: 'PERSON', owner_id: 'o'}),
                       (x:Entity {id: 'x', name: 'Ana X', type: 'PERSON', owner_id: 'someone-else'}),
                       (:Fact {id: 'f1', owner_id: 'o', subject: 'Ana Ruiz', predicate: 'is', object: "the user's sister"})-[:ABOUT]->(ruiz),
                       (:Fact {id: 'f2', owner_id: 'o', subject: 'Ana Gómez', predicate: 'works as', object: 'a nurse'})-[:ABOUT]->(gomez),
                       (d:IdentityDecision {id: 'd1', owner_scope: 'owned:o', owner_id: 'o'})-[:RESOLVES_TO]->(gomez),
                       (d)-[:POSSIBLE_SAME_AS]->(ruiz)
                """)).ConsumeAsync();
        var facts = new Neo4jFactRepository(_fixture.TransactionRunner, NullLogger<Neo4jFactRepository>.Instance);

        var holders = await facts.GetPersonHoldersAsync(["ruiz", "gomez", "x"], MemoryScope.For("o"));

        holders.Select(h => h.Entity.EntityId).Should().Equal("gomez", "ruiz");
        holders[0].KnownAs.Should().Contain(k => k.Contains("nurse"));
        holders[1].KnownAs.Should().Contain(k => k.Contains("sister"));
        holders[0].PairedWith.Should().Equal("ruiz");
        holders[1].PairedWith.Should().Equal("gomez");
        holders.Should().OnlyContain(h => !h.Confirmed, "no facts are bound to them through a decided identity");
    }
}
