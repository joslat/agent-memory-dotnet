using AgentMemory.Abstractions.Options;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Neo4j.Driver;

namespace AgentMemory.Tests.Integration.Repositories;

/// <summary>
/// R9-JUDGE-IDENTITY: the read of who recalled facts are about also says whom identity has not yet told each one apart
/// from: an open decision that proposes one entity as possibly the same as another, read either way round, until the
/// decision is closed.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class LineIdentityRecordsIntegrationTests : IAsyncLifetime
{
    private readonly Neo4jIntegrationFixture _fixture;

    public LineIdentityRecordsIntegrationTests(Neo4jIntegrationFixture fixture) => _fixture = fixture;

    public Task InitializeAsync() => _fixture.CleanDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private Neo4jFactRepository Facts => new(_fixture.TransactionRunner, NullLogger<Neo4jFactRepository>.Instance);

    private async Task RunAsync(string cypher)
    {
        await using var session = _fixture.Driver.AsyncSession();
        await (await session.RunAsync(cypher)).ConsumeAsync();
    }

    [Fact]
    public async Task A_recalled_item_cannot_name_an_old_holder_via_a_binding_or_parallel_about_edge()
    {
        await RunAsync("""
            CREATE (person:Entity {id:'jules', name:'Jules', type:'PERSON', owner_id:'o'}),
                   (f:Fact {id:'role', owner_id:'o', subject:'Jules', predicate:'is', object:'a guide', source_message_ids:['first']}),
                   (f)-[:ABOUT]->(person),
                   (f)-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding {identity_source_ids:['first']})-[:RESOLVES_TO]->(person)
            """);
        (await Facts.GetRecalledItemEntitiesAsync(["role"], [], MemoryScope.For("o"))).Should().ContainSingle();
        await RunAsync("MATCH (f:Fact {id:'role'}) SET f.source_message_ids = ['replacement']");
        (await Facts.GetRecalledItemEntitiesAsync(["role"], [], MemoryScope.For("o"))).Should().BeEmpty();
    }

    [Fact]
    public async Task A_recalled_facts_entity_lists_the_others_an_open_decision_has_not_told_apart_from_it()
    {
        await RunAsync("""
            CREATE (ruiz:Entity {id: 'ana-ruiz', name: 'Ana Ruiz', type: 'PERSON', owner_id: 'o'}),
                   (r:Entity {id: 'ana-r', name: 'Ana R.', type: 'PERSON', owner_id: 'o'}),
                   (gomez:Entity {id: 'ana-gomez', name: 'Ana Gómez', type: 'PERSON', owner_id: 'o'}),
                   (other:Entity {id: 'ana-x', name: 'Ana X', type: 'PERSON', owner_id: 'someone-else'}),
                   (f1:Fact {id: 'f1', owner_id: 'o', subject: 'Ana Ruiz', predicate: 'works at', object: 'Atlas'})-[:ABOUT]->(ruiz),
                   (f2:Fact {id: 'f2', owner_id: 'o', subject: 'Ana R.', predicate: 'likes', object: 'jazz'})-[:ABOUT]->(r),
                   (d:IdentityDecision {id: 'd1', owner_scope: 'owned:o', owner_id: 'o'})-[:RESOLVES_TO]->(r),
                   (d)-[:POSSIBLE_SAME_AS]->(ruiz),
                   (d)-[:POSSIBLE_SAME_AS]->(other)
            """);

        var found = await Facts.GetRecalledItemEntitiesAsync(["f1", "f2"], [], MemoryScope.For("o"));

        found.Single(l => l.ItemId == "f1").UndecidedWith.Should().Equal("Ana R. (PERSON)");
        found.Single(l => l.ItemId == "f2").UndecidedWith.Should().Equal(new[] { "Ana Ruiz (PERSON)" }, "another owner's entity is never named");

        await RunAsync("MATCH (:IdentityDecision {id: 'd1'})-[p:POSSIBLE_SAME_AS]->() DELETE p");
        (await Facts.GetRecalledItemEntitiesAsync(["f1", "f2"], [], MemoryScope.For("o")))
            .Should().OnlyContain(l => l.UndecidedWith.Count == 0, "a closed decision leaves no one undecided");
    }
}
