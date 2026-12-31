using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core;
using AgentMemory.Core.Extraction;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using NSubstitute;

namespace AgentMemory.Tests.Integration.Identity;

/// <summary>
/// B-SCHEMA-1, the off-is-identical test (design 53, section 3.5): one fixed conversation is ingested by a scripted writer with
/// identity on and every proof-schema switch off. The store's whole export, every node, edge and property, holds none of the new
/// labels, edge types or decision properties, and a second run of the same conversation exports the same thing. There is no switch
/// yet, so "off" is the current options. A later unit that adds a switch calls
/// <see cref="IdentityTargetSchema.AssertNoTargetSchemaAsync"/> after its own off run.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class IdentityOffSchemaIntegrationTests(Neo4jIntegrationFixture fixture) : IAsyncLifetime
{
    private const string Owner = "pablito";
    private static readonly string[] Turns =
    [
        "Bruno had lunch with Ana today.",
        "Bruno lives in Madrid and Ana Ruiz works at the bakery.",
        "Bruno moved to Lisbon last week.",
    ];

    public async Task InitializeAsync()
    {
        await fixture.CleanDatabaseAsync();
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Schema/Migrations/ext/identity-evidence"), "*.cypher").Order(StringComparer.Ordinal))
            foreach (var statement in (await File.ReadAllTextAsync(file)).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private ServiceProvider Host()
    {
        var services = new ServiceCollection(); services.AddLogging();
        services.AddSingleton<INeo4jTransactionRunner>(fixture.TransactionRunner);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new float[] { 1, 0, 0, 0 });
        services.AddSingleton(embeddings);
        services.AddAgentMemoryCore(_ => { });
        services.Configure<MemoryOptions>(options => options.WorkingMemory.Enabled = false);
        services.Configure<IdentityResolutionOptions>(options => { options.Enabled = true; options.MaxAdjudicationsPerIngestion = 0; });
        services.AddNeo4jAgentMemory(options =>
        { options.Uri = "bolt://unused.test:7687"; options.Username = "unused"; options.Password = "unused"; options.Extensions.Add("identity-evidence"); });
        return services.BuildServiceProvider();
    }

    private Task Write(string cypher, object? parameters = null) =>
        fixture.TransactionRunner.WriteAsync(async runner => { await (await runner.RunAsync(cypher, parameters ?? new { })).ConsumeAsync(); });

    /// <summary>The scripted writer: the conversation's facts are given, never extracted, so a run is the same every time.</summary>
    private async Task IngestConversationAsync()
    {
        await Write("CREATE (c:Conversation {id:'conversation', user_id:$owner})", new { owner = Owner });
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
        { EntityId = "ana-own", Name = "Ana Ruiz", Type = "PERSON", OwnerId = Owner, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
        var facts = new (string Subject, string Predicate, string Object)[][]
        {
            [("Bruno", "had lunch with", "Ana")],
            [("Bruno", "lives in", "Madrid"), ("Ana Ruiz", "works at", "the bakery")],
            [("Bruno", "lives in", "Lisbon")],
        };
        for (var i = 0; i < Turns.Length; i++)
        {
            var id = "message-" + i;
            await Write("MATCH (c:Conversation {id:'conversation'}) CREATE (c)-[:HAS_MESSAGE]->(:Message {id:$id, conversation_id:'conversation', content:$text, session_id:'scenario'})",
                new { id, text = Turns[i] });
            var message = new Message
            {
                MessageId = id, ConversationId = "conversation", SessionId = "scenario", Role = "user", Content = Turns[i],
                TimestampUtc = DateTimeOffset.Parse("2026-11-09T12:00:00Z").AddMinutes(i),
            };
            var input = new UnifiedExtractionResult
            {
                Entities = [new ExtractedEntity { Name = "Bruno", Type = "PERSON", Confidence = 1 }],
                Facts = [.. facts[i].Select(f => new ExtractedFact { Subject = f.Subject, Predicate = f.Predicate, Object = f.Object, Confidence = 1 })],
            };
            var staged = await services.GetRequiredService<IExtractionStage>().ProcessUnifiedAsync([message], input, ExtractionTypes.All, MemoryScope.For(Owner, false));
            await services.GetRequiredService<IPersistenceStage>().PersistAsync(staged, Owner);
        }
    }

    [Fact]
    public async Task A_store_written_with_every_switch_off_holds_none_of_the_target_schema()
    {
        await IngestConversationAsync();

        var export = await IdentityTargetSchema.ExportAsync(fixture.TransactionRunner);
        // The run did write identity: the check is not passing on an empty store.
        export.Should().Contain(line => line.StartsWith("N IdentityDecision ", StringComparison.Ordinal));
        export.Should().Contain(line => line.StartsWith("N IdentityDecisionRevision ", StringComparison.Ordinal));
        export.Should().Contain(line => line.StartsWith("N Fact ", StringComparison.Ordinal));
        await IdentityTargetSchema.AssertNoTargetSchemaAsync(fixture.TransactionRunner);
    }

    [Fact]
    public async Task The_helper_sees_a_store_that_does_hold_the_target_schema()
    {
        await IngestConversationAsync();
        await Write("MATCH (d:IdentityDecision) WITH d LIMIT 1 SET d.proof_class = 'proved'");

        await FluentActions.Awaiting(() => IdentityTargetSchema.AssertNoTargetSchemaAsync(fixture.TransactionRunner)).Should().ThrowAsync<Exception>();
        await Write("MATCH (d:IdentityDecision) REMOVE d.proof_class");
        await Write("CREATE (:IdentityMention {id: 'planted', owner_scope: 'owned:pablito'})");
        await FluentActions.Awaiting(() => IdentityTargetSchema.AssertNoTargetSchemaAsync(fixture.TransactionRunner)).Should().ThrowAsync<Exception>();
    }

    [Fact]
    public async Task Running_the_same_conversation_twice_exports_the_same_shape()
    {
        await IngestConversationAsync();
        var first = await Shape();
        await fixture.CleanDatabaseAsync();
        await InitializeAsync();
        await IngestConversationAsync();

        (await Shape()).Should().Equal(first, "ids and times differ between runs; labels, edge types, property names and counts do not");
        await IdentityTargetSchema.AssertNoTargetSchemaAsync(fixture.TransactionRunner);
    }

    /// <summary>What a store is made of, apart from the ids and times that differ between runs: label sets and property names, and edge types.</summary>
    private async Task<IReadOnlyList<string>> Shape() =>
        await fixture.TransactionRunner.ReadAsync(async runner =>
        {
            var shape = new List<string>();
            foreach (var row in await (await runner.RunAsync("MATCH (n) RETURN labels(n) AS l, keys(n) AS k")).ToListAsync().ConfigureAwait(false))
                shape.Add("N " + string.Join(":", ValueExtensions.As<List<string>>(row["l"]).Order(StringComparer.Ordinal)) + " " +
                          string.Join(",", ValueExtensions.As<List<string>>(row["k"]).Order(StringComparer.Ordinal)));
            foreach (var row in await (await runner.RunAsync("MATCH (a)-[r]->(b) RETURN type(r) AS t, labels(a)[0] AS a, labels(b)[0] AS b, keys(r) AS k")).ToListAsync().ConfigureAwait(false))
                shape.Add("E " + row["t"] + " " + row["a"] + "->" + row["b"] + " " + string.Join(",", ValueExtensions.As<List<string>>(row["k"]).Order(StringComparer.Ordinal)));
            shape.Sort(StringComparer.Ordinal);
            return (IReadOnlyList<string>)shape;
        });
}
