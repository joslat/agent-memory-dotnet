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
/// Identity questions on Neo4j (F07, the user route, minimal; design 53, section 6.7): two Annas. The first (the sister) is stored; the
/// second (from work) is said in two later sessions and each mention is held, with a fact naming her. The owner's answer is recorded as
/// the owner's review (rank 5): same person binds her fact to the stored Anna; someone else makes her a person of her own with her fact
/// bound, and a later question offers that new person, so the second session joins her (one new person, not two). With proof records
/// and the lower-rank refusal on, a model review (rank 2) cannot undo either answer; a retried answer applies nothing. No model call.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class IdentityQuestionsIntegrationTests : IAsyncLifetime
{
    private const string Owner = "pablito";
    private const string ModelActor = "system:held-record-pass";
    private static readonly string[] Texts = ["Anna is my sister.", "Anna from work called me.", "Anna from work sent the report."];

    private readonly Neo4jIntegrationFixture _fixture;
    private readonly Neo4jIdentityDecisionRepository _decisions;
    private readonly Neo4jEntityRepository _entities;
    private readonly Neo4jFactRepository _facts;

    public IdentityQuestionsIntegrationTests(Neo4jIntegrationFixture fixture)
    {
        _fixture = fixture;
        var options = new Neo4jOptions(); options.Extensions.Add("identity-evidence");
        var identity = new IdentityResolutionOptions { Enabled = true };
        identity.Proof.Enabled = true; identity.Proof.RefuseLowerRank = true;
        _decisions = new(fixture.TransactionRunner, Options.Create(options), TimeProvider.System, Options.Create(identity));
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
                   (m3:Message {id:'m3', conversation_id:'c3', content:$t3, session_id:'pablito-s3', role:'user', timestamp:datetime('2026-01-15T10:00:00Z')}), (e)-[:HAS_MESSAGE]->(m3)
            """, new { t1 = Texts[0], t2 = Texts[1], t3 = Texts[2] });
        await _entities.UpsertAsync(new()
        { EntityId = "anna-a", OwnerId = Owner, Name = "Anna", Type = "PERSON", Confidence = 1, SourceMessageIds = ["m1"], CreatedAtUtc = DateTimeOffset.UnixEpoch });
        await Write("MATCH (e:Entity {id:'anna-a'}), (m:Message {id:'m1'}) MERGE (e)-[:EXTRACTED_FROM]->(m)");
        // Two facts with two triples: the fact store merges facts of one triple into one.
        foreach (var (fact, message, what) in new[] { ("fact-2", "m2", "called me"), ("fact-3", "m3", "sent the report") })
            await _facts.UpsertAsync(new()
            { FactId = fact, OwnerId = Owner, Subject = "Anna", Predicate = "did", Object = what, Confidence = 1, SourceMessageIds = [message], CreatedAtUtc = DateTimeOffset.UnixEpoch });
        await _decisions.SaveUnresolvedMentionsAsync([Record("record-2", "m2", "fact-2", 8), Record("record-3", "m3", "fact-3", 15)], Owner);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static UnresolvedMention Record(string id, string message, string fact, int day) => new()
    {
        Id = id, OwnerId = Owner, Said = "Anna", SaidCanonical = "anna", SaidType = "PERSON", QuoteStart = 0, QuoteEnd = 4, Origin = "scan",
        SourceMessageIds = [message], CandidateIds = ["anna-a"], FactIds = [fact], CreatedAtUtc = DateTimeOffset.UnixEpoch,
        SaidAtUtc = new DateTimeOffset(2026, 1, day, 10, 0, 0, TimeSpan.Zero),
    };

    private IdentityQuestions Questions() =>
        new(IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true }), _decisions, _entities, _facts, TimeProvider.System);

    private async Task<IdentityQuestion> Asked(string session) =>
        (await Questions().ListOpenAsync(Owner)).Should().ContainSingle(q => q.SessionId == session).Subject;

    private static IdentityAnswer Answer(IdentityQuestion question, IdentityAnswerKind kind, string? entityId = null, string operation = "answer-1") =>
        new() { QuestionId = question.QuestionId, Kind = kind, EntityId = entityId, Actor = Owner, OperationId = operation };

    [Fact]
    public async Task The_held_mentions_are_listed_as_one_question_a_session_with_the_stored_Anna_as_the_candidate()
    {
        var questions = await Questions().ListOpenAsync(Owner);

        questions.Select(q => q.SessionId).Should().BeEquivalentTo(["pablito-s2", "pablito-s3"]);
        questions[0].SessionId.Should().Be("pablito-s3", "equal facts: the later mention first");
        foreach (var question in questions)
        {
            question.Candidates.Should().ContainSingle().Which.Should().Be(new IdentityQuestionCandidate { EntityId = "anna-a", Label = "Anna" });
            question.FactsAffected.Should().Be(1);
            question.SaidForm.Should().Be("Anna");
        }
        (await Asked("pablito-s2")).HeldMentionIds.Should().Equal("record-2");
    }

    [Fact]
    public async Task Same_person_binds_her_fact_to_the_stored_Anna_by_a_rank_5_revision_a_model_cannot_undo()
    {
        var question = await Asked("pablito-s2");

        var result = await Questions().AnswerAsync(Answer(question, IdentityAnswerKind.SamePerson, "anna-a"), Owner);

        result.Should().BeEquivalentTo(new IdentityAnswerResult { Applied = 1, FactsBound = 1, EntityId = "anna-a" });
        var decision = (await _decisions.GetAsync(HeldRecordLink.DecisionId("record-2"), Owner))!;
        decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        decision.ConfirmedEntityId.Should().Be("anna-a");
        decision.LatestReview!.Actor.Should().Be(Owner);
        (await ResolvesTo("fact-2")).Should().Equal("anna-a");
        (await LatestRank(decision.DecisionId)).Should().Be(5, "the owner's own answer is the user's rank");
        (await Count("MATCH (u:UnresolvedMention {id:'record-2', identity_answer:'user_linked', identity_answer_by:'user'}) RETURN count(u) AS count")).Should().Be(1);

        var model = await _decisions.ReviewAsync(new()
        {
            DecisionId = decision.DecisionId, OperationId = "model-revoke", ExpectedVersion = decision.Version, Action = IdentityReviewAction.Revoke,
            Actor = ModelActor, Reason = "model",
        }, Owner);

        model.RefusedCode.Should().Be("authority_rank");
        (await _decisions.GetAsync(decision.DecisionId, Owner))!.ConfirmedEntityId.Should().Be("anna-a");
        (await ResolvesTo("fact-2")).Should().Equal("anna-a");
    }

    [Fact]
    public async Task Someone_else_makes_her_a_person_of_her_own_with_her_fact_bound_and_a_model_cannot_undo_it()
    {
        var question = await Asked("pablito-s2");

        var result = await Questions().AnswerAsync(Answer(question, IdentityAnswerKind.SomeoneElse), Owner);

        var person = HeldRecordLink.ObservationId("record-2");
        result.Should().BeEquivalentTo(new IdentityAnswerResult { Applied = 1, FactsBound = 1, EntityId = person });
        var decision = (await _decisions.GetAsync(HeldRecordLink.DecisionId("record-2"), Owner))!;
        decision.Status.Should().Be(IdentityDecisionKind.New, "the owner rejected the stored Anna: she is someone else");
        decision.LatestReview!.Actor.Should().Be(Owner);
        decision.LatestReview.Action.Should().Be(IdentityReviewAction.Reject);
        (await ResolvesTo("fact-2")).Should().Equal(person);
        (await LatestRank(decision.DecisionId)).Should().Be(5);
        (await Count("MATCH (e:Entity {id:$id, owner_id:'pablito', type:'PERSON'}) RETURN count(e) AS count", new { id = person })).Should().Be(1);

        var model = await _decisions.ReviewAsync(new()
        {
            DecisionId = decision.DecisionId, OperationId = "model-confirm", ExpectedVersion = decision.Version, Action = IdentityReviewAction.Confirm,
            CandidateEntityId = "anna-a", Actor = ModelActor, Reason = "model",
        }, Owner);

        model.RefusedCode.Should().Be("authority_rank", "a model (rank 2) may not join her back to the sister against the owner (rank 5)");
        (await ResolvesTo("fact-2")).Should().Equal(person);
    }

    [Fact]
    public async Task A_retried_answer_applies_nothing()
    {
        var question = await Asked("pablito-s2");
        (await Questions().AnswerAsync(Answer(question, IdentityAnswerKind.SomeoneElse), Owner)).Applied.Should().Be(1);
        var revisions = await Count("MATCH (:IdentityDecision)-[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision) RETURN count(v) AS count");
        var decisions = await Count("MATCH (d:IdentityDecision) RETURN count(d) AS count");

        var retried = await Questions().AnswerAsync(Answer(question, IdentityAnswerKind.SomeoneElse), Owner);

        retried.Applied.Should().Be(0);
        retried.AlreadyApplied.Should().Be(1);
        retried.Refused.Should().Be(0);
        (await Count("MATCH (:IdentityDecision)-[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision) RETURN count(v) AS count")).Should().Be(revisions);
        (await Count("MATCH (d:IdentityDecision) RETURN count(d) AS count")).Should().Be(decisions);
        (await Count("MATCH (u:UnresolvedMention {id:'record-2'}) RETURN u.identity_answer_count AS count")).Should().Be(1);
    }

    [Fact]
    public async Task Someone_else_then_a_relisted_same_person_makes_one_new_person_holding_both_facts()
    {
        // F07 amendment: the second Anna held in two sessions. Both questions are listed with the sister as the only candidate.
        var later = await Asked("pablito-s3");
        var first = await Asked("pablito-s2");

        var split = await Questions().AnswerAsync(Answer(first, IdentityAnswerKind.SomeoneElse), Owner);
        var person = split.EntityId!;
        var stale = await Questions().AnswerAsync(Answer(later, IdentityAnswerKind.SomeoneElse, operation: "answer-2"), Owner);
        var relisted = await Asked("pablito-s3");
        var joined = await Questions().AnswerAsync(Answer(relisted, IdentityAnswerKind.SamePerson, person, operation: "answer-3"), Owner);

        stale.RefusedCodes.Should().Equal("question_changed");
        stale.Applied.Should().Be(0);
        relisted.QuestionId.Should().NotBe(later.QuestionId, "a new candidate changes the question");
        relisted.Candidates.Select(c => c.EntityId).Should().BeEquivalentTo(["anna-a", person]);
        joined.Applied.Should().Be(1);
        joined.EntityId.Should().Be(person);
        (await ResolvesTo("fact-2")).Should().Equal(person);
        (await ResolvesTo("fact-3")).Should().Equal(person);
        (await _decisions.ListLivePeopleAsync(Owner, [], ["anna"])).Select(p => p.EntityId).Should().BeEquivalentTo(["anna-a", person],
            "one new person, not two");
        (await Questions().ListOpenAsync(Owner)).Should().BeEmpty();
        (await LatestRank(HeldRecordLink.DecisionId("record-3"))).Should().Be(5);
    }

    [Fact]
    public async Task An_answer_not_by_the_owner_changes_nothing()
    {
        var question = await Asked("pablito-s2");

        var result = await Questions().AnswerAsync(Answer(question, IdentityAnswerKind.SamePerson, "anna-a") with { Actor = ModelActor }, Owner);

        result.RefusedCodes.Should().Equal("actor_not_owner");
        (await Count("MATCH (d:IdentityDecision) RETURN count(d) AS count")).Should().Be(0);
        (await Questions().ListOpenAsync(Owner)).Should().HaveCount(2);
    }

    private Task Write(string cypher, object? parameters = null) => _fixture.TransactionRunner.WriteAsync(async runner =>
    { await (await runner.RunAsync(cypher, parameters)).ConsumeAsync(); });

    private async Task<long> Count(string cypher, object? parameters = null) => await _fixture.TransactionRunner.ReadAsync(async runner =>
    { var cursor = await runner.RunAsync(cypher, parameters); return ValueExtensions.As<long>((await cursor.SingleAsync())["count"]); });

    private async Task<long?> LatestRank(string decisionId) => await _fixture.TransactionRunner.ReadAsync(async runner =>
    {
        var cursor = await runner.RunAsync("""
            MATCH (:IdentityDecision {id:$decisionId})-[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision)
            RETURN v.authority_rank AS rank ORDER BY v.identity_revision DESC LIMIT 1
            """, new { decisionId });
        return ValueExtensions.As<long?>((await cursor.SingleAsync())["rank"]);
    });

    private async Task<List<string>> ResolvesTo(string factId) => await _fixture.TransactionRunner.ReadAsync(async runner =>
        (await (await runner.RunAsync("""
            MATCH (:Fact {id:$factId})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)-[:RESOLVES_TO]->(e:Entity)
            RETURN DISTINCT e.id AS id ORDER BY id
            """, new { factId })).ToListAsync()).Select(row => ValueExtensions.As<string>(row["id"])).ToList());
}
