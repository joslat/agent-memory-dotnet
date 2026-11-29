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
using NSubstitute;

namespace AgentMemory.Tests.Integration.Services;

/// <summary>
/// IBP-6 on Neo4j: an open proposal left uncertain is settled once its candidate gathered a turn the decision was not
/// offered, through the review queue and the review path, and recorded as the settlement's review.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class IdentityProposalSettlementIntegrationTests(Neo4jIntegrationFixture fixture) : IAsyncLifetime
{
    private const string Owner = "ines";
    private static readonly MemoryScope Scope = MemoryScope.For(Owner, false);
    private static readonly (string Id, string Text)[] Turns =
    [
        ("turn-1", "My brother Marco fixes roofs for a living."),
        ("turn-2", "Marco called about the leak over the kitchen."),
        ("turn-3", "Marco, my brother, finished our roof today."),
    ];

    public async Task InitializeAsync()
    {
        await fixture.CleanDatabaseAsync();
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Schema/Migrations/ext/identity-evidence"), "*.cypher").Order())
            foreach (var statement in (await File.ReadAllTextAsync(file)).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
        await fixture.TransactionRunner.WriteAsync(async runner =>
        {
            await runner.RunAsync("CREATE (:Conversation {id:'conversation', user_id:$owner})", new { owner = Owner });
            foreach (var (id, text) in Turns)
                await runner.RunAsync("MATCH (c:Conversation {id:'conversation'}) CREATE (m:Message {id:$id, conversation_id:'conversation', " +
                    "content:$text, session_id:'scenario', user_id:$owner}), (c)-[:HAS_MESSAGE]->(m)", new { id, text, owner = Owner });
        });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>"same" only once turn 3 is offered, for the candidate first stored from turn 1; "uncertain" otherwise.</summary>
    private static IIdentityAdjudicator Adjudicator(List<string> asked)
    {
        var model = Substitute.For<IIdentityAdjudicator>();
        model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var data = call.Arg<IdentityAdjudicationRequest>().DataJson;
            asked.Add(data);
            using var document = JsonDocument.Parse(data);
            var offered = document.RootElement.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("SourceId").GetString()).ToList();
            var first = document.RootElement.GetProperty("candidates").EnumerateArray()
                .FirstOrDefault(c => c.GetProperty("sourceIds").EnumerateArray().Any(s => s.GetString() == "turn-1"));
            if (!offered.Contains("turn-3") || first.ValueKind != JsonValueKind.Object)
                return "{\"decision\":\"uncertain\",\"candidateId\":null,\"evidence\":[]}";
            return JsonSerializer.Serialize(new { decision = "same", candidateId = first.GetProperty("id").GetString(),
                evidence = new[] { new { sourceId = "turn-3", quote = "Marco, my brother" }, new { sourceId = "turn-1", quote = "My brother Marco" } } });
        });
        return model;
    }

    private ServiceProvider Host(IIdentityAdjudicator adjudicator)
    {
        var services = new ServiceCollection(); services.AddLogging();
        services.AddSingleton<INeo4jTransactionRunner>(fixture.TransactionRunner);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new float[] { 1, 0, 0, 0 });
        services.AddSingleton(embeddings);
        services.AddAgentMemoryCore(_ => { });
        services.Configure<MemoryOptions>(options =>
        {
            options.WorkingMemory.Enabled = false;
            options.Extraction.CanonicalFactSubjects = true;
            options.Extraction.LinkFactsToEntities = true;
            options.Extraction.DeduplicateWithinExtraction = true;
        });
        services.Configure<IdentityResolutionOptions>(options =>
        { options.Enabled = true; options.MaxAdjudicationsPerIngestion = 2; options.ApplyConversationalPolicies(); });
        services.AddSingleton(adjudicator);
        services.AddNeo4jAgentMemory(options =>
        { options.Uri = "bolt://unused.test:7687"; options.Username = "unused"; options.Password = "unused"; options.Extensions.Add("identity-evidence"); });
        return services.BuildServiceProvider();
    }

    private static async Task Ingest(IServiceProvider services, int turn, string predicate, string value)
    {
        var (id, text) = Turns[turn - 1];
        var message = new Message { MessageId = id, ConversationId = "conversation", SessionId = "scenario", Role = "user", Content = text,
            TimestampUtc = DateTimeOffset.Parse("2026-11-09T12:00:00Z").AddHours(turn) };
        var input = new UnifiedExtractionResult
        {
            Entities = [new ExtractedEntity { Name = "Marco", Type = "PERSON", Confidence = 1 }],
            Facts = [new ExtractedFact { Subject = "Marco", Predicate = predicate, Object = value, Confidence = 1 }]
        };
        var staged = await services.GetRequiredService<IExtractionStage>().ProcessUnifiedAsync([message], input, ExtractionTypes.All, Scope);
        await services.GetRequiredService<IPersistenceStage>().PersistAsync(staged, Owner);
    }

    [Fact]
    public async Task An_uncertain_proposal_is_settled_once_its_candidate_gathered_a_turn_it_was_not_offered()
    {
        var asked = new List<string>();
        using var host = Host(Adjudicator(asked)); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, 1, "fixes", "roofs");
        await Ingest(services, 2, "called about", "the kitchen leak");
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var open = (await decisions.ListPendingAsync(Owner, 10)).Should().ContainSingle("precondition: turn 2's Marco was left uncertain").Subject;
        await Ingest(services, 3, "finished", "our roof");
        (await decisions.ListPendingAsync(Owner, 10)).Should().ContainSingle("precondition: turn 3's Marco was confirmed at its write");
        var settler = services.GetRequiredService<IIdentityProposalSettler>();
        var calls = asked.Count;

        var report = await settler.SettleAsync(new() { OwnerId = Owner, MaxAdjudications = 4 });

        report.Unavailable.Should().BeNull();
        report.Items.Should().ContainSingle().Which.Outcome.Should().Be(IdentitySettlementOutcome.Confirmed);
        report.Calls.Should().Be(1);
        asked.Should().HaveCount(calls + 1);
        var settled = await decisions.GetAsync(open.DecisionId, Owner);
        settled!.Status.Should().Be(IdentityDecisionKind.Confirmed);
        settled.ConfirmedEntityId.Should().Be(report.Items[0].CandidateEntityId).And.NotBe(open.Observation.EntityId);
        settled.LatestReview!.Actor.Should().Be("agent-memory:settle");
        settled.LatestReview.Action.Should().Be(IdentityReviewAction.Confirm);
        (await decisions.ListPendingAsync(Owner, 10)).Should().BeEmpty();

        // Asked again, the pass leaves what a review touched, and the queue is empty anyway: no call.
        var again = await settler.SettleAsync(new() { OwnerId = Owner, MaxAdjudications = 4 });
        again.Items.Should().BeEmpty();
        again.Calls.Should().Be(0);
    }

    [Fact]
    public async Task With_nothing_gathered_since_the_proposal_is_left_without_a_call()
    {
        var asked = new List<string>();
        using var host = Host(Adjudicator(asked)); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, 1, "fixes", "roofs");
        await Ingest(services, 2, "called about", "the kitchen leak");
        var calls = asked.Count;

        var report = await services.GetRequiredService<IIdentityProposalSettler>().SettleAsync(new() { OwnerId = Owner });

        report.Items.Should().ContainSingle().Which.Outcome.Should().Be(IdentitySettlementOutcome.NoNewEvidence);
        asked.Should().HaveCount(calls);
    }
}
