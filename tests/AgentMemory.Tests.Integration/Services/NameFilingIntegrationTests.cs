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
/// AREAS-P1-FILE (<see cref="IdentityResolutionOptions.FileFactsByNameWord"/>) on Neo4j: a turn's facts are filed under the
/// decisions whose names they say, kept on the fact apart from the bindings; nothing else the turn writes changes, and the
/// option off writes no filing.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class NameFilingIntegrationTests(Neo4jIntegrationFixture fixture) : IAsyncLifetime
{
    private const string Owner = "pablito";
    private const string Text = "Bruno had lunch with Ana today.";

    public async Task InitializeAsync()
    {
        await fixture.CleanDatabaseAsync();
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Schema/Migrations/ext/identity-evidence"), "*.cypher").Order(StringComparer.Ordinal))
            foreach (var statement in (await File.ReadAllTextAsync(file)).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
        await fixture.TransactionRunner.WriteAsync(async runner => await (await runner.RunAsync("""
            CREATE (c:Conversation {id:'conversation', user_id:'pablito'}),
                   (m:Message {id:'source', conversation_id:'conversation', content:$text, session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(m)
            """, new { text = Text })).ConsumeAsync());
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private ServiceProvider Host(bool file)
    {
        var services = new ServiceCollection(); services.AddLogging();
        services.AddSingleton<INeo4jTransactionRunner>(fixture.TransactionRunner);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new float[] { 1, 0, 0, 0 });
        services.AddSingleton(embeddings);
        services.AddAgentMemoryCore(_ => { });
        services.Configure<MemoryOptions>(options => options.WorkingMemory.Enabled = false);
        services.Configure<IdentityResolutionOptions>(options =>
        {
            options.Enabled = true; options.MaxAdjudicationsPerIngestion = 0; options.FileFactsByNameWord = file;
        });
        services.AddNeo4jAgentMemory(options =>
        { options.Uri = "bolt://unused.test:7687"; options.Username = "unused"; options.Password = "unused"; options.Extensions.Add("identity-evidence"); });
        return services.BuildServiceProvider();
    }

    private static async Task Ingest(IServiceProvider services)
    {
        var scope = MemoryScope.For(Owner, false);
        var message = new Message { MessageId = "source", ConversationId = "conversation", SessionId = "scenario", Role = "user", Content = Text,
            TimestampUtc = DateTimeOffset.Parse("2026-11-09T12:00:00Z") };
        var input = new UnifiedExtractionResult
        {
            Entities = [new ExtractedEntity { Name = "Bruno", Type = "PERSON", Confidence = 1 }, new ExtractedEntity { Name = "Ana", Type = "PERSON", Confidence = 1 }],
            Facts =
            [
                new ExtractedFact { Subject = "Bruno", Predicate = "had lunch with", Object = "Ana", Confidence = 1 },
                new ExtractedFact { Subject = "user", Predicate = "heard about", Object = "the lunch of Bruno and Ana", Confidence = 1 },
            ],
        };
        var staged = await services.GetRequiredService<IExtractionStage>().ProcessUnifiedAsync([message], input, ExtractionTypes.All, scope);
        await services.GetRequiredService<IPersistenceStage>().PersistAsync(staged, Owner);
    }

    private Task<List<IRecord>> Rows(string cypher) =>
        fixture.TransactionRunner.ReadAsync(async runner => await (await runner.RunAsync(cypher, new { owner = Owner })).ToListAsync());

    private async Task<(long Decisions, long Bindings, long Entities)> Counts()
    {
        var row = (await Rows("""
            CALL () { MATCH (d:IdentityDecision {owner_id: $owner}) RETURN count(d) AS decisions }
            CALL () { MATCH (b:IdentityFactBinding {owner_id: $owner}) RETURN count(b) AS bindings }
            CALL () { MATCH (e:Entity {owner_id: $owner}) RETURN count(e) AS entities }
            RETURN decisions, bindings, entities
            """)).Single();
        return (ValueExtensions.As<long>(row["decisions"]), ValueExtensions.As<long>(row["bindings"]), ValueExtensions.As<long>(row["entities"]));
    }

    private async Task<Dictionary<string, List<string>>> Filings() =>
        (await Rows("""
            MATCH (f:Fact {owner_id: $owner})
            OPTIONAL MATCH (d:IdentityDecision {owner_id: $owner}) WHERE d.id IN coalesce(f.identity_name_filings, [])
            WITH f, d ORDER BY d.identity_observation_key
            RETURN f.object AS fact, [x IN collect(d.identity_observation_key) WHERE x IS NOT NULL] AS names
            """)).ToDictionary(r => ValueExtensions.As<string>(r["fact"]), r => ValueExtensions.As<List<string>>(r["names"]));

    [Fact]
    public async Task With_the_option_each_fact_is_filed_under_the_decisions_whose_names_it_says_and_nothing_else_changes()
    {
        await using (var off = Host(file: false)) await Ingest(off);
        var before = await Counts();
        var none = await Filings();
        await fixture.CleanDatabaseAsync();
        await InitializeAsync();

        await using (var on = Host(file: true)) await Ingest(on);

        none.Values.Should().OnlyContain(names => names.Count == 0, "the option off writes no filing");
        (await Counts()).Should().Be(before, "filings change no decision, binding or entity");
        var filed = await Filings();
        filed["Ana"].Should().HaveCount(2, "the fact says both names, each held by one decision of the turn");
        filed["the lunch of Bruno and Ana"].Should().HaveCount(2);
    }

    [Fact]
    public async Task A_filing_is_kept_once_and_only_on_the_owners_fact()
    {
        await fixture.TransactionRunner.WriteAsync(async runner => await (await runner.RunAsync("""
            CREATE (:Fact {id: 'mine', owner_id: 'pablito', subject: 'Ana', predicate: 'brought', object: 'cake'}),
                   (:Fact {id: 'theirs', owner_id: 'intruder', subject: 'Ana', predicate: 'brought', object: 'bread'})
            """)).ConsumeAsync());
        await using var services = Host(file: true);
        var store = services.GetRequiredService<IIdentityDecisionRepository>();

        var written = await store.SaveNameFilingsAsync(
            [new() { FactId = "mine", DecisionId = "d1" }, new() { FactId = "mine", DecisionId = "d1" }, new() { FactId = "theirs", DecisionId = "d1" }],
            Owner);

        written.Should().Be(1);
        var rows = await Rows("MATCH (f:Fact) RETURN f.id AS id, f.identity_name_filings AS filed ORDER BY id");
        rows.Select(r => (ValueExtensions.As<string>(r["id"]), ValueExtensions.As<List<string>?>(r["filed"]))).Should().BeEquivalentTo(
            [("mine", new List<string> { "d1" }), ("theirs", (List<string>?)null)]);
    }
}
