using System.Text.Json;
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

namespace AgentMemory.Tests.Integration.Services;

/// <summary>
/// IBP-5 on Neo4j: a confirm-only mention of a name two stored dogs share is put to the adjudicator; a quoted "same" binds
/// the fact to that dog, and anything else stores nothing.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class IdentitySharedNameFactIntegrationTests(Neo4jIntegrationFixture fixture) : IAsyncLifetime
{
    private const string Owner = "ines";
    private static readonly MemoryScope Scope = MemoryScope.For(Owner, false);
    private static readonly (string Id, string Text)[] Turns =
    [
        ("turn-1", "Our dog Bruno chews everything he finds."),
        ("turn-2", "The neighbour's dog is also called Bruno."),
        ("turn-3", "Bruno is banned from the back yard again."),
    ];
    private bool _same;

    public async Task InitializeAsync()
    {
        await fixture.CleanDatabaseAsync();
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Schema/Migrations/ext/identity-evidence"), "*.cypher").Order())
            foreach (var statement in (await File.ReadAllTextAsync(file)).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
        await fixture.TransactionRunner.WriteAsync(async runner =>
        {
            await runner.RunAsync("CREATE (:Conversation {id:'conversation', user_id:$owner})", new { owner = Owner });
            foreach (var (id, text) in Turns)
                await runner.RunAsync("MATCH (c:Conversation {id:'conversation'}) CREATE (m:Message {id:$id, conversation_id:'conversation', " +
                    "content:$text, session_id:'scenario', user_id:$owner}), (c)-[:HAS_MESSAGE]->(m)", new { id, text, owner = Owner });
        });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>"same" for the family dog (first stored from turn 1) when asked about turn 3 and told to; "uncertain" otherwise.</summary>
    private IIdentityAdjudicator Adjudicator(List<string> asked)
    {
        var model = Substitute.For<IIdentityAdjudicator>();
        model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var data = call.Arg<IdentityAdjudicationRequest>().DataJson;
            asked.Add(data);
            using var document = JsonDocument.Parse(data);
            var offered = document.RootElement.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("SourceId").GetString()).ToList();
            var family = document.RootElement.GetProperty("candidates").EnumerateArray()
                .FirstOrDefault(c => c.GetProperty("sourceIds").EnumerateArray().Any(s => s.GetString() == "turn-1"));
            if (!_same || !offered.Contains("turn-3") || family.ValueKind != JsonValueKind.Object)
                return "{\"decision\":\"uncertain\",\"candidateId\":null,\"evidence\":[]}";
            return JsonSerializer.Serialize(new { decision = "same", candidateId = family.GetProperty("id").GetString(),
                evidence = new[] { new { sourceId = "turn-3", quote = "Bruno is banned from the back yard" }, new { sourceId = "turn-1", quote = "Our dog Bruno" } } });
        });
        return model;
    }

    private ServiceProvider Host(IIdentityAdjudicator adjudicator)
    {
        var services = new ServiceCollection(); services.AddLogging();
        services.AddSingleton<INeo4jTransactionRunner>(fixture.TransactionRunner);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new float[] { 1, 0, 0, 0 });
        services.AddSingleton(embeddings);
        services.AddAgentMemoryCore(_ => { });
        services.Configure<MemoryOptions>(options =>
        {
            options.WorkingMemory.Enabled = false;
            options.Extraction.CanonicalFactSubjects = true;
            options.Extraction.LinkFactsToEntities = true;
            options.Extraction.DeduplicateWithinExtraction = true;
        });
        services.Configure<IdentityResolutionOptions>(options =>
        { options.Enabled = true; options.MaxAdjudicationsPerIngestion = 2; options.ApplyConversationalPolicies(); });
        services.AddSingleton(adjudicator);
        services.AddNeo4jAgentMemory(options =>
        { options.Uri = "bolt://unused.test:7687"; options.Username = "unused"; options.Password = "unused"; options.Extensions.Add("identity-evidence"); });
        return services.BuildServiceProvider();
    }

    private static async Task Ingest(IServiceProvider services, int turn, ExtractedEntity mention, string predicate, string value)
    {
        var (id, text) = Turns[turn - 1];
        var message = new Message { MessageId = id, ConversationId = "conversation", SessionId = "scenario", Role = "user", Content = text,
            TimestampUtc = DateTimeOffset.Parse("2026-11-09T12:00:00Z").AddHours(turn) };
        var input = new UnifiedExtractionResult
        {
            Entities = [mention],
            Facts = [new ExtractedFact { Subject = mention.Name, Predicate = predicate, Object = value, Confidence = 1 }]
        };
        var staged = await services.GetRequiredService<IExtractionStage>().ProcessUnifiedAsync([message], input, ExtractionTypes.All, Scope);
        await services.GetRequiredService<IPersistenceStage>().PersistAsync(staged, Owner);
    }

    private async Task<long> Count(string pattern) => await fixture.TransactionRunner.ReadAsync(async runner =>
    { var cursor = await runner.RunAsync("MATCH " + pattern + " RETURN count(*) AS n"); return ValueExtensions.As<long>((await cursor.SingleAsync())["n"]); });

    private async Task<string> FamilyDogAsync() => await fixture.TransactionRunner.ReadAsync(async runner =>
    {
        var cursor = await runner.RunAsync("MATCH (e:Entity {owner_id:$owner, name:'Bruno'}) RETURN e.id AS id", new { owner = Owner });
        return ValueExtensions.As<string>((await cursor.SingleAsync())["id"]);
    });

    private async Task<string> TwoDogsThenTheBannedOneAsync(IServiceProvider services)
    {
        await Ingest(services, 1, new ExtractedEntity { Name = "Bruno", Type = "PERSON", Confidence = 1 }, "chews", "everything he finds");
        var family = await FamilyDogAsync();
        await Ingest(services, 2, new ExtractedEntity { Name = "the neighbour's dog Bruno", Type = "PERSON", Confidence = 1 }, "lives", "next door");
        await Ingest(services, 3, new ExtractedEntity { Name = "Bruno", Type = "PERSON", Confidence = 1, ConfirmOnly = true }, "is banned from", "the back yard");
        return family;
    }

    [Fact]
    public async Task A_quoted_same_binds_the_fact_to_the_namesake_it_names()
    {
        _same = true;
        var asked = new List<string>();
        using var host = Host(Adjudicator(asked)); using var scope = host.CreateScope();
        var family = await TwoDogsThenTheBannedOneAsync(scope.ServiceProvider);

        (await Count($"(:Fact {{object:'the back yard'}})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity {{id:'{family}'}})"))
            .Should().Be(1, "the fact is bound to the family dog");
        (await Count("(d:IdentityDecision) WHERE d.identity_record_json CONTAINS 'writer_shared_name_fact'")).Should().Be(1);
    }

    [Fact]
    public async Task Anything_but_a_quoted_same_stores_nothing_for_the_mention()
    {
        _same = false;
        var asked = new List<string>();
        using var host = Host(Adjudicator(asked)); using var scope = host.CreateScope();
        await TwoDogsThenTheBannedOneAsync(scope.ServiceProvider);

        (await Count("(:Fact {object:'the back yard'})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)")).Should().Be(0);
        (await Count("(d:IdentityDecision) WHERE d.identity_record_json CONTAINS 'writer_shared_name_fact'")).Should().Be(0,
            "no decision, no proposal: no second live Bruno");
        asked.Should().Contain(data => data.Contains("turn-3"), "the adjudicator was asked about the banned dog");
    }
}
