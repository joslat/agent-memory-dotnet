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
/// FACT-END-BIND (<see cref="IdentityResolutionOptions.BindStoredFactEnds"/>) on Neo4j: a later turn's fact naming a person
/// the owner's store already holds, with no mention of that person in the turn, ends confirmed into that person with the
/// fact bound to the decision; off, the same turn leaves the fact unbound. The dispute read returns only the owner's
/// refused records of a different or unsure person that list a given entity. No model runs.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class BoundFactEndIntegrationTests(Neo4jIntegrationFixture fixture) : IAsyncLifetime
{
    private const string Owner = "pablito";
    private const string Intruder = "intruder";
    private const string Text = "Bruno had lunch with Ana Ruiz today.";

    public async Task InitializeAsync()
    {
        await fixture.CleanDatabaseAsync();
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Schema/Migrations/ext/identity-evidence"), "*.cypher").Order(StringComparer.Ordinal))
            foreach (var statement in (await File.ReadAllTextAsync(file)).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
        await Write("""
            CREATE (c:Conversation {id:'conversation', user_id:'pablito'}),
                   (m:Message {id:'source', conversation_id:'conversation', content:$text, session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(m)
            """, new { text = Text });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private ServiceProvider Host(bool bind)
    {
        var services = new ServiceCollection(); services.AddLogging();
        services.AddSingleton<INeo4jTransactionRunner>(fixture.TransactionRunner);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new float[] { 1, 0, 0, 0 });
        services.AddSingleton(embeddings);
        services.AddAgentMemoryCore(_ => { });
        services.Configure<MemoryOptions>(options => options.WorkingMemory.Enabled = false);
        services.Configure<IdentityResolutionOptions>(options =>
        { options.Enabled = true; options.MaxAdjudicationsPerIngestion = 0; options.BindStoredFactEnds = bind; options.ApplyConversationalPolicies(); });
        services.AddNeo4jAgentMemory(options =>
        { options.Uri = "bolt://unused.test:7687"; options.Username = "unused"; options.Password = "unused"; options.Extensions.Add("identity-evidence"); });
        return services.BuildServiceProvider();
    }

    // recordsKept: what a writer that keeps unresolved-mention records sends (its listed names, here none); without, the
    // store keeps no record that could dispute a name (WIRING-AUDIT W5).
    private static async Task Ingest(IServiceProvider services, bool recordsKept = true)
    {
        var scope = MemoryScope.For(Owner, false);
        var message = new Message { MessageId = "source", ConversationId = "conversation", SessionId = "scenario", Role = "user", Content = Text,
            TimestampUtc = DateTimeOffset.Parse("2026-12-23T12:00:00Z") };
        var input = new UnifiedExtractionResult
        {
            Entities = [new ExtractedEntity { Name = "Bruno", Type = "PERSON", Confidence = 1 }],
            Facts = [new ExtractedFact { Subject = "Bruno", Predicate = "had lunch with", Object = "Ana Ruiz", Confidence = 1 }],
            ListedMentions = recordsKept ? [] : null,
        };
        var staged = await services.GetRequiredService<IExtractionStage>().ProcessUnifiedAsync([message], input, ExtractionTypes.All, scope);
        await services.GetRequiredService<IPersistenceStage>().PersistAsync(staged, Owner);
    }

    private static Task<Entity> Seed(IServiceProvider services, string id, string name, string? owner = Owner) =>
        services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
        {
            EntityId = id, Name = name, Type = "PERSON", OwnerId = owner, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch,
        });

    private Task Write(string cypher, object? parameters = null) =>
        fixture.TransactionRunner.WriteAsync(async runner => { await (await runner.RunAsync(cypher, parameters ?? new { })).ConsumeAsync(); });

    private Task<List<IRecord>> Rows(string cypher) =>
        fixture.TransactionRunner.ReadAsync(async runner => await (await runner.RunAsync(cypher, new { owner = Owner })).ToListAsync());

    /// <summary>The entities the owner's facts about Ana Ruiz are bound to, through their identity decisions.</summary>
    private async Task<List<string>> AnaBoundTo() =>
        [.. (await Rows("""
            MATCH (f:Fact {owner_id: $owner})-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding {identity_fact_role: 'Object'})-[:RESOLVES_TO]->(t:Entity)
            WHERE f.object = 'Ana Ruiz'
            RETURN DISTINCT t.id AS entity ORDER BY entity
            """)).Select(row => ValueExtensions.As<string>(row["entity"]))];

    [Fact]
    public async Task On_a_later_fact_naming_a_stored_person_is_bound_to_them_and_off_it_is_not()
    {
        using (var host = Host(bind: false))
        {
            using var scope = host.CreateScope(); var services = scope.ServiceProvider;
            await Seed(services, "ana-own", "Ana Ruiz");
            await Ingest(services);
        }
        (await AnaBoundTo()).Should().BeEmpty("off, no decision covers Ana Ruiz in this turn");

        await fixture.CleanDatabaseAsync();
        await InitializeAsync();
        using (var host = Host(bind: true))
        {
            using var scope = host.CreateScope(); var services = scope.ServiceProvider;
            await Seed(services, "ana-own", "Ana Ruiz");
            await Seed(services, "ana-theirs", "Ana Ruiz", owner: Intruder);
            await Ingest(services);
        }
        (await AnaBoundTo()).Should().Equal(["ana-own"], "the fact end names the owner's one Ana Ruiz, never the intruder's");
    }

    [Fact]
    public async Task The_dispute_read_returns_the_owner_s_refused_records_of_another_person_that_list_the_entity()
    {
        await Write("""
            CREATE (:UnresolvedMention {id:'r1', owner_id:'pablito', owner_scope:'owned:pablito', said:'Ana Ruiz', said_canonical:'ana ruiz',
                       origin:'refused', refusal_code:'gated_different', identity_candidate_ids:['ana-own', 'bea']}),
                   (:UnresolvedMention {id:'r2', owner_id:'pablito', owner_scope:'owned:pablito', said:'Ana', said_canonical:'ana',
                       origin:'refused', refusal_code:'gated_unsupported_quote', identity_candidate_ids:['ana-own']}),
                   (:UnresolvedMention {id:'r3', owner_id:'pablito', owner_scope:'owned:pablito', said:'Ana Ruiz', said_canonical:'ana ruiz',
                       origin:'scan', identity_candidate_ids:['ana-own']}),
                   (:UnresolvedMention {id:'r4', owner_id:'intruder', owner_scope:'owned:intruder', said:'Ana Ruiz', said_canonical:'ana ruiz',
                       origin:'refused', refusal_code:'gated_unsure', identity_candidate_ids:['ana-own']}),
                   (:UnresolvedMention {id:'r5', owner_id:'pablito', owner_scope:'owned:pablito', said:'Carla', said_canonical:'carla',
                       origin:'refused', refusal_code:'gated_unsure', identity_candidate_ids:['carla']})
            """);
        using var host = Host(bind: true); using var scope = host.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityDecisionRepository>();

        var records = await store.ListRefusedNameRecordsAsync(["ana-own"], Owner);

        records.Should().NotBeNull();
        var record = records!.Should().ContainSingle().Subject;
        record.Id.Should().Be("r1");
        record.Said.Should().Be("Ana Ruiz");
        record.RefusalCode.Should().Be("gated_different");
        record.CandidateIds.Should().Equal("ana-own", "bea");
        (await store.ListRefusedNameRecordsAsync([], Owner)).Should().BeEmpty();
    }

    [Fact]
    public async Task Without_kept_records_a_later_fact_end_is_not_bound()
    {
        using (var host = Host(bind: true))
        {
            using var scope = host.CreateScope(); var services = scope.ServiceProvider;
            await Seed(services, "ana-own", "Ana Ruiz");
            await Ingest(services, recordsKept: false);
        }
        (await AnaBoundTo()).Should().BeEmpty("a store that keeps no records cannot have seen the name disputed");
    }

    [Fact]
    public async Task A_merge_points_the_held_records_at_the_survivor_so_a_dispute_on_the_merged_id_still_counts()
    {
        await Write("""
            CREATE (:UnresolvedMention {id:'r1', owner_id:'pablito', owner_scope:'owned:pablito', said:'Ana Ruiz', said_canonical:'ana ruiz',
                       origin:'refused', refusal_code:'gated_different', identity_candidate_ids:['ana-old', 'bea'], identity_pointer_id:'ana-old'}),
                   (:UnresolvedMention {id:'r2', owner_id:'pablito', owner_scope:'owned:pablito', said:'Ana', said_canonical:'ana',
                       origin:'scan', identity_candidate_ids:['ana-old', 'ana-own']}),
                   (:UnresolvedMention {id:'r3', owner_id:'intruder', owner_scope:'owned:intruder', said:'Ana Ruiz', said_canonical:'ana ruiz',
                       origin:'refused', refusal_code:'gated_unsure', identity_candidate_ids:['ana-old']})
            """);
        using var host = Host(bind: true); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "ana-old", "Ana Ruiz");
        await Seed(services, "ana-own", "Ana Ruiz");
        var store = services.GetRequiredService<IIdentityDecisionRepository>();
        (await store.ListRefusedNameRecordsAsync(["ana-own"], Owner)).Should().BeEmpty("before the merge the dispute lists the other id");

        (await services.GetRequiredService<IEntityRepository>().MergeEntitiesAsync("ana-old", "ana-own", MemoryScope.For(Owner, false))).Should().BeTrue();

        var record = (await store.ListRefusedNameRecordsAsync(["ana-own"], Owner)).Should().ContainSingle().Subject;
        record.Id.Should().Be("r1");
        record.CandidateIds.Should().Equal("ana-own", "bea");
        var rows = await Rows("""
            MATCH (u:UnresolvedMention) RETURN u.id AS id, u.identity_candidate_ids AS candidates, u.identity_pointer_id AS pointer ORDER BY id
            """);
        rows.Select(row => ValueExtensions.As<List<string>>(row["candidates"])).Should().BeEquivalentTo(
            new[] { new List<string> { "ana-own", "bea" }, new List<string> { "ana-own" }, new List<string> { "ana-old" } },
            options => options.WithStrictOrdering(), "a candidate the merge folds into one already listed is listed once; another owner's record is not touched");
        rows.Select(row => ValueExtensions.As<string?>(row["pointer"])).Should().Equal(new string?[] { "ana-own", null, null });
    }

    [Fact]
    public async Task Repeated_refusals_of_one_name_are_read_once_so_the_bound_does_not_cut_another_dispute()
    {
        await Write("""
            UNWIND range(10, 89) AS n
            CREATE (:UnresolvedMention {id:'a' + toString(n), owner_id:'pablito', owner_scope:'owned:pablito', said:'Ana Ruiz', said_canonical:'ana ruiz',
                       origin:'refused', refusal_code:'gated_different', identity_candidate_ids:['ana-own']})
            """);
        await Write("""
            CREATE (:UnresolvedMention {id:'z1', owner_id:'pablito', owner_scope:'owned:pablito', said:'Carla Ruiz', said_canonical:'carla ruiz',
                       origin:'refused', refusal_code:'gated_unsure', identity_candidate_ids:['carla']})
            """);
        using var host = Host(bind: true); using var scope = host.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityDecisionRepository>();

        var records = await store.ListRefusedNameRecordsAsync(["ana-own", "carla"], Owner);

        records!.Select(record => (record.Id, record.Said)).Should().Equal(("a10", "Ana Ruiz"), ("z1", "Carla Ruiz"));
    }
}
