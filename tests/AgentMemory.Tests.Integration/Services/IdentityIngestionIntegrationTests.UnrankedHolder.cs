using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData("Which equipment does Drew Wyatt's sister repair?")]
    [InlineData("What has the sister of Drew Wyatt been repairing?")]
    [InlineData("Tell me about Drew Wyatt’s sister and repairs.")]
    [InlineData("What does Drew Wyatt's sister fix?")]
    [InlineData("What does Drew Wyatt's sister draw?")]
    [InlineData("What does Drew Wyatt's sister repair?")]
    public async Task Unranked_role_does_not_admit_a_pending_namesake_activity(string question)
    {
        const string first = "Drew Wyatt's sister Alma Park draws portraits.";
        const string later = "A different Alma Park repairs radios.";
        await SaveInitialMessages(first, later);
        await using var host = FirstObservationHost("Alma Park", [
            ObserveName("Drew Wyatt"), ObserveName("Alma Park"),
            ObserveFact("Drew Wyatt | sister | Alma Park", first),
            ObserveFact("Alma Park | draws | portraits", first)
        ], later);
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var store = services.GetRequiredService<IFactRepository>();
        var intro = await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope);
        await save.PersistAsync(intro, Scope.OwnerId);
        var second = InitialTurn(later) with { MessageId = "turn-2", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var other = await stage.ExtractAsync([second], ExtractionTypes.All, Scope);
        await save.PersistAsync(other, Scope.OwnerId);
        var decision = other.IdentityPlans.Single(p => p.Decision.Observation.Name == "Alma Park").Decision;
        (await StoredDecisions()).Single(d => d.DecisionId == decision.DecisionId).Status.Should().Be(IdentityDecisionKind.Pending);
        var original = (await store.FindByTripleAsync("Alma Park", "draws", "portraits", Scope))!;
        var unrelated = (await store.FindByTripleAsync("Alma Park", "repairs", "radios", Scope))!;

        async Task<RecallResult> Ask(bool verify, int slots = 2)
        {
            await using var read = host.CreateAsyncScope();
            return await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "scenario", Query = question, Question = question,
                QueryEmbedding = [0, 1, 0, 0],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = verify,
                    VerifyReviewedPersonActions = true, CompleteRankedPersonPair = true,
                    ValidTime = ValidTimeMode.Current, MaxFacts = slots, MaxRelatedPersonFacts = 2,
                    MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxEntities = 0, MaxRelationships = 0,
                    MaxPreferences = 0, MaxTraces = 0, EventDetails = false, MinSimilarityScore = 0
                }
            });
        }

        // Without live proof, the typed and embedded questions leave the two
        // activities in their original order, without the relationship.
        var off = await Ask(false);
        if (!question.StartsWith("What does", StringComparison.Ordinal))
            off.Context.RelevantFacts.Items.Select(f => f.FactId).Should().BeEquivalentTo([original.FactId, unrelated.FactId]);
        var result = await Ask(true);
        var facts = result.Context.RelevantFacts.Items;
        facts.Should().NotContain(f => f.FactId == unrelated.FactId);
        facts.Should().Contain(f => f.FactId == original.FactId);
        MemoryContextFormatter.FormatRecallResult(result).Should().Contain("portraits").And.NotContain("radios");
        (await Ask(true, 3)).Context.RelevantFacts.Items.Should().NotContain(f => f.FactId == unrelated.FactId);

        // A separate supported person stays eligible in the same ranked
        // section. Removing a pending activity must not remove its neighbours.
        if (question.StartsWith("Which equipment", StringComparison.Ordinal))
        {
            const string text = "Cleo Fry restores furniture.";
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'source'}) SET m.content=$text", new { text }));
            await Ingest(services, new UnifiedExtractionResult
            {
                Entities = [new ExtractedEntity { Name = "Cleo Fry", Type = "PERSON", Confidence = 1 }],
                Facts = [new ExtractedFact
                {
                    Subject = "Cleo Fry", Predicate = "restores", Object = "furniture", Confidence = 1,
                    SourceQuoteStart = 0, SourceQuoteEnd = text.Length
                }]
            }, content: text);
            var neighbour = (await store.FindByTripleAsync("Cleo Fry", "restores", "furniture", Scope))!;
            var wide = await Ask(true, 4);
            wide.Context.RelevantFacts.Items.Should().Contain(f => f.FactId == neighbour.FactId)
                .And.NotContain(f => f.FactId == unrelated.FactId);
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'"));
            (await Ask(true)).Context.RelevantFacts.Items.Should().BeEmpty();
        }
    }
}
