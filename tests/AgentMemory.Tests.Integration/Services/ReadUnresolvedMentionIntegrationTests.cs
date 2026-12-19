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
/// READ-RECORDS (<see cref="IdentityResolutionOptions.ReadUnresolvedMentions"/>, opt-in): a name the scan finds, that fits a
/// live stored entity of the owner and that no decision of the turn covers, is read by the gated reader against its first
/// candidate. Only "same" confirms it and drops the record; "different" keeps the record and creates nothing; off, the
/// reader is never asked. The scanned names reach the extraction stage as a writer lists them; the reader is a stub.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class ReadUnresolvedMentionIntegrationTests(Neo4jIntegrationFixture fixture) : IAsyncLifetime
{
    private const string Owner = "pablito";
    private const string Text = "Bruno had lunch with Ana today.";
    private static readonly int AnaAt = Text.IndexOf("Ana", StringComparison.Ordinal);

    private readonly List<IdentityAdjudicationRequest> _asked = [];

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

    private ServiceProvider Host(bool read, string verdict, bool linkByName = false)
    {
        var services = new ServiceCollection(); services.AddLogging();
        services.AddSingleton<INeo4jTransactionRunner>(fixture.TransactionRunner);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new float[] { 1, 0, 0, 0 });
        services.AddSingleton(embeddings);
        var reader = Substitute.For<IIdentityAdjudicator>();
        reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            _asked.Add(call.ArgAt<IdentityAdjudicationRequest>(0));
            return $"{{\"verdict\":\"{verdict}\",\"why\":\"stub\"}}";
        });
        services.AddSingleton(reader);
        services.AddAgentMemoryCore(_ => { });
        services.Configure<MemoryOptions>(options => options.WorkingMemory.Enabled = false);
        services.Configure<IdentityResolutionOptions>(options =>
        {
            options.Enabled = true; options.MaxAdjudicationsPerIngestion = 2; options.ReadUnresolvedMentions = read;
            options.LinkPeopleByExactName = linkByName;
            options.ApplyConversationalPolicies();
        });
        services.AddNeo4jAgentMemory(options =>
        { options.Uri = "bolt://unused.test:7687"; options.Username = "unused"; options.Password = "unused"; options.Extensions.Add("identity-evidence"); });
        return services.BuildServiceProvider();
    }

    private static UnifiedExtractionResult Input() => new()
    {
        Entities = [new ExtractedEntity { Name = "Bruno", Type = "PERSON", Confidence = 1 }],
        Facts = [new ExtractedFact { Subject = "Bruno", Predicate = "had lunch with", Object = "Ana", Confidence = 1 }],
        ListedMentions = [new ListedMention { Said = "Ana", QuoteStart = AnaAt, QuoteEnd = AnaAt + 3, Origin = ListedMention.ScanOrigin }],
    };

    private static async Task Ingest(IServiceProvider services)
    {
        var scope = MemoryScope.For(Owner, false);
        var message = new Message { MessageId = "source", ConversationId = "conversation", SessionId = "scenario", Role = "user", Content = Text,
            TimestampUtc = DateTimeOffset.Parse("2026-11-09T12:00:00Z") };
        var staged = await services.GetRequiredService<IExtractionStage>().ProcessUnifiedAsync([message], Input(), ExtractionTypes.All, scope);
        await services.GetRequiredService<IPersistenceStage>().PersistAsync(staged, Owner);
    }

    private static Task<Entity> Seed(IServiceProvider services) =>
        services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
        {
            EntityId = "ana-own", Name = "Ana", Type = "PERSON", OwnerId = Owner, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch,
            SourceMessageIds = ["earlier"],
        });

    private Task<List<IRecord>> Rows(string cypher) =>
        fixture.TransactionRunner.ReadAsync(async runner => await (await runner.RunAsync(cypher)).ToListAsync());

    private async Task<long> Count(string pattern) =>
        ValueExtensions.As<long>((await Rows("MATCH " + pattern + " RETURN count(*) AS n")).Single()["n"]);

    private async Task<List<string?>> Confirmed() => (await Rows("MATCH (d:IdentityDecision) RETURN d.identity_record_json AS json")).Select(row =>
    {
        using var json = JsonDocument.Parse(ValueExtensions.As<string>(row["json"]));
        return json.RootElement.TryGetProperty("ConfirmedEntityId", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
    }).ToList();

    private int ReadsOfAna() => _asked.Count(request => request.SystemInstructions == IdentityIngestion.GatedReadInstructions);

    [Fact]
    public async Task The_reader_s_same_confirms_a_scanned_name_and_leaves_no_record()
    {
        using var host = Host(read: true, verdict: "same"); using var scope = host.CreateScope();
        await Seed(scope.ServiceProvider);

        await Ingest(scope.ServiceProvider);

        ReadsOfAna().Should().Be(1, "the scanned Ana is read once, against the stored Ana");
        (await Confirmed()).Should().Contain("ana-own");
        (await Count("(u:UnresolvedMention)")).Should().Be(0, "a confirmed name is no longer unresolved");
        (await Count("(e:Entity {name: 'Ana'})")).Should().Be(1, "the stored Ana is joined, never copied");
    }

    [Fact]
    public async Task The_reader_s_different_keeps_the_record_and_creates_nothing()
    {
        using var host = Host(read: true, verdict: "different"); using var scope = host.CreateScope();
        await Seed(scope.ServiceProvider);

        await Ingest(scope.ServiceProvider);

        ReadsOfAna().Should().Be(1);
        (await Confirmed()).Should().NotContain("ana-own");
        (await Count("(u:UnresolvedMention {said: 'Ana', origin: 'scan'})")).Should().Be(1);
        (await Count("(e:Entity {name: 'Ana'})")).Should().Be(1, "a refused read never makes a new Ana");
    }

    [Fact]
    public async Task A_rule_s_exact_name_join_never_confirms_a_scanned_name_the_reader_doubts()
    {
        using var host = Host(read: true, verdict: "different", linkByName: true); using var scope = host.CreateScope();
        await Seed(scope.ServiceProvider);

        await Ingest(scope.ServiceProvider);

        ReadsOfAna().Should().Be(1, "the sole exact-name holder is read like any candidate");
        (await Confirmed()).Should().NotContain("ana-own", "on a name the writer never stated, only the reader's \"same\" confirms");
        (await Count("(u:UnresolvedMention {said: 'Ana', origin: 'scan'})")).Should().Be(1);
    }

    [Fact]
    public async Task Off_the_reader_is_never_asked_about_a_record()
    {
        using var host = Host(read: false, verdict: "same"); using var scope = host.CreateScope();
        await Seed(scope.ServiceProvider);

        await Ingest(scope.ServiceProvider);

        ReadsOfAna().Should().Be(0);
        (await Confirmed()).Should().NotContain("ana-own");
        (await Count("(u:UnresolvedMention {said: 'Ana', origin: 'scan'})")).Should().Be(1);
    }
}
