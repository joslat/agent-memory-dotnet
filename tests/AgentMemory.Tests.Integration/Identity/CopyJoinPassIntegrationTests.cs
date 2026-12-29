using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Neo4j.Driver;

namespace AgentMemory.Tests.Integration.Identity;

/// <summary>
/// The copy-join pass on Neo4j (MERGE-CEILING): "Ana Lopez" said in one session, "Ana" in another. At a session's end the copy
/// joins the full name through the store's own merge: the copy is marked merged and retired, its name becomes an alias of the
/// survivor, its mentions move, and the survivor is embedded again. A copy said with the full name, another owner's copy and a
/// re-run change nothing.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class CopyJoinPassIntegrationTests : IAsyncLifetime
{
    private const string Owner = "pablito";
    private const string Intruder = "intruder";

    private readonly Neo4jIntegrationFixture _fixture;
    private readonly Neo4jIdentityDecisionRepository _decisions;
    private readonly Neo4jEntityRepository _entities;
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();

    public CopyJoinPassIntegrationTests(Neo4jIntegrationFixture fixture)
    {
        _fixture = fixture;
        var options = new Neo4jOptions(); options.Extensions.Add("identity-evidence");
        _decisions = new(fixture.TransactionRunner, Options.Create(options));
        _entities = new(fixture.TransactionRunner, NullLogger<Neo4jEntityRepository>.Instance);
        _embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([0.25f, 0.75f]);
    }

    public async Task InitializeAsync()
    {
        await _fixture.CleanDatabaseAsync();
        foreach (var path in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Schema/Migrations/ext/identity-evidence"), "*.cypher").Order(StringComparer.Ordinal))
            foreach (var statement in (await File.ReadAllTextAsync(path)).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                await _fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
        await Write("""
            CREATE (c:Conversation {id:'c1', user_id:'pablito', session_id:'pablito-s1'}),
                   (m1:Message {id:'m1', conversation_id:'c1', content:'Ana Lopez is my colleague.', session_id:'pablito-s1', role:'user', timestamp:datetime('2026-01-01T10:00:00Z')}), (c)-[:HAS_MESSAGE]->(m1),
                   (d:Conversation {id:'c2', user_id:'pablito', session_id:'pablito-s2'}),
                   (m2:Message {id:'m2', conversation_id:'c2', content:'Ana brought a cake.', session_id:'pablito-s2', role:'user', timestamp:datetime('2026-01-08T10:00:00Z')}), (d)-[:HAS_MESSAGE]->(m2)
            """);
        await Seed("ana-lopez", "Ana Lopez", "m1", DateTimeOffset.UnixEpoch);
        await Seed("ana", "Ana", "m2", DateTimeOffset.UnixEpoch.AddMinutes(1));
        await Write("MATCH (m:Message {id:'m2'}), (e:Entity {id:'ana'}) MERGE (m)-[:MENTIONS]->(e)");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task Seed(string id, string name, string message, DateTimeOffset at, string owner = Owner)
    {
        await _entities.UpsertAsync(new()
        { EntityId = id, OwnerId = owner, Name = name, Type = "PERSON", Confidence = 1, SourceMessageIds = [message], CreatedAtUtc = at });
        await Write("MATCH (e:Entity {id:$id}), (m:Message {id:$message}) MERGE (e)-[:EXTRACTED_FROM]->(m)", new { id, message });
    }

    private CopyJoinPass Pass() => new(
        IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true, CopyJoinPass = new() { Enabled = true } }),
        _decisions, _entities, _embeddings);

    private Task Write(string cypher, object? parameters = null) => _fixture.TransactionRunner.WriteAsync(async runner =>
    { await (await runner.RunAsync(cypher, parameters)).ConsumeAsync(); });

    private async Task<T> One<T>(string cypher, object? parameters = null) => await _fixture.TransactionRunner.ReadAsync(async runner =>
    { var cursor = await runner.RunAsync(cypher, parameters); return ValueExtensions.As<T>((await cursor.SingleAsync())[0]); });

    [Fact]
    public async Task The_one_word_copy_joins_the_full_name_and_is_retired()
    {
        var report = await Pass().RunAsync(Owner);

        report.Joined.Should().Be(1);
        report.Joins.Should().Equal(new CopyJoin("ana", "ana-lopez", "ana"));
        (await One<string>("MATCH (e:Entity {id:'ana'}) RETURN e.merged_into")).Should().Be("ana-lopez");
        (await One<bool>("MATCH (e:Entity {id:'ana'}) RETURN e.invalidated_at IS NOT NULL")).Should().BeTrue();
        (await One<long>("MATCH (:Message {id:'m2'})-[:MENTIONS]->(e:Entity {id:'ana-lopez'}) RETURN count(e)")).Should().Be(1);
        (await _entities.GetByIdAsync("ana-lopez"))!.Aliases.Should().Contain("Ana");
        (await One<List<double>>("MATCH (e:Entity {id:'ana-lopez'}) RETURN e.embedding")).Should().Equal(0.25, 0.75);
        (await _entities.GetByTypeWithoutEmbeddingAsync("PERSON", MemoryScope.For(Owner, includeShared: false)))
            .Select(e => e.EntityId).Should().Equal("ana-lopez");
    }

    [Fact]
    public async Task A_rerun_finds_nothing_more_to_join()
    {
        await Pass().RunAsync(Owner);

        var again = await Pass().RunAsync(Owner);

        again.Joined.Should().Be(0);
        again.Considered.Should().Be(0);
    }

    [Fact]
    public async Task A_copy_said_with_the_full_name_stays_apart()
    {
        await Seed("ana-2", "Ana", "m1", DateTimeOffset.UnixEpoch.AddMinutes(2));

        var report = await Pass().RunAsync(Owner);

        report.SaidTogether.Should().Be(1);
        report.Joins.Select(j => j.SourceEntityId).Should().Equal("ana");
        (await One<bool>("MATCH (e:Entity {id:'ana-2'}) RETURN e.merged_into IS NULL AND e.invalidated_at IS NULL")).Should().BeTrue();
    }

    [Fact]
    public async Task Another_owners_copy_is_never_joined_and_never_a_holder()
    {
        await Write("""
            CREATE (x:Conversation {id:'x1', user_id:'intruder', session_id:'intruder-s1'}),
                   (xm:Message {id:'x-m1', conversation_id:'x1', content:'Ana Ruiz called.', session_id:'intruder-s1', role:'user', timestamp:datetime('2026-01-02T10:00:00Z')}), (x)-[:HAS_MESSAGE]->(xm)
            """);
        await Seed("intruder-ana-ruiz", "Ana Ruiz", "x-m1", DateTimeOffset.UnixEpoch, Intruder);

        var report = await Pass().RunAsync(Owner);

        report.Joins.Should().Equal(new CopyJoin("ana", "ana-lopez", "ana"));
        (await One<bool>("MATCH (e:Entity {id:'intruder-ana-ruiz'}) RETURN e.merged_into IS NULL AND e.invalidated_at IS NULL")).Should().BeTrue();
    }
}
