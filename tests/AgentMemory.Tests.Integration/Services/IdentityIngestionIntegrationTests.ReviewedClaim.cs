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
    [InlineData("Dina Chase", ", a local musician,", true)]
    [InlineData("Ian Teller", " (the former pilot)", true)]
    [InlineData("Alexa Brooks", " — an artist from town —", true)]
    [InlineData("Ian Teller", ", the other pilot,", false)]
    [InlineData("Dina Chase", ", a local musician, never", false)]
    [InlineData("Ian Teller", " believes that Bob Jones", false)]
    [InlineData("Alexa Brooks", " watches as Lou Stone", false)]
    [InlineData("Dina Chase", ", an artist, says the teacher", false)]
    [InlineData("Alexa Brooks", ", a musician, allegedly", false)]
    [InlineData("Ian Teller", ", the former pilot, denies that he", false)]
    [InlineData("Dina Chase", ", a musician, or her sister", false)]
    public Task Reviewed_claim_checks_the_main_action_separately(string actor, string description, bool supported) =>
        CheckReviewedActivityAsync(actor, description, supported, withContext: false);

    [Theory]
    [InlineData(", a local musician,", true)]
    [InlineData(", a local musician, never", false)]
    [InlineData(" watches as Lou Stone", false)]
    public Task Read_only_history_cannot_prove_or_suppress_a_reviewed_activity(string description, bool supported) =>
        CheckReviewedActivityAsync("Dina Chase", description, supported, withContext: true);

    [Fact]
    public Task Editing_unrelated_read_only_history_leaves_the_reviewed_target_intact() =>
        CheckReviewedActivityAsync("Dina Chase", ", a local musician,", true, withContext: true, editHistory: true);

    private async Task CheckReviewedActivityAsync(string actor, string description, bool supported, bool withContext,
        bool editHistory = false)
    {
        const string anchor = "Joan Heath", role = "cousin";
        string first = $"{anchor}'s {role} {actor} draws portraits.";
        string later = $"{actor}{description} repairs radios.";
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
            fullNameMentions: true, vectors: vectors);
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var start = await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope);
        await save.PersistAsync(start, Scope.OwnerId);
        var personId = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains(actor)).EntityId;
        var relation = (await store.FindByTripleAsync(anchor, role, actor, Scope))!;
        var returnTurn = InitialTurn(later) with { MessageId = "turn-2", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var earlier = InitialTurn(first);
        if (withContext && (!supported || editHistory))
        {
            // Even the exact requested action in read-only history cannot
            // repair a denial or a different actor in the target statement.
            earlier = InitialTurn(editHistory ? "The fair opens tomorrow." : $"{actor} repairs radios.") with
            {
                MessageId = "source", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-3)
            };
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'source'}) SET m.content=$text
                """, new { text = earlier.Content }));
        }
        var next = withContext
            ? await stage.ExtractWithContextAsync(new ExtractionWindow { Targets = [returnTurn], Context = [earlier] },
                ExtractionTypes.All, Scope)
            : await stage.ExtractAsync([returnTurn], ExtractionTypes.All, Scope);
        writers.Should().Be(2);
        var proposed = next.IdentityPlans.Single(p => p.Decision.Observation.Name == actor);
        proposed.ExpectedCandidates.Should().Contain(c => c.Entity.EntityId == personId);
        await save.PersistAsync(next, Scope.OwnerId);
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var pending = (await StoredDecisions()).Single(d => d.DecisionId == proposed.Decision.DecisionId);
        pending.Status.Should().Be(IdentityDecisionKind.Pending);
        pending.Context.SourceMessageIds.Should().Equal("turn-2");
        pending.Context.Sources.Should().HaveCount(withContext ? 2 : 1);
        if (withContext) pending.Context.Sources.Should().ContainSingle(s =>
            s.SourceId == earlier.MessageId && s.Text == earlier.Content);
        var current = (await store.FindByTripleAsync(actor, "repairs", "radios", Scope))!;
        current.Should().NotBeNull();
        await using var reader = host.CreateAsyncScope();
        var memory = reader.ServiceProvider.GetRequiredService<IMemoryService>();
        async Task<RecallResult> Ask(bool through, bool ranked, string verb = "repair", int slots = 3,
            bool check = true, bool priority = false, bool verifySources = true)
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
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = verifySources, CompleteRankedPersonPair = true,
                    VerifyReviewedPersonActions = check, PrioritizeVerifiedPersonAction = priority,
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
        Delivered(await Ask(true, true)).Should().BeFalse();
        var confirmed = await decisions.ReviewAsync(new()
        {
            DecisionId = pending.DecisionId, OperationId = "review-actor", ExpectedVersion = pending.Version,
            Action = IdentityReviewAction.Confirm, CandidateEntityId = personId, Actor = "fixture:owner",
            Reason = "The owner identified the actor."
        }, Scope.OwnerId);
        (await store.GetPersonDetailsAsync([personId], [], 8, Scope)).Should().Contain(f => f.FactId == current.FactId);
        Delivered(await Ask(true, true, check: false)).Should().BeFalse();
        if (withContext)
        {
            Exposed(await Ask(true, false, "do", check: false)).Should().BeFalse();
            Exposed(await Ask(true, false, "do", verifySources: false)).Should().BeFalse();
        }
        var graph = await Ask(true, false);
        var direct = await Ask(false, true);
        var ranked = await Ask(true, true);
        var group = await Ask(true, false, "do");
        var two = await Ask(true, true, slots: 2);
        if (supported)
        {
            (Delivered(graph), Delivered(direct, false), Delivered(ranked), Delivered(group), Delivered(two))
                .Should().Be((true, true, true, true, true));
            MemoryContextFormatter.FormatRecallResult(group).Should().Contain("portraits");
            if (editHistory)
            {
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                    MATCH (m:Message {id:'source'}) SET m.content='The fair opens next week.'
                    """));
                Delivered(await Ask(true, false, "do")).Should().BeTrue();
                Delivered(await Ask(true, true, slots: 2)).Should().BeTrue();
            }
            var full = await Ask(true, true, "do");
            var roomy = await Ask(true, true, "do", slots: 6);
            var preferred = await Ask(false, true, priority: true);
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'turn-2'}) SET m.timestamp=datetime()-duration('PT5M')
                """));
            var reversed = await Ask(true, false, "do");
            var reversedFull = await Ask(true, true, "do");
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'turn-2'}) SET m.timestamp=datetime()-duration('PT1M'), m.content='Withdrawn.'
                """));
            var edited = await Ask(true, true, "do");
            var editedDirect = await Ask(false, true);
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'turn-2'}) SET m.content=$later
                """, new { later }));
            (Delivered(full), Delivered(preferred, false), Exposed(reversed), Exposed(reversedFull),
                Exposed(edited), Exposed(editedDirect)).Should().Be((true, true, false, false, false, false));
            Delivered(roomy).Should().BeTrue("the relationship is not an activity and takes no activity slot");
        }
        else (Exposed(graph), Exposed(direct), Exposed(ranked), Exposed(group), Exposed(two))
            .Should().Be((false, false, false, false, false));
        if (description == ", the other pilot,")
        {
            // After a restore, a newer receipt must not replace the live quote.
            async Task ReplaceLatest(string from, string to) =>
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                    MATCH (d:IdentityDecision {id:$id})-[:HAS_IDENTITY_REVISION]->(revision:IdentityDecisionRevision)
                    WHERE d.identity_revision = revision.identity_revision
                    SET d.identity_record_json = replace(d.identity_record_json,$from,$to),
                        revision.identity_record_json = replace(revision.identity_record_json,$from,$to)
                    """, new { id = pending.DecisionId, from, to }));
            await ReplaceLatest("other pilot", "local pilot");
            var mismatched = await Ask(false, true);
            await ReplaceLatest("local pilot", "other pilot");
            Exposed(mismatched).Should().BeFalse();
        }
        await decisions.ReviewAsync(new()
        {
            DecisionId = pending.DecisionId, OperationId = "revoke", ExpectedVersion = confirmed.CurrentDecision.Version,
            Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "The owner withdrew the match."
        }, Scope.OwnerId);
        (Exposed(await Ask(true, false)), Exposed(await Ask(true, true, slots: 2)), Exposed(await Ask(true, true)))
            .Should().Be((false, false, false));
    }
}
