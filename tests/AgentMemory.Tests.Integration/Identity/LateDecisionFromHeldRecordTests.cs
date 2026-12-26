using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Neo4j.Driver;

namespace AgentMemory.Tests.Integration.Identity;

/// <summary>
/// HELD-FOLLOW (design review 12, section 3): a held mention's record (<see cref="UnresolvedMention"/>, its facts linked
/// by HAS_UNRESOLVED_MENTION) can be turned into an identity decision LATER, outside any turn's scoped ingestion, with
/// the record's FactIds bound to it, confirmed through the existing review path, after which the facts resolve to the
/// chosen entity; a second review confirming another candidate moves them again. No model runs.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class LateDecisionFromHeldRecordTests : IAsyncLifetime
{
    private const string Owner = "pablito";
    private const string Message = "source";
    private const string Text = "Bruno had lunch with Ana today.";

    private readonly Neo4jIntegrationFixture _fixture;
    private readonly Neo4jIdentityDecisionRepository _decisions;
    private readonly Neo4jIdentityEvidenceRepository _evidence;
    private readonly Neo4jEntityRepository _entities;
    private readonly Neo4jFactRepository _facts;

    public LateDecisionFromHeldRecordTests(Neo4jIntegrationFixture fixture)
    {
        _fixture = fixture;
        var options = new Neo4jOptions(); options.Extensions.Add("identity-evidence");
        var wrapped = Options.Create(options);
        _decisions = new(fixture.TransactionRunner, wrapped); _evidence = new(fixture.TransactionRunner, wrapped);
        _entities = new(fixture.TransactionRunner, NullLogger<Neo4jEntityRepository>.Instance);
        _facts = new(fixture.TransactionRunner, NullLogger<Neo4jFactRepository>.Instance);
    }

    public async Task InitializeAsync()
    {
        await _fixture.CleanDatabaseAsync();
        foreach (var path in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Schema/Migrations/ext/identity-evidence"), "*.cypher").Order(StringComparer.Ordinal))
            foreach (var statement in (await File.ReadAllTextAsync(path)).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                await _fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
        await _fixture.TransactionRunner.WriteAsync(async runner =>
        {
            await (await runner.RunAsync("""
                CREATE (c:Conversation {id:'conversation', user_id:'pablito'}),
                       (m:Message {id:'source', conversation_id:'conversation', content:$text, session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(m)
                """, new { text = Text })).ConsumeAsync();
        });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<Entity> Seed(string id, string name) => _entities.UpsertAsync(new()
    { EntityId = id, OwnerId = Owner, Name = name, Type = "PERSON", Description = "Directory card", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });

    private Task<Fact> Fact(string id) => _facts.UpsertAsync(new()
    { FactId = id, OwnerId = Owner, Subject = "Bruno", Predicate = "had lunch with", Object = "Ana", Confidence = 1,
        SourceMessageIds = [Message], CreatedAtUtc = DateTimeOffset.UnixEpoch });

    private async Task<long> Count(string cypher, object? parameters = null) => await _fixture.TransactionRunner.ReadAsync(async runner =>
    { var cursor = await runner.RunAsync(cypher, parameters); return ValueExtensions.As<long>((await cursor.SingleAsync())["count"]); });

    [Fact]
    public async Task A_held_record_becomes_a_late_decision_whose_facts_follow_each_review()
    {
        // Arrange a held record exactly as a turn leaves it: two namesake candidates, one fact linked to the record.
        await Seed("ana-a", "Ana"); await Seed("ana-b", "Ana");
        var fact = await Fact("fact-1");
        IIdentityDecisionRepository store = _decisions;
        store.SupportsUnresolvedMentions.Should().BeTrue();
        var record = new UnresolvedMention
        {
            Id = "unresolved-mention-1", OwnerId = Owner, Said = "Ana", SaidCanonical = "ana", SaidType = "PERSON",
            QuoteStart = Text.IndexOf("Ana", StringComparison.Ordinal), QuoteEnd = Text.IndexOf("Ana", StringComparison.Ordinal) + 3,
            SourceMessageIds = [Message], CandidateIds = ["ana-a", "ana-b"], Origin = "scan",
            CreatedAtUtc = DateTimeOffset.UnixEpoch, FactIds = [fact.FactId],
        };
        (await store.SaveUnresolvedMentionsAsync([record], Owner)).Should().Be(1);
        (await Count("MATCH (:Fact {id:'fact-1'})-[:HAS_UNRESOLVED_MENTION]->(u:UnresolvedMention) RETURN count(u) AS count")).Should().Be(1);

        // Later, outside any ExecuteScopedAsync: read the record, make a decision from it (step 1) with the record's facts bound (step 2).
        var offered = await _evidence.FindExactCandidatesAsync(new() { Name = record.Said, Type = record.SaidType!, OwnerId = Owner, Limit = 12 });
        offered.Candidates.Select(c => c.Entity.EntityId).Should().BeEquivalentTo(record.CandidateIds);
        var decision = new IdentityDecision
        {
            DecisionId = "late-decision-1", ObservationKey = "late-observation-1", Status = IdentityDecisionKind.Pending,
            PendingEntityIds = [record.CandidateIds[0]], Policy = new(),
            Observation = new() { EntityId = "late-observation-entity-1", OwnerId = Owner, Name = record.Said, Type = record.SaidType!,
                Confidence = 1, SourceMessageIds = record.SourceMessageIds, CreatedAtUtc = DateTimeOffset.UnixEpoch },
            Context = new() { SourceMessageIds = record.SourceMessageIds, Sources = [new() { SourceId = Message, Text = Text, OriginIds = [Message] }] },
            CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch,
        };
        var saved = await store.SaveAsync(new()
        {
            Decision = decision, ExpectedCandidates = offered.Candidates,
            Bindings = [.. record.FactIds.Select(id => new IdentityFactBinding { FactId = id, Role = IdentityFactRole.Object })],
        }, Owner);
        saved.Status.Should().Be(IdentityDecisionKind.Pending);
        (await Count("MATCH (:Fact {id:'fact-1'})-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:DECIDED_BY]->(:IdentityDecision {id:'late-decision-1'}) RETURN count(b) AS count"))
            .Should().Be(1, "Bind's surface-key and source-message checks pass for the record's facts");

        // Step 3: confirm through the existing review path.
        var first = await store.ReviewAsync(Review(saved, "late-confirm-a", "ana-a"), Owner);
        first.CurrentDecision.ConfirmedEntityId.Should().Be("ana-a");
        (await ResolvesTo()).Should().Equal("ana-a");
        (await RecalledEntities("fact-1")).Should().Equal("ana-a");

        // A second review confirming the other candidate moves the facts.
        var second = await store.ReviewAsync(Review(first.CurrentDecision, "late-confirm-b", "ana-b"), Owner);
        second.CurrentDecision.ConfirmedEntityId.Should().Be("ana-b");
        (await ResolvesTo()).Should().Equal("ana-b");
        (await RecalledEntities("fact-1")).Should().Equal("ana-b");
    }

    private static IdentityReviewRequest Review(IdentityDecision decision, string operation, string target) => new()
    {
        DecisionId = decision.DecisionId, OperationId = operation, ExpectedVersion = decision.Version, Action = IdentityReviewAction.Confirm,
        CandidateEntityId = target, Actor = "system:held-follow", Reason = "Late decision from a held record",
    };

    private async Task<List<string>> ResolvesTo() => await _fixture.TransactionRunner.ReadAsync(async runner =>
        (await (await runner.RunAsync("""
            MATCH (:Fact {id:'fact-1'})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)-[:RESOLVES_TO]->(e:Entity)
            RETURN e.id AS id ORDER BY id
            """)).ToListAsync()).Select(row => ValueExtensions.As<string>(row["id"])).ToList());

    private async Task<List<string>> RecalledEntities(string factId) =>
        (await ((IFactRepository)_facts).GetRecalledItemEntitiesAsync([factId], [], MemoryScope.For(Owner, false)))
            .Select(item => item.Entity.EntityId).Distinct().Order(StringComparer.Ordinal).ToList();
}
