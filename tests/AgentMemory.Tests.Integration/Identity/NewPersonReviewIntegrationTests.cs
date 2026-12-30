using AgentMemory.Abstractions.Domain;
using System.Text.Json;
using AgentMemory.Abstractions.Options;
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
/// The new-person review on Neo4j (NEW-PERSON-REVIEW): "Anna Weber" said in one session with a fact bound to her, "Annie" stored
/// as new in the next. At the second session's end the reader is shown Anna with her earlier fact; a "same" answer joins Annie
/// to her through the store's merge, the answer and a CONSIDERED edge to each person shown are on the graph, and a re-run asks
/// nothing. A "new" answer is kept too, and a re-run does not ask again.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class NewPersonReviewIntegrationTests : IAsyncLifetime
{
    private const string Owner = "pablito";

    private readonly Neo4jIntegrationFixture _fixture;
    private readonly Neo4jIdentityDecisionRepository _decisions;
    private readonly Neo4jEntityRepository _entities;
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly IIdentityAdjudicator _reader = Substitute.For<IIdentityAdjudicator>();
    private readonly List<string> _data = [];
    private string _reply = """{"same": "P1", "sure": true}""";

    public NewPersonReviewIntegrationTests(Neo4jIntegrationFixture fixture)
    {
        _fixture = fixture;
        var options = new Neo4jOptions(); options.Extensions.Add("identity-evidence");
        _decisions = new(fixture.TransactionRunner, Options.Create(options));
        _entities = new(fixture.TransactionRunner, NullLogger<Neo4jEntityRepository>.Instance);
        _embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([0.25f, 0.75f]);
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => { _data.Add(call.ArgAt<IdentityAdjudicationRequest>(0).DataJson); return Task.FromResult<string?>(_reply); });
    }

    public async Task InitializeAsync()
    {
        await _fixture.CleanDatabaseAsync();
        foreach (var path in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Schema/Migrations/ext/identity-evidence"), "*.cypher").Order(StringComparer.Ordinal))
            foreach (var statement in (await File.ReadAllTextAsync(path)).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                await _fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
        await Write("""
            CREATE (c:Conversation {id:'c1', user_id:'pablito', session_id:'pablito-s1'}),
                   (m1:Message {id:'m1', conversation_id:'c1', content:'Anna Weber started at Bosch.', session_id:'pablito-s1', role:'user', timestamp:datetime('2026-01-01T10:00:00Z')}), (c)-[:HAS_MESSAGE]->(m1),
                   (d:Conversation {id:'c2', user_id:'pablito', session_id:'pablito-s2'}),
                   (m2:Message {id:'m2', conversation_id:'c2', content:'Annie says Bosch is great.', session_id:'pablito-s2', role:'user', timestamp:datetime('2026-01-08T10:00:00Z')}), (d)-[:HAS_MESSAGE]->(m2)
            """);
        await Seed("anna-weber", "Anna Weber", "m1", DateTimeOffset.UnixEpoch);
        await Seed("annie", "Annie", "m2", DateTimeOffset.UnixEpoch.AddMinutes(1));
        await Write("""
            MATCH (e:Entity {id:'anna-weber'})
            CREATE (f:Fact {id:'f1', owner_id:'pablito', subject:'Anna Weber', predicate:'works_at', object:'Bosch', source_message_ids:['m1']}),
                   (b:IdentityFactBinding {id:'b1', owner_id:'pablito', owner_scope:'owned:pablito', identity_fact_role:'Subject', identity_source_ids:['m1']}),
                   (f)-[:HAS_IDENTITY_BINDING]->(b), (b)-[:RESOLVES_TO]->(e)
            """);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task Seed(string id, string name, string message, DateTimeOffset at)
    {
        await _entities.UpsertAsync(new()
        { EntityId = id, OwnerId = Owner, Name = name, Type = "PERSON", Confidence = 1, SourceMessageIds = [message], CreatedAtUtc = at });
        await Write("MATCH (e:Entity {id:$id}), (m:Message {id:$message}) MERGE (e)-[:EXTRACTED_FROM]->(m)", new { id, message });
    }

    private NewPersonReviewPass Pass(bool includePending = false) => new(
        IdentityConfiguration.Capture(new IdentityResolutionOptions
        { Enabled = true, NewPersonReview = new() { Enabled = true, IncludePendingIdentities = includePending } }),
        _decisions, _entities, _embeddings, _reader, TimeProvider.System);

    /// <summary>Stores an identity decision whose observation is the entity <paramref name="observationId"/>.</summary>
    private async Task Decide(string decisionId, string observationId, IdentityDecisionKind status)
    {
        var key = "key-" + decisionId;
        var observation = (await _entities.GetByIdAsync(observationId))!;
        var decision = new IdentityDecision
        {
            DecisionId = decisionId, ObservationKey = key, Observation = observation, Policy = new(), Status = status,
            CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch,
        };
        await Write("MATCH (e:Entity {id:$observationId}) SET e.identity_observation_key = $key", new { observationId, key });
        await Write("""
            CREATE (d:IdentityDecision {id:$decisionId, owner_scope:'owned:pablito', owner_id:'pablito', identity_observation_key:$key,
                identity_record_json:$json, identity_revision:1, identity_lock_version:0, created_at:datetime('2026-01-01T00:00:00Z')})
            """, new { decisionId, key, json = IdentityDecisionPayload.Encode(decision) });
    }

    [Fact]
    public async Task A_person_known_only_through_a_held_mention_is_shown_and_joined_when_pending_people_are_included()
    {
        // NPR-PENDING-END (REGISTER 30 Dec): Anna Weber's mention is held (a Pending decision), so the review left her out as a shadow.
        await Decide("d1", "anna-weber", IdentityDecisionKind.Pending);

        var without = await Pass().RunAsync(Owner, "pablito-s2");
        without.Joined.Should().Be(0);
        _data.Should().BeEmpty();

        var report = await Pass(includePending: true).RunAsync(Owner, "pablito-s2");

        report.Joined.Should().Be(1);
        report.Joins.Should().Equal(new CopyJoin("annie", "anna-weber", "new-person-review"));
        using var data = JsonDocument.Parse(_data.Single());
        data.RootElement.GetProperty("stored people").EnumerateArray().Select(p => p.GetProperty("names")[0].GetString()).Should().Equal("Anna Weber");
    }

    private Task Write(string cypher, object? parameters = null) => _fixture.TransactionRunner.WriteAsync(async runner =>
    { await (await runner.RunAsync(cypher, parameters)).ConsumeAsync(); });

    private async Task<T> One<T>(string cypher, object? parameters = null) => await _fixture.TransactionRunner.ReadAsync(async runner =>
    { var cursor = await runner.RunAsync(cypher, parameters); return ValueExtensions.As<T>((await cursor.SingleAsync())[0]); });

    [Fact]
    public async Task A_recognised_new_person_joins_the_earlier_one_and_the_answer_is_on_the_graph()
    {
        var report = await Pass().RunAsync(Owner, "pablito-s2");

        report.Joined.Should().Be(1);
        report.Joins.Should().Equal(new CopyJoin("annie", "anna-weber", "new-person-review"));
        using (var data = JsonDocument.Parse(_data.Single()))
        {
            data.RootElement.GetProperty("new person").GetString().Should().Be("Annie");
            data.RootElement.GetProperty("conversation").EnumerateArray().Select(m => m.GetString()).Should().Equal("Annie says Bosch is great.");
            var person = data.RootElement.GetProperty("stored people")[0];
            person.GetProperty("id").GetString().Should().Be("P1");
            person.GetProperty("facts").EnumerateArray().Select(f => f.GetString()).Should().Equal("Anna Weber works at Bosch");
        }
        (await One<string>("MATCH (e:Entity {id:'annie'}) RETURN e.merged_into")).Should().Be("anna-weber");
        (await One<bool>("MATCH (e:Entity {id:'annie'}) RETURN e.invalidated_at IS NOT NULL")).Should().BeTrue();
        (await One<string>("MATCH (e:Entity {id:'annie'}) RETURN e.identity_answer + '|' + e.identity_answer_by")).Should().Be("joined|new-person-review");
        (await One<string>("""
            MATCH (:Entity {id:'annie'})-[c:CONSIDERED]->(:Entity {id:'anna-weber'})
            RETURN c.by + '|' + c.label + '|' + toString(c.shown) + '|' + toString(c.picked)
            """)).Should().Be("new-person-review|P1|true|true");
        (await _entities.GetByIdAsync("anna-weber"))!.Aliases.Should().Contain("Annie");

        var again = await Pass().RunAsync(Owner, "pablito-s2");
        again.NewInSession.Should().Be(0);
        _data.Should().ContainSingle();
    }

    [Fact]
    public async Task Two_said_in_one_message_stay_apart_though_neither_is_a_one_word_copy_of_the_other()
    {
        // The copy join's read fills evidence only for possible copy pairs; Anna Weber and Annie are not one, and the review still sees it.
        await Write("MATCH (e:Entity {id:'anna-weber'}), (m:Message {id:'m2'}) MERGE (e)-[:EXTRACTED_FROM]->(m)");

        var report = await Pass().RunAsync(Owner, "pablito-s2");

        report.SaidTogether.Should().Be(1);
        report.Joined.Should().Be(0);
        (await One<string>("MATCH (e:Entity {id:'annie'}) RETURN e.identity_answer")).Should().Be("said together");
    }

    [Fact]
    public async Task A_new_answer_is_kept_and_a_rerun_does_not_ask_again()
    {
        _reply = """{"same": null, "sure": true}""";

        var report = await Pass().RunAsync(Owner, "pablito-s2");

        report.AnsweredNew.Should().Be(1);
        (await One<string?>("MATCH (e:Entity {id:'annie'}) RETURN e.merged_into")).Should().BeNull();
        (await One<string>("MATCH (e:Entity {id:'annie'}) RETURN e.identity_answer")).Should().Be("new");
        (await One<bool>("MATCH (:Entity {id:'annie'})-[c:CONSIDERED]->(:Entity {id:'anna-weber'}) RETURN c.picked")).Should().BeFalse();

        var again = await Pass().RunAsync(Owner, "pablito-s2");
        again.SkippedExisting.Should().Be(1);
        again.Asked.Should().Be(0);
    }
}
