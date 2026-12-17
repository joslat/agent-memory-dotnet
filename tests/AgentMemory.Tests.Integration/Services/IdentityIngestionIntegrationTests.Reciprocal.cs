using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData("daughter", "whose mother is Joan Heath", "right")]
    [InlineData("sister", "who has Joan Heath as a sister", "right")]
    [InlineData("mother", "who has a daughter named Joan Heath", "right")]
    [InlineData("cousin", "whose cousin is Joan Heath", "right")]
    [InlineData("aunt", "who has Joan Heath for a niece", "right")]
    [InlineData("daughter", "whose mother is Joan Heath", "off")]
    [InlineData("daughter", "whose daughter is Joan Heath", "wrong")]
    [InlineData("daughter", "whose mother is Lucy Rose", "wrong")]
    [InlineData("daughter", "whose mother is Joan Heath", "foreign")]
    [InlineData("daughter", "whose mother is Joan Heath", "edited")]
    [InlineData("daughter", "whose mother is Joan Heath", "missing")]
    [InlineData("daughter", "whose mother is Joan Heath", "competing")]
    [InlineData("daughter", "whose mother is Joan Heath", "same-name")]
    [InlineData("daughter", "whose mother is Joan Heath", "late-edit")]
    [InlineData("daughter", "whose mother is Joan Heath", "late-role")]
    [InlineData("daughter", "whose mother is Joan Heath", "late-order")]
    [InlineData("daughter", "whose mother is Joan Heath", "late-revoke")]
    [InlineData("daughter", "whose mother is Joan Heath", "late-rival")]
    [InlineData("daughter", "whose mother is Joan Heath", "late-namesake")]
    [InlineData("daughter", "whose mother is Joan Heath", "late-anchor")]
    [InlineData("daughter", "whose mother is Joan Heath", "late-reverse")]
    [InlineData("daughter", "whose mother is Joan Heath", "reverse-conflict")]
    [InlineData("daughter", "whose mother is Joan Heath", "correction")]
    [InlineData("daughter", "whose mother is Joan Heath", "offset")]
    [InlineData("daughter", "whose mother is Joan Heath", "replay")]
    [InlineData("daughter", "whose mother might be Joan Heath", "wrong")]
    [InlineData("daughter", "whose mother is Joan Heath", "denied")]
    [InlineData("daughter", "whose mother is Joan Heath", "other-actor")]
    [InlineData("sister", "whose coworker is Joan Heath", "wrong")]
    [InlineData("sister", "who has Joan Heath as a sister", "late-edit")]
    public async Task A_reciprocal_role_must_reach_the_same_original_person(string role, string description, string mode)
    {
        const string anchor = "Joan Heath", actor = "Dana Page";
        string first = $"{anchor}'s {role} {actor} draws portraits.";
        var modifier = mode switch { "denied" => "never ", "other-actor" => "says Sam Reed ", _ => "" };
        string later = $"{actor}, {description}, {modifier}repairs radios.";
        await SaveInitialMessages(first, later);
        static AI.ChatResponse Reply(object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
        var client = Substitute.For<AI.IChatClient>();
        int writers = 0;
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string context = call.Arg<IEnumerable<AI.ChatMessage>>().Last(m => m.Role == AI.ChatRole.User).Text;
                if (!context.Contains("STORED (live, most relevant):")) return Reply([]);
                return ++writers == 1
                    ? Reply([ObserveName(anchor), ObserveName(actor), ObserveFact($"{anchor} | {role} | {actor}", first),
                        ObserveFact($"{actor} | draws | portraits", first)])
                    : Reply([ObserveName(actor), ObserveFact($"{actor} | repairs | radios", later)]);
            });
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<string>().StartsWith(actor, StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } : [1, 0, 0, 0]);
        await using var host = Host(conversationalPolicies: true, writerClient: client,
            fullNameMentions: true, vectors: vectors,
            configure: services => services.Configure<IdentityResolutionOptions>(o =>
            {
                o.ConfirmPeopleByPriorFact = true;
                o.ConfirmPeopleByReciprocalRole = mode != "off";
            }));
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var start = await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope);
        await save.PersistAsync(start, Scope.OwnerId);
        var personId = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains(actor)).EntityId;
        var relation = (await store.FindByTripleAsync(anchor, role, actor, Scope))!;
        var prior = (await store.FindByTripleAsync(actor, "draws", "portraits", Scope))!;
        if (mode == "missing")
            (await store.InvalidateAsync(relation.FactId, Scope)).Should().BeTrue();
        if (mode is "foreign" or "edited" or "offset")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(mode switch
            {
                "foreign" => """
                    MATCH (m:Message {id:'turn-1'})
                    CREATE (:Conversation {id:'other', user_id:'another-owner', session_id:'scenario'})-[:HAS_MESSAGE]->(m)
                    """,
                "edited" => "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'",
                _ => """MATCH (f:Fact {id:$id}) SET f.metadata='{"source_quote_start":1,"source_quote_end":3}'"""
            }, new { id = prior.FactId }));
        async Task Conflict() => await store.UpsertAsync(new Fact
        {
            FactId = "conflict", OwnerId = Scope.OwnerId, Subject = actor, Predicate = "mother",
            Object = "Lucy Rose", Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow
        });
        if (mode == "reverse-conflict") await Conflict();
        if (mode == "competing")
            await store.UpsertAsync(new Fact
            {
                FactId = "rival", OwnerId = Scope.OwnerId, Subject = anchor, Predicate = "son",
                Object = "Chris Hall", Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow
            });
        var next = await stage.ExtractAsync([InitialTurn(later) with { MessageId = "turn-2",
            TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) }], ExtractionTypes.All, Scope);
        writers.Should().Be(2);
        var proposed = next.IdentityPlans.Single(p => p.Decision.Observation.Name == actor);
        proposed.ExpectedCandidates.Should().Contain(c => c.Entity.EntityId == personId);
        if (mode == "same-name")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                CREATE (:Entity {id:'other-person',owner_id:$owner,name:$actor,type:'PERSON'})
                """, new { owner = Scope.OwnerId, actor }));
        await save.PersistAsync(next, Scope.OwnerId);
        if (mode == "replay") await save.PersistAsync(next, Scope.OwnerId);
        var decision = (await StoredDecisions()).Single(d => d.DecisionId == proposed.Decision.DecisionId);
        var current = (await store.FindByTripleAsync(actor, "repairs", "radios", Scope))!;
        current.Should().NotBeNull();
        var filed = (await store.GetPersonDetailsAsync([personId], [], 12, Scope)).Any(f => f.FactId == current.FactId);
        bool qualified = decision.Diagnostics.Contains("person_qualified_by_fact");
        if (mode is not ("right" or "correction" or "replay") && !mode.StartsWith("late-", StringComparison.Ordinal))
        {
            (decision.ConfirmedEntityId, filed, qualified).Should().Be(((string?)null, false, false));
            return;
        }
        (decision.ConfirmedEntityId, filed, qualified).Should().Be((personId, true, true));
        PersonQualifier.CitesBothStatements(decision).Should().BeTrue();
        string spoken = description.Split(' ').Single(w => w is "mother" or "daughter" or "cousin" or "sister" or "niece");
        (await store.FindByTripleAsync(actor, spoken, anchor, Scope)).Should().BeNull();
        await using var reader = host.CreateAsyncScope();
        var memory = reader.ServiceProvider.GetRequiredService<IMemoryService>();
        async Task<RecallResult> Ask(bool through, bool ranked, string verb = "repair", int slots = 3)
        {
            string target = through ? $"{anchor}'s {role}" : actor;
            string q = $"What does {target} {verb}?";
            return await memory.RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "clean", Query = q, Question = q,
                QueryEmbedding = ranked ? [0, 1, 0, 0] : [],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = true, CompleteRankedPersonPair = true,
                    VerifyReviewedPersonActions = true,
                    ValidTime = ValidTimeMode.Current, MaxFacts = slots,
                    MaxRelatedPersonFacts = 2, MaxRelevantMessages = 0, MaxRecentMessages = 0,
                    MaxEntities = 0, MaxRelationships = 0, MaxPreferences = 0, MaxTraces = 0, EventDetails = false,
                    MinSimilarityScore = 0
                }
            });
        }
        bool Delivered(RecallResult result, bool through = true)
        {
            var facts = result.Context.RelevantFacts.Items;
            var prompt = MemoryContextFormatter.FormatRecallResult(result);
            return facts.Any(f => f.FactId == current.FactId) && prompt.Contains("radios") &&
                (!through || facts.Any(f => f.FactId == relation.FactId) && prompt.Contains(actor));
        }
        bool Exposed(RecallResult result) => MemoryContextFormatter.FormatRecallResult(result).Contains("radios");
        (Delivered(await Ask(false, true), false), Delivered(await Ask(true, false)),
            Delivered(await Ask(true, true)), Delivered(await Ask(true, true, slots: 2)),
            Delivered(await Ask(true, false, "do"))).Should().Be((true, true, true, true, true));
        if (mode == "late-edit")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.content='Removed.'"));
        else if (mode == "late-role")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (f:Fact {id:$id}) SET f.predicate='son', f.predicate_key='son'", new { id = relation.FactId }));
        else if (mode == "late-order")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.timestamp=datetime()-duration('PT10S')"));
        else if (mode == "late-revoke")
        {
            var source = next.IdentityPlans.Single(p => p.Decision.Observation.Name == anchor).Decision;
            await services.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(new()
            {
                DecisionId = source.DecisionId, OperationId = "withdraw-reference", ExpectedVersion = source.Version,
                Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "A different person was named."
            }, Scope.OwnerId);
        }
        else if (mode is "late-namesake" or "late-anchor")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                CREATE (:Entity {id:'other-person',owner_id:$owner,name:$surface,type:'PERSON'})
                """, new { owner = Scope.OwnerId, surface = mode == "late-namesake" ? actor : anchor }));
        else if (mode == "late-reverse") await Conflict();
        else if (mode == "late-rival")
            await store.UpsertAsync(new Fact
            {
                FactId = "later-rival", OwnerId = Scope.OwnerId, Subject = anchor, Predicate = "son",
                Object = "Chris Hall", Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow
            });
        else if (mode == "correction")
        {
            var replacement = await store.UpsertAsync(new Fact
            {
                FactId = "replacement", OwnerId = Scope.OwnerId, Subject = actor, Predicate = "repairs",
                Object = "lamps", Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow
            });
            (await store.SupersedeAsync(current.FactId, replacement.FactId, FactClosureReason.Correction, null, Scope))
                .Should().BeTrue();
        }
        else return;
        (Exposed(await Ask(false, true)), Exposed(await Ask(true, false)), Exposed(await Ask(true, true)),
            Exposed(await Ask(true, true, slots: 2)), Exposed(await Ask(true, false, "do")))
            .Should().Be((false, false, false, false, false));
    }
}
