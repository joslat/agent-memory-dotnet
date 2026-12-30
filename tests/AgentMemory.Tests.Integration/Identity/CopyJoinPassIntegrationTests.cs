using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using System.Text.Json;
using AgentMemory.Abstractions.Repositories;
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

    private CopyJoinPass Pass(bool joinPending = false) => new(
        IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true, CopyJoinPass = new() { Enabled = true, JoinPendingIdentities = joinPending } }),
        _decisions, _entities, _embeddings);

    private Task Write(string cypher, object? parameters = null) => _fixture.TransactionRunner.WriteAsync(async runner =>
    { await (await runner.RunAsync(cypher, parameters)).ConsumeAsync(); });

    private async Task<T> One<T>(string cypher, object? parameters = null) => await _fixture.TransactionRunner.ReadAsync(async runner =>
    { var cursor = await runner.RunAsync(cypher, parameters); return ValueExtensions.As<T>((await cursor.SingleAsync())[0]); });

    /// <summary>Stores an identity decision whose observation is the entity <paramref name="observationId"/> (a shadow when Confirmed or Pending).</summary>
    private async Task Decide(string decisionId, string observationId, IdentityDecisionKind status, string? confirmed = null, params string[] rejected)
    {
        var key = "key-" + decisionId;
        var observation = (await _entities.GetByIdAsync(observationId))!;
        var decision = new IdentityDecision
        {
            DecisionId = decisionId, ObservationKey = key, Observation = observation, Policy = new(), Status = status,
            ConfirmedEntityId = confirmed, EvidenceJson = JsonSerializer.Serialize(new { revalidation = new { rejectedEntityIds = rejected } }),
            CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch,
        };
        await Write("MATCH (e:Entity {id:$observationId}) SET e.identity_observation_key = $key", new { observationId, key });
        await Write("""
            CREATE (d:IdentityDecision {id:$decisionId, owner_scope:'owned:pablito', owner_id:'pablito', identity_observation_key:$key,
                identity_record_json:$json, identity_revision:1, identity_lock_version:0, created_at:datetime('2026-01-01T00:00:00Z')})
            """, new { decisionId, key, json = IdentityDecisionPayload.Encode(decision) });
    }

    private Task Refusal(string code, string said, string source, params string[] candidates) =>
        ((IIdentityDecisionRepository)_decisions).SaveUnresolvedMentionsAsync([new UnresolvedMention
        {
            Id = "unresolved-" + code + said, OwnerId = Owner, Said = said, SaidCanonical = said.ToLowerInvariant(), SaidType = "PERSON",
            SourceMessageIds = [source], CandidateIds = candidates, Origin = code is "scan" ? "scan" : UnresolvedMention.RefusedOrigin,
            RefusalCode = code is "scan" ? null : code, CreatedAtUtc = DateTimeOffset.UnixEpoch,
        }], Owner);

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
    [Theory]
    [InlineData(IdentityDecisionKind.Confirmed)]
    [InlineData(IdentityDecisionKind.Pending)]
    public async Task An_observation_shadow_is_neither_a_copy_nor_a_holder(IdentityDecisionKind status)
    {
        await Seed("shadow-copy", "Ana", "m1", DateTimeOffset.UnixEpoch.AddMinutes(2));
        await Seed("shadow-holder", "Ana Ruiz", "m1", DateTimeOffset.UnixEpoch.AddMinutes(3));
        await Decide("d1", "shadow-copy", status, status == IdentityDecisionKind.Confirmed ? "ana-lopez" : null);
        await Decide("d2", "shadow-holder", status, status == IdentityDecisionKind.Confirmed ? "ana-lopez" : null);

        var report = await Pass().RunAsync(Owner);

        report.Joins.Should().Equal(new CopyJoin("ana", "ana-lopez", "ana"));
        report.Considered.Should().Be(1);
        report.SeveralHolders.Should().Be(0);
        (await One<bool>("MATCH (e:Entity) WHERE e.id IN ['shadow-copy','shadow-holder'] RETURN all(x IN collect(e) WHERE x.merged_into IS NULL AND x.invalidated_at IS NULL)")).Should().BeTrue();
    }

    [Fact]
    public async Task With_pending_identities_joined_a_pending_observation_is_a_copy_and_a_confirmed_one_stays_a_shadow()
    {
        // COPY-JOIN-PENDING (REGISTER 30 Dec): a Pending decision keeps a separate identity awaiting review.
        await Seed("bea-ruiz", "Bea Ruiz", "m1", DateTimeOffset.UnixEpoch.AddMinutes(2));
        await Seed("bea", "Bea", "m2", DateTimeOffset.UnixEpoch.AddMinutes(3));
        await Decide("d1", "bea", IdentityDecisionKind.Pending);
        await Seed("shadow-bea", "Bea", "m1", DateTimeOffset.UnixEpoch.AddMinutes(4));   // its message is evidence of Bea Ruiz
        await Decide("d2", "shadow-bea", IdentityDecisionKind.Confirmed, "bea-ruiz");

        var report = await Pass(joinPending: true).RunAsync(Owner);

        report.Joins.Should().Equal(new CopyJoin("ana", "ana-lopez", "ana"), new CopyJoin("bea", "bea-ruiz", "bea"));
        (await One<string>("MATCH (e:Entity {id:'bea'}) RETURN e.merged_into")).Should().Be("bea-ruiz");
        (await One<bool>("MATCH (e:Entity {id:'shadow-bea'}) RETURN e.merged_into IS NULL AND e.invalidated_at IS NULL")).Should().BeTrue();
    }

    [Fact]
    public async Task With_pending_identities_joined_a_pending_full_name_is_a_holder()
    {
        await Seed("bea-ruiz", "Bea Ruiz", "m1", DateTimeOffset.UnixEpoch.AddMinutes(2));
        await Decide("d1", "bea-ruiz", IdentityDecisionKind.Pending);
        await Seed("bea", "Bea", "m2", DateTimeOffset.UnixEpoch.AddMinutes(3));

        (await Pass().RunAsync(Owner)).Joins.Should().NotContain(join => join.SourceEntityId == "bea");
        (await Pass(joinPending: true).RunAsync(Owner)).Joins.Should().Equal(new CopyJoin("bea", "bea-ruiz", "bea"));
    }

    [Fact]
    public async Task The_observation_of_a_new_decision_is_an_identity()
    {
        await Decide("d1", "ana", IdentityDecisionKind.New);

        (await Pass().RunAsync(Owner)).Joined.Should().Be(1);
    }

    [Fact]
    public async Task An_entity_merged_away_is_neither_a_copy_nor_a_holder()
    {
        await Seed("ana-old", "Ana", "m1", DateTimeOffset.UnixEpoch.AddMinutes(2));
        await Seed("ana-ruiz-old", "Ana Ruiz", "m1", DateTimeOffset.UnixEpoch.AddMinutes(3));
        await Write("MATCH (e:Entity) WHERE e.id IN ['ana-old','ana-ruiz-old'] SET e.merged_into = 'somewhere-else'");

        var report = await Pass().RunAsync(Owner);

        report.Joins.Should().Equal(new CopyJoin("ana", "ana-lopez", "ana"));
        report.Considered.Should().Be(1);
        report.SeveralHolders.Should().Be(0);
        (await One<string>("MATCH (e:Entity {id:'ana-old'}) RETURN e.merged_into")).Should().Be("somewhere-else");
    }

    [Theory]
    [InlineData("ana", "ana-lopez")]
    [InlineData("ana-lopez", "ana")]
    public async Task A_decision_rejecting_the_other_side_blocks_the_join(string deciding, string rejected)
    {
        await Decide("d1", deciding, IdentityDecisionKind.New, null, rejected);

        var report = await Pass().RunAsync(Owner);

        report.Vetoed.Should().Be(1);
        report.Joined.Should().Be(0);
        (await One<bool>("MATCH (e:Entity {id:'ana'}) RETURN e.merged_into IS NULL AND e.invalidated_at IS NULL")).Should().BeTrue();
    }

    [Fact]
    public async Task A_decision_confirmed_to_an_entity_vetoes_for_that_entity()
    {
        await Seed("ana-shadow", "Ana Lopez Garcia", "m1", DateTimeOffset.UnixEpoch.AddMinutes(2));
        await Decide("d1", "ana-shadow", IdentityDecisionKind.Confirmed, "ana-lopez", "ana");

        var report = await Pass().RunAsync(Owner);

        report.Vetoed.Should().Be(1);
        report.Joined.Should().Be(0);
    }

    [Fact]
    public async Task A_refused_record_that_said_the_copy_s_name_in_its_message_blocks_the_join()
    {
        await Refusal("gated_different", "Ana", "m2", "ana-lopez");

        var report = await Pass().RunAsync(Owner);

        report.Vetoed.Should().Be(1);
        report.Joined.Should().Be(0);
    }

    [Fact]
    public async Task A_record_without_a_refusal_or_of_another_message_does_not_block_the_join()
    {
        await Refusal("scan", "Ana", "m2", "ana-lopez");
        await Refusal("gated_different", "Ana", "m1", "ana-lopez");

        var report = await Pass().RunAsync(Owner);

        report.Vetoed.Should().Be(0);
        report.Joined.Should().Be(1);
    }

    [Fact]
    public async Task After_a_join_the_survivor_holds_the_copy_s_evidence()
    {
        await Pass().RunAsync(Owner);

        (await Strings("MATCH (:Entity {id:'ana-lopez'})-[:EXTRACTED_FROM]->(m:Message) RETURN m.id AS value ORDER BY value")).Should().Equal("m1", "m2");
        (await _entities.GetByIdAsync("ana-lopez"))!.SourceMessageIds.Should().BeEquivalentTo("m1", "m2");
    }

    [Fact]
    public async Task A_join_leaves_one_considered_edge_with_its_signals_and_a_rerun_writes_no_more()
    {
        await Pass().RunAsync(Owner);
        await Pass().RunAsync(Owner);
        await ((IIdentityDecisionRepository)_decisions).RecordCopyJoinAsync(Owner, "ana", "ana-lopez", "joined");

        (await One<long>("MATCH (:Entity {id:'ana'})-[c:CONSIDERED]->(:Entity {id:'ana-lopez'}) RETURN count(c)")).Should().Be(1);
        (await One<long>("MATCH ()-[c:CONSIDERED]->() RETURN count(c)")).Should().Be(1);
        (await One<bool>("""
            MATCH (:Entity {id:'ana'})-[c:CONSIDERED]->(:Entity {id:'ana-lopez'})
            RETURN c.rank = 1 AND c.name_form = 'first word' AND c.said_together = false AND c.by = 'copy-join'
            """)).Should().BeTrue();
        (await One<bool>("MATCH (e:Entity {id:'ana'}) RETURN e.identity_answer = 'joined' AND e.identity_answer_by = 'copy-join'")).Should().BeTrue();
        (await One<bool>("MATCH (e:Entity {id:'ana-lopez'}) RETURN e.identity_answer IS NULL")).Should().BeTrue();
    }

    private async Task<List<string>> Strings(string cypher) => await _fixture.TransactionRunner.ReadAsync(async runner =>
        (await (await runner.RunAsync(cypher)).ToListAsync()).Select(row => ValueExtensions.As<string>(row["value"])).ToList());
}
