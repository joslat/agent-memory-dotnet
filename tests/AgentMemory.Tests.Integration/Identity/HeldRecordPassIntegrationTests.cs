using System.Text.Json;
using AgentMemory.Abstractions.Domain;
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
using Neo4j.Driver;

namespace AgentMemory.Tests.Integration.Identity;

/// <summary>
/// The held-record pass on Neo4j (design 41): two namesakes first said in two earlier sessions, a record the third session
/// left held (with a fact naming it). Run at the session's end with a scripted reader, a sure pick becomes a confirmed
/// decision through the HELD-FOLLOW path: the record's facts resolve to the pick, the record stays, a re-run asks nothing,
/// and the store's report (the decisions and bindings the scenario tool writes to report.json, which the scorer reads) shows
/// the mention exactly as one linked at the turn. An unsure reply, and another owner's records, change nothing.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class HeldRecordPassIntegrationTests : IAsyncLifetime
{
    private const string Owner = "pablito";
    private const string Intruder = "intruder";
    private const string Session = "pablito-s3";
    private static readonly string[] Texts = ["Ana is my neighbour.", "Ana is my colleague.", "Ana called me today."];

    private readonly Neo4jIntegrationFixture _fixture;
    private readonly Neo4jIdentityDecisionRepository _decisions;
    private readonly Neo4jEntityRepository _entities;
    private readonly Neo4jFactRepository _facts;

    public HeldRecordPassIntegrationTests(Neo4jIntegrationFixture fixture)
    {
        _fixture = fixture;
        var options = new Neo4jOptions(); options.Extensions.Add("identity-evidence");
        _decisions = new(fixture.TransactionRunner, Options.Create(options));
        _entities = new(fixture.TransactionRunner, NullLogger<Neo4jEntityRepository>.Instance);
        _facts = new(fixture.TransactionRunner, NullLogger<Neo4jFactRepository>.Instance);
    }

    public async Task InitializeAsync()
    {
        await _fixture.CleanDatabaseAsync();
        foreach (var path in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Schema/Migrations/ext/identity-evidence"), "*.cypher").Order(StringComparer.Ordinal))
            foreach (var statement in (await File.ReadAllTextAsync(path)).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                await _fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
        await Write("""
            CREATE (c:Conversation {id:'c1', user_id:'pablito', session_id:'pablito-s1'}),
                   (m1:Message {id:'m1', conversation_id:'c1', content:$t1, session_id:'pablito-s1', role:'user', timestamp:datetime('2026-01-01T10:00:00Z')}), (c)-[:HAS_MESSAGE]->(m1),
                   (d:Conversation {id:'c2', user_id:'pablito', session_id:'pablito-s2'}),
                   (m2:Message {id:'m2', conversation_id:'c2', content:$t2, session_id:'pablito-s2', role:'user', timestamp:datetime('2026-01-08T10:00:00Z')}), (d)-[:HAS_MESSAGE]->(m2),
                   (e:Conversation {id:'c3', user_id:'pablito', session_id:'pablito-s3'}),
                   (m3:Message {id:'m3', conversation_id:'c3', content:$t3, session_id:'pablito-s3', role:'user', timestamp:datetime('2026-01-15T10:00:00Z')}), (e)-[:HAS_MESSAGE]->(m3),
                   (x:Conversation {id:'x1', user_id:'intruder', session_id:'pablito-s3'}),
                   (xm:Message {id:'x-m1', conversation_id:'x1', content:'Ana is not Pablitos.', session_id:'pablito-s3', role:'user', timestamp:datetime('2026-01-02T10:00:00Z')}), (x)-[:HAS_MESSAGE]->(xm)
            """, new { t1 = Texts[0], t2 = Texts[1], t3 = Texts[2] });
        await Seed("ana-a", "Ana", "m1"); await Seed("ana-b", "Ana", "m2");
        await _facts.UpsertAsync(new()
        { FactId = "fact-1", OwnerId = Owner, Subject = "Ana", Predicate = "called", Object = "me", Confidence = 1, SourceMessageIds = ["m3"], CreatedAtUtc = DateTimeOffset.UnixEpoch });
        await _decisions.SaveUnresolvedMentionsAsync([Record("record-1", "m3", ["ana-a", "ana-b"], ["fact-1"])], Owner);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task Seed(string id, string name, string message)
    {
        await _entities.UpsertAsync(new()
        { EntityId = id, OwnerId = Owner, Name = name, Type = "PERSON", Confidence = 1, SourceMessageIds = [message], CreatedAtUtc = DateTimeOffset.UnixEpoch });
        await Write("MATCH (e:Entity {id:$id}), (m:Message {id:$message}) MERGE (e)-[:EXTRACTED_FROM]->(m)", new { id, message });
    }

    private static UnresolvedMention Record(string id, string message, string[] candidates, string[] facts, string owner = Owner) => new()
    {
        Id = id, OwnerId = owner, Said = "Ana", SaidCanonical = "ana", SaidType = "PERSON", QuoteStart = 0, QuoteEnd = 3, Origin = "scan",
        SourceMessageIds = [message], CandidateIds = candidates, FactIds = facts, CreatedAtUtc = DateTimeOffset.UnixEpoch,
        SaidAtUtc = new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero),
    };

    private Task Write(string cypher, object? parameters = null) => _fixture.TransactionRunner.WriteAsync(async runner =>
    { await (await runner.RunAsync(cypher, parameters)).ConsumeAsync(); });

    private async Task<long> Count(string cypher, object? parameters = null) => await _fixture.TransactionRunner.ReadAsync(async runner =>
    { var cursor = await runner.RunAsync(cypher, parameters); return ValueExtensions.As<long>((await cursor.SingleAsync())["count"]); });

    private sealed class Reply(string text) : IIdentityAdjudicator
    {
        public int Asked { get; private set; }
        public Task<string?> GetDecisionAsync(IdentityAdjudicationRequest request, CancellationToken cancellationToken = default)
        { Asked++; return Task.FromResult<string?>(text); }
    }

    private HeldRecordPass Pass(IIdentityAdjudicator reader)
    {
        var configuration = IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true, HeldRecordPass = new() { Enabled = true } });
        return new HeldRecordPass(configuration, _decisions, _entities, _facts, new ReaderHeldRecordDecider(reader, configuration, TimeProvider.System),
            TimeProvider.System);
    }

    // Messages in order: m1 (1, ana-a first said), m2 (2, ana-b first said), m3 (3, the record's message). The intruder's message is not numbered.
    private const string SureSecond = """{"answers":[{"id":"R1","pick":"2","confidence":"sure"}]}""";

    [Fact]
    public async Task The_repository_lists_the_sessions_records_and_the_owners_numbered_messages_and_evidence()
    {
        await _decisions.SaveUnresolvedMentionsAsync([Record("record-x", "x-m1", ["ana-a"], [], Intruder)], Intruder);

        var records = await _decisions.ListSessionUnresolvedMentionsAsync(Owner, Session);
        var record = records.Should().ContainSingle().Subject;
        record.Id.Should().Be("record-1");
        record.CandidateIds.Should().Equal("ana-a", "ana-b");
        record.FactIds.Should().Equal("fact-1");
        record.SourceMessageIds.Should().Equal("m3");
        record.Said.Should().Be("Ana"); record.SaidType.Should().Be("PERSON");
        (await _decisions.ListSessionUnresolvedMentionsAsync(Owner, "pablito-s1")).Should().BeEmpty();

        var messages = await _decisions.ListOwnerMessagesAsync(Owner);
        messages.Select(m => (m.MessageId, m.SessionId, m.Text)).Should().Equal(
            ("m1", "pablito-s1", Texts[0]), ("m2", "pablito-s2", Texts[1]), ("m3", "pablito-s3", Texts[2]));

        var evidence = await _decisions.GetEntityEvidenceMessageIdsAsync(["ana-a", "ana-b", "missing"], Owner);
        evidence["ana-a"].Should().Equal("m1"); evidence["ana-b"].Should().Equal("m2");
        evidence.Should().NotContainKey("missing");
        (await _decisions.GetEntityEvidenceMessageIdsAsync(["ana-a"], Intruder)).Should().BeEmpty("another owner's entity is not the intruder's evidence");
    }

    [Fact]
    public async Task A_sure_pick_confirms_the_record_to_it_and_its_facts_resolve_to_it_while_the_record_stays()
    {
        var reader = new Reply(SureSecond);

        var report = await Pass(reader).RunAsync(Owner, Session);

        report.Should().Be(new HeldRecordPassReport { Asked = 1, Linked = 1 });
        var decision = (await _decisions.GetAsync(DecisionId("record-1"), Owner))!;
        decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        decision.ConfirmedEntityId.Should().Be("ana-b");
        decision.LatestReview!.Actor.Should().Be("system:held-record-pass");
        decision.LatestReview.Reason.Should().Contain("record-1").And.Contain("sure");
        decision.ObservationKey.Should().Be("held-record-pass:record-1");
        (await ResolvesTo()).Should().Equal("ana-b");
        (await RecalledEntities("fact-1")).Should().Equal("ana-b");
        (await Count("MATCH (u:UnresolvedMention {id:'record-1'}) RETURN count(u) AS count")).Should().Be(1, "the record stays: it is the proof");
        (await Count("MATCH (:Fact {id:'fact-1'})-[:HAS_UNRESOLVED_MENTION]->(:UnresolvedMention {id:'record-1'}) RETURN count(*) AS count")).Should().Be(1);
    }

    [Fact]
    public async Task The_store_report_shows_the_pass_link_as_it_shows_a_mention_linked_at_the_turn()
    {
        await Pass(new Reply(SureSecond)).RunAsync(Owner, Session);

        // The decisions and bindings the scenario tool's identity snapshot writes to report.json (GraphMemory.IdentitySnapshotAsync),
        // read as the scorer reads them: the decision's status, confirmed identity, observation and the sources it quotes.
        var decisions = await Rows("MATCH (d:IdentityDecision {owner_id:$owner}) RETURN d.identity_record_json AS record ORDER BY d.id");
        var json = decisions.Select(row => JsonDocument.Parse(global::Neo4j.Driver.ValueExtensions.As<string>(row["record"])).RootElement).ToArray();
        var linked = json.Should().ContainSingle().Subject;
        linked.GetProperty("Status").GetInt32().Should().Be(0, "Confirmed, as a mention linked at the turn");
        linked.GetProperty("ConfirmedEntityId").GetString().Should().Be("ana-b");
        linked.GetProperty("Observation").GetProperty("Name").GetString().Should().Be("Ana");
        linked.GetProperty("Observation").GetProperty("Type").GetString().Should().Be("PERSON");
        var context = linked.GetProperty("Context");
        var sourceIds = context.GetProperty("SourceMessageIds").EnumerateArray().Select(id => id.GetString()).ToArray();
        sourceIds.Should().Equal(["m3"], "the identity is placed at the record's message");
        context.GetProperty("Sources").EnumerateArray().Where(s => sourceIds.Contains(s.GetProperty("SourceId").GetString()))
            .Select(s => s.GetProperty("Text").GetString()).Should().Equal(Texts[2]);

        var bindings = await Rows("""
            MATCH (f:Fact {owner_id:$owner})-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:DECIDED_BY]->(d:IdentityDecision)
            WHERE f.invalidated_at IS NULL AND b.owner_id=$owner AND d.owner_id=$owner
            OPTIONAL MATCH (b)-[:RESOLVES_TO]->(e:Entity)
            RETURN f.id AS factId,b.id AS bindingId,b.identity_fact_role AS role,
                   b.identity_observed_surface AS surface,d.id AS decisionId,e.id AS entityId
            ORDER BY factId,role,bindingId LIMIT 4097
            """);
        var binding = bindings.Should().ContainSingle().Subject;
        global::Neo4j.Driver.ValueExtensions.As<string>(binding["factId"]).Should().Be("fact-1");
        global::Neo4j.Driver.ValueExtensions.As<string>(binding["entityId"]).Should().Be("ana-b");
        global::Neo4j.Driver.ValueExtensions.As<string>(binding["surface"]).Should().Be("Ana");
        global::Neo4j.Driver.ValueExtensions.As<string>(binding["decisionId"]).Should().Be(DecisionId("record-1"));
    }

    [Fact]
    public async Task A_second_run_asks_nothing_and_writes_nothing()
    {
        await Pass(new Reply(SureSecond)).RunAsync(Owner, Session);
        var again = new Reply("""{"answers":[{"id":"R1","pick":"1","confidence":"sure"}]}""");

        var report = await Pass(again).RunAsync(Owner, Session);

        report.Should().Be(new HeldRecordPassReport { SkippedExisting = 1 });
        again.Asked.Should().Be(0);
        (await Count("MATCH (d:IdentityDecision {owner_id:'pablito'}) RETURN count(d) AS count")).Should().Be(1);
        (await ResolvesTo()).Should().Equal("ana-b");
    }

    [Theory]
    [InlineData("""{"answers":[{"id":"R1","pick":"2","confidence":"unsure"}]}""")]
    [InlineData("""{"answers":[{"id":"R1","pick":"none","confidence":"sure"}]}""")]
    [InlineData("""{"answers":[{"id":"R1","pick":"cannot tell","confidence":"unsure"}]}""")]
    [InlineData("""{"answers":[{"id":"R1","pick":"7","confidence":"sure"}]}""")]
    [InlineData("not json")]
    public async Task Anything_short_of_a_sure_listed_pick_leaves_the_record_held_and_the_store_unchanged(string reply)
    {
        var report = await Pass(new Reply(reply)).RunAsync(Owner, Session);

        report.Linked.Should().Be(0);
        report.Asked.Should().Be(1);
        (await Count("MATCH (d:IdentityDecision) RETURN count(d) AS count")).Should().Be(0);
        (await Count("MATCH (b:IdentityFactBinding) RETURN count(b) AS count")).Should().Be(0);
        (await Count("MATCH (u:UnresolvedMention {id:'record-1'}) RETURN count(u) AS count")).Should().Be(1);
    }

    [Fact]
    public async Task Another_owners_record_is_untouched_and_never_asked()
    {
        await _decisions.SaveUnresolvedMentionsAsync([Record("record-x", "x-m1", ["ana-a"], [], Intruder)], Intruder);
        var reader = new Reply(SureSecond);

        await Pass(reader).RunAsync(Owner, Session);

        reader.Asked.Should().Be(1, "only the owner's record is asked");
        (await Count("MATCH (d:IdentityDecision {owner_id:'intruder'}) RETURN count(d) AS count")).Should().Be(0);
        (await Count("MATCH (u:UnresolvedMention {id:'record-x', owner_id:'intruder'}) RETURN count(u) AS count")).Should().Be(1);
        var asIntruder = await Pass(new Reply(SureSecond)).RunAsync(Intruder, Session);
        asIntruder.Linked.Should().Be(0, "the intruder's candidate is not the intruder's entity");
        (await Count("MATCH (d:IdentityDecision {owner_id:'intruder'}) RETURN count(d) AS count")).Should().Be(0);
    }

    private static string DecisionId(string recordId) => "held-record-pass-decision-" +
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(recordId))).ToLowerInvariant()[..32];

    private async Task<List<IRecord>> Rows(string cypher) => await _fixture.TransactionRunner.ReadAsync(async runner =>
        (await (await runner.RunAsync(cypher, new { owner = Owner })).ToListAsync()).ToList());

    private async Task<List<string>> ResolvesTo() => await _fixture.TransactionRunner.ReadAsync(async runner =>
        (await (await runner.RunAsync("""
            MATCH (:Fact {id:'fact-1'})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)-[:RESOLVES_TO]->(e:Entity)
            RETURN e.id AS id ORDER BY id
            """)).ToListAsync()).Select(row => ValueExtensions.As<string>(row["id"])).ToList());

    private async Task<List<string>> RecalledEntities(string factId) =>
        (await ((IFactRepository)_facts).GetRecalledItemEntitiesAsync([factId], [], MemoryScope.For(Owner, false)))
            .Select(item => item.Entity.EntityId).Distinct().Order(StringComparer.Ordinal).ToList();
}
