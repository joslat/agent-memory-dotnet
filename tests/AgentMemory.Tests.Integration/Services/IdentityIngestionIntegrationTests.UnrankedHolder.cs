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
    [InlineData("Could you tell me what it is that Drew Wyatt's sister repairs?", true)]
    [InlineData("Can you tell me what it is Alma Park repairs?", true, true)]
    [InlineData("Please remind me what it is that the sister of Drew Wyatt repairs.", true)]
    [InlineData("Do you know what it is that Alma Park repairs?", true, true)]
    [InlineData("What kinds of things does Drew Wyatt’s sister repair?", true)]
    [InlineData("What kind of objects does the sister of Drew Wyatt repair?", true)]
    [InlineData("What types of things does Alma Park repair?", true, true)]
    [InlineData("What kinds of things does Alma Park currently repair?", true, true)]
    [InlineData("What kinds of things does Alma Park repair now?", true, true)]
    [InlineData("What is it Alma Park repairs these days?", true, true)]
    [InlineData("Do you know what it is that Alma Park repairs at present?", true, true)]
    [InlineData("What kinds of things does Alma Park usually repair now?", false)]
    [InlineData("What kinds of things does Alma Park currently repair now?", false)]
    [InlineData("What is it Alma Park repaired recently?", false)]
    [InlineData("What is it Alma Park never repairs these days?", false)]
    [InlineData("What is it Drew Wyatt's sister repairs?", true)]
    [InlineData("What is it Alma Park repairs?", true, true)]
    [InlineData("What is it Drew Wyatt’s sister never repairs?", false)]
    [InlineData("What is it Drew Wyatt’s sister repairs for me?", false)]
    [InlineData("What is it Drew Wyatt’s sister repaired?", false)]
    [InlineData("What is it Drew Wyatt’s sister will repair?", false)]
    [InlineData("What is it Drew Wyatt’s sister repairs and sells?", false)]
    [InlineData("What is it Drew Wyatt’s sister repairs or buys?", false)]
    [InlineData("Could you tell me what it is that the sister of Drew Wyatt West repairs?", false)]
    [InlineData("Could you tell me what it is that Drew Wyatt’s other sister repairs?", false)]
    [InlineData("What kinds of computers does Drew Wyatt’s sister repair?", false)]
    [InlineData("What kinds of things does Drew Wyatt’s brother repair?", false)]
    [InlineData("What kinds of things does Alma repair?", false)]
    [InlineData("What kinds of things did Alma Park repair?", false)]
    [InlineData("What kinds of things does Alma Park usually repair?", false)]
    [InlineData("What kinds of things does the sister of Drew Wyatt repair next year?", false)]
    [InlineData("Which radios does Alma Park repair?", true, true, "portable radios")]
    [InlineData("What kind of radios does Drew Wyatt’s sister repair?", true, false, "portable radios")]
    [InlineData("Which radios does the sister of Drew Wyatt repair?", true, false, "car radios")]
    [InlineData("What types of radios does Alma Park repair?", true, true, "shortwave radios")]
    [InlineData("What clocks does Drew Wyatt's sister repair?", true, false, "wall clocks")]
    [InlineData("Which radios does Alma Park repair?", false, false, "radiostands")]
    [InlineData("Which radio does Alma Park repair?", false, false, "radio cabinets")]
    [InlineData("Which cabinets does Drew Wyatt’s sister repair?", false, false, "portable radios")]
    [InlineData("What kind of radios does Drew Wyatt's brother repair?", false, false, "portable radios")]
    [InlineData("What kind of radios does Drew Wyatt's other sister repair?", false, false, "portable radios")]
    [InlineData("What kind of radios does the sister of Drew Wyatt West repair?", false, false, "portable radios")]
    [InlineData("Which radios does Alma Park never repair?", false, false, "car radios")]
    [InlineData("Which radios did Alma Park repair?", false, false, "car radios")]
    [InlineData("Which radios does Alma Park repair for her friend?", false, false, "car radios")]
    [InlineData("Which radios does Alma Park sell or repair?", false, false, "car radios")]
    [InlineData("Which radios does Alma Park usually repair?", false, false, "car radios")]
    [InlineData("Which radios does Alma Park repair now?", false, false, "car radios")]
    [InlineData("What kind of radios does Alma repair?", false, false, "car radios")]
    [InlineData("What kind of radios does Alma Park repair?", false, false, "radios")]
    public async Task Current_object_request_preserves_actor_and_scope(string question, bool supported, bool direct = false,
        string item = "radios")
    {
        const string first = "Drew Wyatt's sister Alma Park draws portraits.";
        string later = $"Alma Park, Drew Wyatt's sister, repairs {item}.";
        await SaveInitialMessages(first, later);
        await using var host = FirstObservationHost("Alma Park", [
            ObserveName("Drew Wyatt"), ObserveName("Alma Park"),
            ObserveFact("Drew Wyatt | sister | Alma Park", first),
            ObserveFact("Alma Park | draws | portraits", first)
        ], later, repaired: item);
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var store = services.GetRequiredService<IFactRepository>();
        var intro = await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope);
        await save.PersistAsync(intro, Scope.OwnerId);
        var second = InitialTurn(later) with { MessageId = "turn-2", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        await save.PersistAsync(await stage.ExtractAsync([second], ExtractionTypes.All, Scope), Scope.OwnerId);
        var link = (await store.FindByTripleAsync("Drew Wyatt", "sister", "Alma Park", Scope))!;
        var action = (await store.FindByTripleAsync("Alma Park", "repairs", item, Scope))!;

        async Task<string[]> Ask(string request, bool verify, int slots = 2, bool ranked = false, bool complete = true)
        {
            await using var view = host.CreateAsyncScope();
            var recall = await view.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "scenario", Query = request, Question = request,
                QueryEmbedding = ranked ? [0, 1, 0, 0] : [],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = verify,
                    VerifyReviewedPersonActions = true, CompleteRankedPersonPair = complete,
                    ValidTime = ValidTimeMode.Current, MaxFacts = slots, MaxRelatedPersonFacts = 2,
                    MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxEntities = 0, MaxRelationships = 0,
                    MaxPreferences = 0, MaxTraces = 0, EventDetails = false, MinSimilarityScore = 0
                }
            });
            return recall.Context.RelevantFacts.Items.Select(f => f.FactId).ToArray();
        }

        string[] pair = [link.FactId, action.FactId];
        (await Ask("What does Drew Wyatt's sister repair?", true)).Should().BeEquivalentTo(pair);
        (await Ask(question, false)).Should().BeEmpty();
        string[] expected = !supported ? [] : direct ? [action.FactId] : pair;
        (await Ask(question, true)).Should().BeEquivalentTo(expected);
        if (!supported || direct) return;
        (await Ask(question, true, slots: 1)).Should().BeEmpty();
        if (item != "radios")
        {
            var other = (await store.FindByTripleAsync("Alma Park", "draws", "portraits", Scope))!;
            var existing = new[] { other.FactId, action.FactId };
            (await Ask(question, true, ranked: true, complete: false)).Should().BeEquivalentTo(existing);
            (await Ask("Which cameras does Drew Wyatt's sister repair?", true, ranked: true))
                .Should().BeEquivalentTo(existing);
        }
        (await Ask(question, true, ranked: true)).Should().BeEquivalentTo(pair);
    }

    [Theory]
    [InlineData("Which equipment does Drew Wyatt's sister repair?")]
    [InlineData("Which radios does Drew Wyatt's sister repair?")]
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
