using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core;
using AgentMemory.Core.Extraction;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Schema.Extensions;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using NSubstitute;

namespace AgentMemory.Tests.Integration.Services;

/// <summary>
/// R9-RECORD option 1 (<c>LlmExtractionOptions.MemoryWriterUnresolvedMentions</c>) on Neo4j: migration 0006, the record a
/// turn writes and its retry, owner isolation, export and import, erase and message delete, and the fitting read's tiers
/// and order (strategy designs/entity/12-round9/04-record-design.md sections 3, 5 and 8). The listed names reach the
/// extraction stage as a writer gives them (<see cref="UnifiedExtractionResult.ListedMentions"/>); no model runs.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class UnresolvedMentionIntegrationTests(Neo4jIntegrationFixture fixture) : IAsyncLifetime
{
    private const string Owner = "pablito";
    private const string Intruder = "intruder";
    private const string Text = "Bruno had lunch with Ana today.";
    private static readonly int AnaAt = Text.IndexOf("Ana", StringComparison.Ordinal);

    public async Task InitializeAsync()
    {
        await fixture.CleanDatabaseAsync();
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Schema/Migrations/ext/identity-evidence"), "*.cypher").Order(StringComparer.Ordinal))
            foreach (var statement in (await File.ReadAllTextAsync(file)).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
        await Write("""
            CREATE (c:Conversation {id:'conversation', user_id:'pablito'}),
                   (m:Message {id:'source', conversation_id:'conversation', content:$text, session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(m),
                   (i:Conversation {id:'intruder-conversation', user_id:'intruder'}),
                   (n:Message {id:'intruder-source', conversation_id:'intruder-conversation', content:$text, session_id:'intruder-scenario'}), (i)-[:HAS_MESSAGE]->(n)
            """, new { text = Text });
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

    private static ListedMention Ana(string? pointer = null) => new()
    {
        Said = "Ana", QuoteStart = AnaAt, QuoteEnd = AnaAt + 3, EntityId = pointer,
        Origin = pointer is null ? ListedMention.ScanOrigin : ListedMention.ListedOrigin,
    };

    private static UnifiedExtractionResult Input(bool bruno = false, params ListedMention[] listed) => new()
    {
        Entities = bruno ? [new ExtractedEntity { Name = "Bruno", Type = "PERSON", Confidence = 1 }] : [],
        Facts = [new ExtractedFact { Subject = bruno ? "Bruno" : "user", Predicate = "had lunch with", Object = "Ana", Confidence = 1 }],
        ListedMentions = listed.Length == 0 ? null : listed,
    };

    private static async Task<PersistenceResult> Ingest(IServiceProvider services, UnifiedExtractionResult input, string owner = Owner,
        string messageId = "source")
    {
        var scope = MemoryScope.For(owner, false);
        var message = new Message { MessageId = messageId, ConversationId = "conversation", SessionId = "scenario", Role = "user", Content = Text,
            TimestampUtc = DateTimeOffset.Parse("2026-11-09T12:00:00Z") };
        var staged = await services.GetRequiredService<IExtractionStage>().ProcessUnifiedAsync([message], input, ExtractionTypes.All, scope);
        return await services.GetRequiredService<IPersistenceStage>().PersistAsync(staged, owner);
    }

    private static Task<Entity> Seed(IServiceProvider services, string id, string name, string type = "PERSON", string? owner = Owner,
        params string[] aliases) =>
        services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
        {
            EntityId = id, Name = name, Type = type, OwnerId = owner, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch, Aliases = aliases,
        });

    private Task Write(string cypher, object? parameters = null) =>
        fixture.TransactionRunner.WriteAsync(async runner => { await (await runner.RunAsync(cypher, parameters ?? new { })).ConsumeAsync(); });

    private Task<List<IRecord>> Rows(string cypher, object? parameters = null) =>
        fixture.TransactionRunner.ReadAsync(async runner => await (await runner.RunAsync(cypher, parameters ?? new { })).ToListAsync());

    private async Task<long> Count(string pattern) =>
        ValueExtensions.As<long>((await Rows("MATCH " + pattern + " RETURN count(*) AS n")).Single()["n"]);

    private async Task<IRecord> Record(string owner = Owner) =>
        (await Rows("MATCH (u:UnresolvedMention {owner_id: $owner}) RETURN u", new { owner })).Should().ContainSingle().Subject;

    private static IReadOnlyDictionary<string, object> Props(IRecord row) => ValueExtensions.As<INode>(row["u"]).Properties;

    private static List<string> Strings(IReadOnlyDictionary<string, object> props, string name) =>
        props.TryGetValue(name, out var value) ? ValueExtensions.As<List<string>>(value) : [];

    [Fact]
    public async Task The_migration_owns_the_record_constraint_and_index()
    {
        new IdentityEvidenceSchemaExtension().Version.Should().BeGreaterThanOrEqualTo(6);
        new IdentityEvidenceSchemaExtension().MigrationScripts.Should().Contain("0006_unresolved_mentions.cypher");
        (await Rows("SHOW CONSTRAINTS YIELD name RETURN name")).Select(row => ValueExtensions.As<string>(row["name"]))
            .Should().Contain("unresolved_mention_id");
        (await Rows("SHOW INDEXES YIELD name RETURN name")).Select(row => ValueExtensions.As<string>(row["name"]))
            .Should().Contain("unresolved_mention_owner");
        // The constraint holds: one node per id.
        await Write("CREATE (:UnresolvedMention {id: 'dup', owner_id: 'pablito', owner_scope: 'owned:pablito'})");
        await this.Invoking(test => test.Write("CREATE (:UnresolvedMention {id: 'dup', owner_id: 'pablito', owner_scope: 'owned:pablito'})"))
            .Should().ThrowAsync<Exception>();
    }

    [Fact]
    public async Task A_retried_turn_leaves_one_record_with_its_link_and_no_entity()
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "ana-own", "Ana Ruiz");

        await Ingest(services, Input(false, Ana()));
        await Ingest(services, Input(false, Ana()));

        (await Count("(u:UnresolvedMention)")).Should().Be(1);
        (await Count("(:Fact {owner_id: 'pablito'})-[:HAS_UNRESOLVED_MENTION]->(:UnresolvedMention)")).Should().Be(1);
        (await Count("(e:Entity)")).Should().Be(1, "a record is no entity: only the seeded Ana Ruiz is one");
        (await Count("(d:IdentityDecision)")).Should().Be(0, "a record decides nothing");
        var props = Props(await Record());
        props["id"].Should().Be(IdentityIngestion.UnresolvedId(Owner, "source", "ana"));
        props["owner_scope"].Should().Be("owned:pablito");
        props["said"].Should().Be("Ana");
        props["said_canonical"].Should().Be("ana");
        props["origin"].Should().Be("scan");
        ValueExtensions.As<long>(props["quote_start"]).Should().Be(AnaAt);
        Strings(props, "identity_source_ids").Should().Equal("source");
        Strings(props, "identity_candidate_ids").Should().Equal("ana-own");
        props.Should().ContainKey("created_at").And.ContainKey("said_at").And.NotContainKey("identity_pointer_id");
    }

    [Fact]
    public async Task On_and_off_store_the_same_decisions_entities_facts_and_bindings()
    {
        async Task<string> Snapshot()
        {
            var decisions = (await Rows("MATCH (d:IdentityDecision) RETURN d.id AS id, d.identity_record_json AS json ORDER BY id")).Select(row =>
            {
                using var json = JsonDocument.Parse(ValueExtensions.As<string>(row["json"]));
                var root = json.RootElement;
                return $"{row["id"]}|{root.GetProperty("Status")}|{root.GetProperty("Observation").GetProperty("Name")}|{root.GetProperty("PendingEntityIds")}";
            });
            var entities = (await Rows("MATCH (e:Entity) RETURN e.id + ':' + e.name AS x ORDER BY x")).Select(row => row["x"].ToString());
            var facts = (await Rows("MATCH (f:Fact) RETURN f.subject + '|' + f.predicate + '|' + f.object AS x ORDER BY x")).Select(row => row["x"].ToString());
            var bindings = (await Rows("MATCH (f:Fact)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:DECIDED_BY]->(d:IdentityDecision) " +
                "RETURN f.subject + '|' + b.identity_fact_role + '|' + d.id AS x ORDER BY x")).Select(row => row["x"].ToString());
            return string.Join("\n", decisions.Concat(entities).Concat(facts).Concat(bindings));
        }

        using (var host = Host())
        using (var scope = host.CreateScope())
        {
            await Seed(scope.ServiceProvider, "ana-own", "Ana Ruiz");
            await Ingest(scope.ServiceProvider, Input(bruno: true));
        }
        var off = await Snapshot();
        (await Count("(u:UnresolvedMention)")).Should().Be(0);

        await InitializeAsync();
        using (var host = Host())
        using (var scope = host.CreateScope())
        {
            await Seed(scope.ServiceProvider, "ana-own", "Ana Ruiz");
            await Ingest(scope.ServiceProvider, Input(true, new ListedMention { Said = "Bruno", QuoteStart = 0, QuoteEnd = 5 }, Ana()));
        }

        (await Snapshot()).Should().Be(off, "the records change no decision, entity, fact or binding");
        off.Should().Contain("Bruno");
        Props(await Record())["said"].Should().Be("Ana", "Bruno is the turn's own decision, so only Ana is recorded");
    }

    [Fact]
    public async Task A_record_names_only_its_owner_s_entities_even_for_a_planted_foreign_pointer()
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "ana-own", "Ana Ruiz");
        await Seed(services, "ana-foreign", "Ana Ruiz", owner: Intruder);
        await Seed(services, "ana-shared", "Ana Ruiz", owner: null);

        await Ingest(services, Input(false, Ana(pointer: "ana-foreign")));
        await Ingest(services, Input(false, Ana()), owner: Intruder, messageId: "intruder-source");

        var mine = Props(await Record());
        Strings(mine, "identity_candidate_ids").Should().Equal("ana-own");
        mine.Should().NotContainKey("identity_pointer_id", "a pointer that is not the owner's live entity is not kept");
        var theirs = Props(await Record(Intruder));
        Strings(theirs, "identity_candidate_ids").Should().Equal("ana-foreign");
        theirs["id"].Should().NotBe(mine["id"], "the id follows the owner too");
        (await Count("(a)-[r]-(b) WHERE a.owner_id = 'pablito' AND b.owner_id = 'intruder'")).Should().Be(0);
    }

    [Fact]
    public async Task Export_and_import_remap_the_record_and_leave_off_what_is_neither_imported_nor_shared()
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "ana-own", "Ana Ruiz");
        await Seed(services, "ana-shared", "Ana Shared", owner: null);
        await Seed(services, "ana-foreign", "Ana Ruiz", owner: Intruder);
        await Ingest(services, Input(false, Ana()));
        // Planted: a candidate that exists nowhere, another owner's entity as a candidate and as the pointer.
        await Write("MATCH (u:UnresolvedMention {owner_id:'pablito'}) SET u.identity_candidate_ids = ['ana-own', 'ana-shared', 'ghost', 'ana-foreign'], " +
                    "u.identity_pointer_id = 'ana-foreign'");
        var source = Props(await Record());
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var file = JsonSerializer.Deserialize<OwnerMemoryExport>(JsonSerializer.Serialize(await owners.ExportAsync(Owner)))!;
        file.IdentityState!.Nodes.Should().ContainSingle(node => node.Label == "UnresolvedMention");
        file.IdentityState.Edges.Should().ContainSingle(edge => edge.Type == "HAS_UNRESOLVED_MENTION");

        var imported = await owners.ImportAsync(file, "copy-owner");

        var copy = Props(await Record("copy-owner"));
        copy["id"].Should().NotBe(source["id"]);
        copy["owner_scope"].Should().Be("owned:copy-owner");
        Strings(copy, "identity_candidate_ids").Should().Equal(imported.Ids["ana-own"], "ana-shared");
        copy.Should().NotContainKey("identity_pointer_id");
        Strings(copy, "identity_source_ids").Should().ContainSingle().Which.Should().NotBe("source", "another owner's message is never named");
        imported.Written["identity:unresolved-ids-not-in-store"].Should().Be(3);
        (await Count("(f:Fact {owner_id:'copy-owner'})-[:HAS_UNRESOLVED_MENTION]->(:UnresolvedMention {owner_id:'copy-owner'})")).Should().Be(1);
        (await Count("(a)-[r]-(b) WHERE a.owner_id = 'copy-owner' AND b.owner_id = 'pablito'")).Should().Be(0);
        Strings(Props(await Record()), "identity_candidate_ids").Should().Equal("ana-own", "ana-shared", "ghost", "ana-foreign");

        // A failed import is cleaned up: a record Neo4j refuses (a list of mixed types) stops it after its entities and facts.
        var node = file.IdentityState.Nodes.Single(n => n.Label == "UnresolvedMention");
        var poisoned = node with
        {
            Properties = new Dictionary<string, OwnerGraphValue>(node.Properties)
            {
                ["identity_candidate_ids"] = new() { Kind = OwnerGraphValue.List, Items =
                    [new() { Kind = OwnerGraphValue.String, Text = "ana-own" }, new() { Kind = OwnerGraphValue.Integer, Long = 3 }] },
            },
        };
        var failing = file with { IdentityState = file.IdentityState with { Nodes = [.. file.IdentityState.Nodes.Select(n => n == node ? poisoned : n)] } };
        await owners.Invoking(o => o.ImportAsync(failing, "failed-owner")).Should().ThrowAsync<Exception>();
        (await Count("(n) WHERE n.owner_id = 'failed-owner'")).Should().Be(0, "what the failed import wrote is removed again");
    }

    [Fact]
    public async Task Deleting_the_message_removes_its_records()
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "ana-own", "Ana Ruiz");
        await Seed(services, "ana-foreign", "Ana Ruiz", owner: Intruder);
        await Ingest(services, Input(false, Ana()));
        await Ingest(services, Input(false, Ana()), owner: Intruder, messageId: "intruder-source");

        (await services.GetRequiredService<IMessageRepository>().DeleteAsync("source", cascade: true)).Should().BeTrue();

        (await Count("(u:UnresolvedMention {owner_id:'pablito'})")).Should().Be(0);
        (await Count("(u:UnresolvedMention {owner_id:'intruder'})")).Should().Be(1, "a record said in another message stays");
    }

    [Fact]
    public async Task Erasing_the_owner_removes_their_records_only()
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "ana-own", "Ana Ruiz");
        await Seed(services, "ana-foreign", "Ana Ruiz", owner: Intruder);
        await Ingest(services, Input(false, Ana()));
        await Ingest(services, Input(false, Ana()), owner: Intruder, messageId: "intruder-source");

        await services.GetRequiredService<IMemoryOwnerDataService>().EraseAsync(Owner);

        (await Count("(u:UnresolvedMention {owner_id:'pablito'})")).Should().Be(0);
        (await Count("(u:UnresolvedMention {owner_id:'intruder'})")).Should().Be(1);
    }

    [Fact]
    public async Task Fitting_reads_the_owner_s_live_entities_by_tier_and_Ana_s_flat_does_not_fit_Ana()
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "anabel", "Anabel Soto");                        // tier 4: a person's name word the words start
        await Seed(services, "ana-ruiz", "Ana Ruiz");                         // tier 3: a shared name word
        await Seed(services, "annie", "Annie Hall", "PERSON", Owner, "Ana");  // tier 2: an alias
        await Seed(services, "ana", "Ana");                                   // tier 1: the exact name
        await Seed(services, "flat", "Ana's flat", "OBJECT");                 // no tier: a possessive's owner is not its name
        await Seed(services, "bakery", "Anabel's bakery", "ORGANIZATION");    // no tier: only a person fits a short form
        await Seed(services, "merged", "Ana Merged");
        await Write("MATCH (e:Entity {id:'merged'}) SET e.merged_into = 'ana'");
        await Seed(services, "theirs", "Ana", owner: Intruder);
        var entities = services.GetRequiredService<IEntityRepository>();
        var owned = MemoryScope.For(Owner, false);
        async Task<IReadOnlyList<string>> Fit(string said, string? pointer = null, IReadOnlyCollection<string>? types = null) =>
            [.. (await entities.FindFittingAsync(said, [.. IdentityIngestion.RecordProperWords(said)], types, pointer, owned, 16)).Select(e => e.EntityId)];

        (await Fit("Ana")).Should().Equal("ana", "annie", "ana-ruiz", "anabel");
        (await Fit("Ana's flat")).Should().Equal(["flat"], "\"Ana's flat\" names no Ana");
        (await Fit("Ana", pointer: "anabel")).Should().Equal("anabel", "ana", "annie", "ana-ruiz");
        (await Fit("Ana", pointer: "theirs")).Should().Equal(["ana", "annie", "ana-ruiz", "anabel"], "another owner's pointer is no candidate");
        (await Fit("Ana", types: ["ORGANIZATION", "LOCATION"])).Should().BeEmpty();
        (await entities.FindFittingAsync("Ana", ["ana"], null, null, MemoryScope.For("nobody", false))).Should().BeEmpty();
    }

    [Fact]
    public async Task Equal_content_keeps_one_order_whatever_the_ids()
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var entities = services.GetRequiredService<IEntityRepository>();
        // Content decides: the same two names under ids that sort either way.
        await Seed(services, "z1", "Ana Ortega"); await Seed(services, "a1", "Ana Ruiz");
        await Seed(services, "a2", "Ana Ortega", owner: "second"); await Seed(services, "z2", "Ana Ruiz", owner: "second");
        (await entities.FindFittingAsync("Ana", ["ana"], null, null, MemoryScope.For(Owner, false))).Select(e => e.Name)
            .Should().Equal("Ana Ortega", "Ana Ruiz");
        (await entities.FindFittingAsync("Ana", ["ana"], null, null, MemoryScope.For("second", false))).Select(e => e.Name)
            .Should().Equal("Ana Ortega", "Ana Ruiz");
        // Identical content: only then does the id decide.
        await Seed(services, "twin-b", "Ana Twin", owner: "third"); await Seed(services, "twin-a", "Ana Twin", owner: "third");
        (await entities.FindFittingAsync("Ana", ["ana"], null, null, MemoryScope.For("third", false))).Select(e => e.EntityId)
            .Should().Equal("twin-a", "twin-b");
    }
}
