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
using NSubstitute;

namespace AgentMemory.Tests.Integration.Identity;

/// <summary>
/// The whole decision record on Neo4j (design 44, phase 1; <c>IdentityResolutionOptions.WholeRecord</c>) and the held pass's W3 fix.
/// A held record keeps a CONSIDERED edge (rank, by) to each of the owner's candidates and a SAID_IN edge to each of its owner's
/// source messages, written once however often it is saved; the held-record pass writes each answer on the record and a label on
/// each edge; and a refused review leaves no pending decision and no live observation entity behind, so the record is asked again.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class WholeRecordIntegrationTests : IAsyncLifetime
{
    private const string Owner = "pablito";
    private const string Intruder = "intruder";
    private const string Session = "pablito-s3";
    private static readonly string[] Texts = ["Ana is my neighbour.", "Ana is my colleague.", "Ana called me today."];

    private readonly Neo4jIntegrationFixture _fixture;
    private readonly Neo4jIdentityDecisionRepository _decisions;
    private readonly Neo4jEntityRepository _entities;
    private readonly Neo4jFactRepository _facts;

    public WholeRecordIntegrationTests(Neo4jIntegrationFixture fixture)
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
                   (x:Conversation {id:'x1', user_id:'intruder', session_id:'intruder-s1'}),
                   (xm:Message {id:'x-m1', conversation_id:'x1', content:'Ana is not Pablitos.', session_id:'intruder-s1', role:'user', timestamp:datetime('2026-01-02T10:00:00Z')}), (x)-[:HAS_MESSAGE]->(xm)
            """, new { t1 = Texts[0], t2 = Texts[1], t3 = Texts[2] });
        await Seed("ana-a", "Ana", "m1"); await Seed("ana-b", "Ana", "m2");
        await _entities.UpsertAsync(new()
        { EntityId = "ana-x", OwnerId = Intruder, Name = "Ana", Type = "PERSON", Confidence = 1, SourceMessageIds = ["x-m1"], CreatedAtUtc = DateTimeOffset.UnixEpoch });
        await _facts.UpsertAsync(new()
        { FactId = "fact-1", OwnerId = Owner, Subject = "Ana", Predicate = "called", Object = "me", Confidence = 1, SourceMessageIds = ["m3"], CreatedAtUtc = DateTimeOffset.UnixEpoch });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task Seed(string id, string name, string message)
    {
        await _entities.UpsertAsync(new()
        { EntityId = id, OwnerId = Owner, Name = name, Type = "PERSON", Confidence = 1, SourceMessageIds = [message], CreatedAtUtc = DateTimeOffset.UnixEpoch });
        await Write("MATCH (e:Entity {id:$id}), (m:Message {id:$message}) MERGE (e)-[:EXTRACTED_FROM]->(m)", new { id, message });
    }

    private static UnresolvedMention Record(string id, string[] sources, string[] candidates, string[] facts, string owner = Owner) => new()
    {
        Id = id, OwnerId = owner, Said = "Ana", SaidCanonical = "ana", SaidType = "PERSON", QuoteStart = 0, QuoteEnd = 3, Origin = "scan",
        SourceMessageIds = sources, CandidateIds = candidates, FactIds = facts, CreatedAtUtc = DateTimeOffset.UnixEpoch,
        SaidAtUtc = new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero),
    };

    private Task Write(string cypher, object? parameters = null) => _fixture.TransactionRunner.WriteAsync(async runner =>
    { await (await runner.RunAsync(cypher, parameters)).ConsumeAsync(); });

    private async Task<long> Count(string cypher, object? parameters = null) => await _fixture.TransactionRunner.ReadAsync(async runner =>
    { var cursor = await runner.RunAsync(cypher, parameters); return ValueExtensions.As<long>((await cursor.SingleAsync())["count"]); });

    private async Task<List<IRecord>> Rows(string cypher) => await _fixture.TransactionRunner.ReadAsync(async runner =>
        (await (await runner.RunAsync(cypher)).ToListAsync()).ToList());

    private sealed class Reply(string text) : IIdentityAdjudicator
    {
        public int Asked { get; private set; }
        public Task<string?> GetDecisionAsync(IdentityAdjudicationRequest request, CancellationToken cancellationToken = default)
        { Asked++; return Task.FromResult<string?>(text); }
    }

    private const string SureSecond = """{"answers":[{"id":"R1","pick":"2","confidence":"sure"}]}""";
    private const string UnsureSecond = """{"answers":[{"id":"R1","pick":"2","confidence":"unsure"}]}""";

    private HeldRecordPass Pass(IIdentityAdjudicator reader, bool whole = true, IIdentityDecisionRepository? decisions = null, bool surePicksOnly = true)
    {
        var configuration = IdentityConfiguration.Capture(new IdentityResolutionOptions
        { Enabled = true, HeldRecordPass = new() { Enabled = true, SurePicksOnly = surePicksOnly }, WholeRecord = new() { Enabled = whole } });
        return new HeldRecordPass(configuration, decisions ?? _decisions, _entities, _facts, new ReaderHeldRecordDecider(reader, configuration, TimeProvider.System),
            TimeProvider.System);
    }

    // ── The writer's records: CONSIDERED and SAID_IN ──────────────────────────

    [Fact]
    public async Task A_record_gets_a_CONSIDERED_edge_with_its_rank_to_each_owned_candidate_and_SAID_IN_to_each_owned_message_and_none_to_another_owners()
    {
        var record = Record("record-1", ["m3", "x-m1"], ["ana-a", "ana-x", "ana-b", "ana-missing"], ["fact-1"]);

        (await _decisions.SaveUnresolvedMentionsAsync([record], Owner, default, keepWholeRecord: true)).Should().Be(1);

        var considered = await Rows("MATCH (:UnresolvedMention {id:'record-1'})-[c:CONSIDERED]->(e:Entity) RETURN e.id AS id, c.rank AS rank, c.by AS by ORDER BY c.rank");
        considered.Select(row => (ValueExtensions.As<string>(row["id"]), ValueExtensions.As<long>(row["rank"]), ValueExtensions.As<string>(row["by"])))
            .Should().Equal(("ana-a", 1L, "writer"), ("ana-b", 3L, "writer"));
        var said = await Rows("MATCH (:UnresolvedMention {id:'record-1'})-[:SAID_IN]->(m:Message) RETURN m.id AS id ORDER BY id");
        said.Select(row => ValueExtensions.As<string>(row["id"])).Should().Equal("m3");
        (await Count("MATCH (:UnresolvedMention)-[c:CONSIDERED]->(e:Entity {owner_id:'intruder'}) RETURN count(c) AS count")).Should().Be(0);
        (await Count("MATCH (:UnresolvedMention)-[s:SAID_IN]->(m:Message {id:'x-m1'}) RETURN count(s) AS count")).Should().Be(0);
        (await Count("MATCH (u:UnresolvedMention {id:'record-1'}) RETURN count(u) AS count")).Should().Be(1);
    }

    [Fact]
    public async Task Saving_the_record_again_writes_no_duplicate_edge()
    {
        var record = Record("record-1", ["m3"], ["ana-a", "ana-b"], ["fact-1"]);

        await _decisions.SaveUnresolvedMentionsAsync([record], Owner, default, keepWholeRecord: true);
        await _decisions.SaveUnresolvedMentionsAsync([record], Owner, default, keepWholeRecord: true);

        (await Count("MATCH (:UnresolvedMention {id:'record-1'})-[c:CONSIDERED]->() RETURN count(c) AS count")).Should().Be(2);
        (await Count("MATCH (:UnresolvedMention {id:'record-1'})-[s:SAID_IN]->() RETURN count(s) AS count")).Should().Be(1);
    }

    [Fact]
    public async Task A_record_that_belongs_to_another_owner_is_not_given_edges_by_this_owner()
    {
        await _decisions.SaveUnresolvedMentionsAsync([Record("record-x", ["x-m1"], ["ana-x"], [], Intruder)], Intruder, default, keepWholeRecord: true);
        var clash = Record("record-x", ["m3"], ["ana-a"], []);

        await _decisions.SaveUnresolvedMentionsAsync([clash], Owner, default, keepWholeRecord: true);

        (await Count("MATCH (:UnresolvedMention {id:'record-x'})-[c:CONSIDERED]->(e:Entity {id:'ana-a'}) RETURN count(c) AS count")).Should().Be(0);
        (await Count("MATCH (:UnresolvedMention {id:'record-x'})-[s:SAID_IN]->(:Message {id:'m3'}) RETURN count(s) AS count")).Should().Be(0);
        (await Count("MATCH (:UnresolvedMention {id:'record-x'})-[c:CONSIDERED]->(:Entity {id:'ana-x'}) RETURN count(c) AS count")).Should().Be(1);
    }

    [Fact]
    public async Task With_the_option_off_no_edge_is_written()
    {
        await _decisions.SaveUnresolvedMentionsAsync([Record("record-1", ["m3"], ["ana-a", "ana-b"], ["fact-1"])], Owner);

        (await Count("MATCH (:UnresolvedMention)-[c:CONSIDERED|SAID_IN]->() RETURN count(c) AS count")).Should().Be(0);
        (await Count("MATCH (u:UnresolvedMention {id:'record-1'}) RETURN count(u) AS count")).Should().Be(1);
    }

    // ── The held pass's answers ───────────────────────────────────────────────

    private async Task Hold(params string[] candidates) =>
        await _decisions.SaveUnresolvedMentionsAsync([Record("record-1", ["m3"], candidates, ["fact-1"])], Owner, default, keepWholeRecord: true);

    private async Task<IRecord> RecordRow() => (await Rows("""
        MATCH (u:UnresolvedMention {id:'record-1'})
        RETURN u.identity_answer AS answer, u.identity_answer_by AS by, u.identity_answer_reason AS reason, u.identity_answer_pick AS pick, u.identity_answer_count AS count
        """)).Single();

    private async Task<Dictionary<string, (string? Label, bool? Shown)>> Edges() => (await Rows(
        "MATCH (:UnresolvedMention {id:'record-1'})-[c:CONSIDERED]->(e:Entity) RETURN e.id AS id, c.label AS label, c.shown AS shown"))
        .ToDictionary(row => ValueExtensions.As<string>(row["id"]), row => (row["label"] as string, row["shown"] as bool?));

    [Fact]
    public async Task A_sure_pick_writes_linked_and_the_pick_on_the_record_and_labels_each_shown_edge()
    {
        await Hold("ana-a", "ana-b");

        var report = await Pass(new Reply(SureSecond)).RunAsync(Owner, Session);

        report.Linked.Should().Be(1);
        var row = await RecordRow();
        ValueExtensions.As<string>(row["answer"]).Should().Be("linked");
        ValueExtensions.As<string>(row["by"]).Should().Be("held-pass");
        ValueExtensions.As<string>(row["pick"]).Should().Be("ana-b");
        ValueExtensions.As<string>(row["reason"]).Should().Contain("sure");
        ValueExtensions.As<long>(row["count"]).Should().Be(1);
        var edges = await Edges();
        edges["ana-b"].Should().Be(("picked: sure", true));
        edges["ana-a"].Should().Be(("not picked", true));
    }

    [Fact]
    public async Task An_unsure_pick_with_sure_only_off_is_linked_and_labelled_unsure()
    {
        await Hold("ana-a", "ana-b");

        var report = await Pass(new Reply(UnsureSecond), surePicksOnly: false).RunAsync(Owner, Session);

        report.Linked.Should().Be(1);
        (await Edges())["ana-b"].Should().Be(("picked: unsure", true));
    }

    [Fact]
    public async Task An_unsure_answer_keeps_the_leaning_pick_on_the_record_and_links_nothing()
    {
        // 946d793a: the whole record keeps the reader's leaning pick on an unsure answer; the pass never links on it.
        await Hold("ana-a", "ana-b");

        var report = await Pass(new Reply("""{"answers":[{"id":"R1","pick":"2","confidence":"unsure"}]}""")).RunAsync(Owner, Session);

        report.Linked.Should().Be(0);
        report.Unsure.Should().Be(1);
        var row = await RecordRow();
        ValueExtensions.As<string>(row["answer"]).Should().Be("unsure");
        ValueExtensions.As<string>(row["pick"]).Should().Be("ana-b");
        var edges = await Edges();
        edges["ana-b"].Should().Be(("picked: unsure", true));
        edges.Where(edge => edge.Key != "ana-b").Select(edge => edge.Value).Should().OnlyContain(edge => edge.Label == "not picked" && edge.Shown == true);
    }

    [Theory]
    [InlineData("""{"answers":[{"id":"R1","pick":"none","confidence":"sure"}]}""", "none")]
    [InlineData("""{"answers":[{"id":"R1","pick":"cannot tell","confidence":"unsure"}]}""", "cannot tell")]
    [InlineData("""{"answers":[{"id":"R1","pick":"7","confidence":"sure"}]}""", "off list")]
    [InlineData("not json", "reader failed")]
    public async Task Every_unlinked_answer_is_written_with_no_pick_and_every_shown_edge_not_picked(string reply, string answer)
    {
        await Hold("ana-a", "ana-b");

        await Pass(new Reply(reply)).RunAsync(Owner, Session);

        var row = await RecordRow();
        ValueExtensions.As<string>(row["answer"]).Should().Be(answer);
        ValueExtensions.As<string>(row["by"]).Should().Be("held-pass");
        row["pick"].Should().BeNull();
        ValueExtensions.As<long>(row["count"]).Should().Be(1);
        (await Edges()).Values.Should().OnlyContain(edge => edge.Label == "not picked" && edge.Shown == true);
    }

    [Fact]
    public async Task A_candidate_the_pass_filtered_out_keeps_its_edge_with_shown_false_and_no_label()
    {
        await Seed("ana-late", "Ana", "m3"); // first said at the record's own message: not a candidate for it
        await Hold("ana-a", "ana-late", "ana-b");

        await Pass(new Reply(SureSecond)).RunAsync(Owner, Session);

        var edges = await Edges();
        edges.Should().HaveCount(3);
        edges["ana-late"].Should().Be(((string?)null, (bool?)false));
        edges["ana-b"].Should().Be(("picked: sure", true));
    }

    [Fact]
    public async Task Asking_again_counts_each_answer_and_keeps_the_latest()
    {
        await Hold("ana-a", "ana-b");

        await Pass(new Reply(UnsureSecond)).RunAsync(Owner, Session);
        await Pass(new Reply("""{"answers":[{"id":"R1","pick":"none","confidence":"sure"}]}""")).RunAsync(Owner, Session);

        var row = await RecordRow();
        ValueExtensions.As<string>(row["answer"]).Should().Be("none");
        ValueExtensions.As<long>(row["count"]).Should().Be(2);
        (await Count("MATCH (:UnresolvedMention {id:'record-1'})-[c:CONSIDERED]->() RETURN count(c) AS count")).Should().Be(2);
    }

    [Fact]
    public async Task With_the_option_off_the_pass_writes_no_answer_and_no_label()
    {
        await _decisions.SaveUnresolvedMentionsAsync([Record("record-1", ["m3"], ["ana-a", "ana-b"], ["fact-1"])], Owner);

        await Pass(new Reply(SureSecond), whole: false).RunAsync(Owner, Session);

        (await RecordRow())["answer"].Should().BeNull();
        (await Count("MATCH (u:UnresolvedMention) WHERE u.identity_answer_count IS NOT NULL OR u.identity_answer_by IS NOT NULL RETURN count(u) AS count")).Should().Be(0);
        (await Count("MATCH ()-[c:CONSIDERED]->() RETURN count(c) AS count")).Should().Be(0);
        (await Count("MATCH (d:IdentityDecision {owner_id:'pablito'}) RETURN count(d) AS count")).Should().Be(1, "the link itself is unchanged");
    }

    [Fact]
    public async Task Another_owners_record_is_not_given_an_answer()
    {
        await _decisions.SaveUnresolvedMentionsAsync([Record("record-1", ["x-m1"], ["ana-x"], [], Intruder)], Intruder, default, keepWholeRecord: true);

        await _decisions.RecordHeldRecordAnswerAsync(Owner, "record-1", "linked", "x", "ana-x", new Dictionary<string, string> { ["ana-x"] = "picked: sure" });

        (await Count("MATCH (u:UnresolvedMention {id:'record-1'}) WHERE u.identity_answer IS NOT NULL RETURN count(u) AS count")).Should().Be(0);
        (await Count("MATCH (:UnresolvedMention {id:'record-1'})-[c:CONSIDERED]->() WHERE c.label IS NOT NULL OR c.shown IS NOT NULL RETURN count(c) AS count")).Should().Be(0);
    }

    // ── W3: a refused review leaves nothing behind ────────────────────────────

    private IIdentityDecisionRepository RefusingReview(Func<Exception> refusal)
    {
        var real = (IIdentityDecisionRepository)_decisions;
        var forward = Substitute.For<IIdentityDecisionRepository>();
        forward.SupportsHeldRecordPass.Returns(true);
        forward.ListSessionUnresolvedMentionsAsync(default!, default!, default).ReturnsForAnyArgs(call => real.ListSessionUnresolvedMentionsAsync(call.ArgAt<string>(0), call.ArgAt<string>(1), call.ArgAt<CancellationToken>(2)));
        forward.ListOwnerMessagesAsync(default!, default).ReturnsForAnyArgs(call => real.ListOwnerMessagesAsync(call.ArgAt<string>(0), call.ArgAt<CancellationToken>(1)));
        forward.GetEntityEvidenceMessageIdsAsync(default!, default!, default).ReturnsForAnyArgs(call => real.GetEntityEvidenceMessageIdsAsync(call.ArgAt<IReadOnlyCollection<string>>(0), call.ArgAt<string>(1), call.ArgAt<CancellationToken>(2)));
        forward.GetAsync(default!, default, default).ReturnsForAnyArgs(call => real.GetAsync(call.ArgAt<string>(0), call.ArgAt<string?>(1), call.ArgAt<CancellationToken>(2)));
        forward.SaveAsync(default!, default, default).ReturnsForAnyArgs(call => real.SaveAsync(call.ArgAt<IdentityDecisionWrite>(0), call.ArgAt<string?>(1), call.ArgAt<CancellationToken>(2)));
        forward.WithdrawPendingDecisionAsync(default!, default!, default!, default).ReturnsForAnyArgs(call => real.WithdrawPendingDecisionAsync(call.ArgAt<string>(0), call.ArgAt<string>(1), call.ArgAt<string>(2), call.ArgAt<CancellationToken>(3)));
        forward.RecordHeldRecordAnswerAsync(default!, default!, default!, default, default, default!, default).ReturnsForAnyArgs(call => real.RecordHeldRecordAnswerAsync(call.ArgAt<string>(0), call.ArgAt<string>(1), call.ArgAt<string>(2), call.ArgAt<string?>(3), call.ArgAt<string?>(4), call.ArgAt<IReadOnlyDictionary<string, string>>(5), call.ArgAt<CancellationToken>(6)));
        forward.ReviewAsync(default!, default, default, default).ReturnsForAnyArgs<Task<IdentityReviewResult>>(_ => throw refusal());
        return forward;
    }

    private async Task AssertNothingPendingIsLeft()
    {
        (await Count("MATCH (d:IdentityDecision) RETURN count(d) AS count")).Should().Be(0);
        (await Count("MATCH (r:IdentityDecisionRevision) RETURN count(r) AS count")).Should().Be(0);
        (await Count("MATCH (b:IdentityFactBinding) RETURN count(b) AS count")).Should().Be(0);
        (await Count("MATCH ()-[p:POSSIBLE_SAME_AS]->() RETURN count(p) AS count")).Should().Be(0);
        (await Count("MATCH (o:Entity) WHERE o.identity_observation_key STARTS WITH 'held-record-pass:' AND o.invalidated_at IS NULL RETURN count(o) AS count")).Should().Be(0);
        (await Count("MATCH (o:Entity) WHERE o.identity_observation_key STARTS WITH 'held-record-pass:' RETURN count(o) AS count")).Should().Be(1, "retired, not deleted");
        (await Count("MATCH (u:UnresolvedMention {id:'record-1'}) RETURN count(u) AS count")).Should().Be(1, "the record stays");
        (await Count("MATCH (e:Entity) WHERE e.id IN ['ana-a','ana-b'] AND e.invalidated_at IS NULL RETURN count(e) AS count")).Should().Be(2, "the candidates are untouched");
    }

    [Theory]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(ArgumentException))]
    public async Task A_refused_review_leaves_no_pending_decision_and_no_live_observation_and_the_next_run_asks_the_record_again(Type refusal)
    {
        await Hold("ana-a", "ana-b");
        var reader = new Reply(SureSecond);

        var first = await Pass(reader, decisions: RefusingReview(() => (Exception)Activator.CreateInstance(refusal, "vetoed")!)).RunAsync(Owner, Session);

        first.Should().Be(new HeldRecordPassReport { Asked = 1, Refused = 1 });
        await AssertNothingPendingIsLeft();
        ValueExtensions.As<string>((await RecordRow())["answer"]).Should().Be("refused");

        var second = await Pass(reader).RunAsync(Owner, Session);

        reader.Asked.Should().Be(2, "the record was asked again");
        second.Should().Be(new HeldRecordPassReport { Asked = 1, Linked = 1 });
        var decision = (await _decisions.GetAsync("held-record-pass-decision-" +
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("record-1"))).ToLowerInvariant()[..32], Owner))!;
        decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        decision.ConfirmedEntityId.Should().Be("ana-b");
        ValueExtensions.As<long>((await RecordRow())["count"]).Should().Be(2);
    }

    [Fact]
    public async Task An_unexpected_failure_of_the_review_is_a_refusal_the_pass_survives_and_withdraws_the_same_way()
    {
        await Hold("ana-a", "ana-b");

        var report = await Pass(new Reply(SureSecond), decisions: RefusingReview(() => new TimeoutException("the store timed out"))).RunAsync(Owner, Session);

        report.Should().Be(new HeldRecordPassReport { Asked = 1, Refused = 1 });
        await AssertNothingPendingIsLeft();
    }

    [Fact]
    public async Task Withdrawing_never_touches_a_confirmed_decision_or_another_owners()
    {
        await Hold("ana-a", "ana-b");
        await Pass(new Reply(SureSecond)).RunAsync(Owner, Session);
        var id = "held-record-pass-decision-" +
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("record-1"))).ToLowerInvariant()[..32];
        var observation = (await _decisions.GetAsync(id, Owner))!.Observation.EntityId;

        (await _decisions.WithdrawPendingDecisionAsync(id, observation, Intruder)).Should().BeFalse();
        (await _decisions.WithdrawPendingDecisionAsync(id, observation, Owner)).Should().BeFalse("it is Confirmed, not Pending");

        (await _decisions.GetAsync(id, Owner))!.Status.Should().Be(IdentityDecisionKind.Confirmed);
        (await Count("MATCH (b:IdentityFactBinding) RETURN count(b) AS count")).Should().Be(1);
    }
}
