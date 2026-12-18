using System.Text.Json;
using System.Text.RegularExpressions;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using FluentAssertions;
using Neo4j.Driver;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

/// <summary>
/// Doubt about what a person did is not doubt about who they are
/// (<see cref="IdentityResolutionOptions.SeparateClaimDoubtFromIdentity"/>). A hedged statement links the person it
/// names in full. A hedged correction never retires the claim it targets: the pair is recorded as unresolved and recall
/// withholds both claims and both turns. No waiting copy of the person is left to block the next mention.
/// </summary>
public sealed partial class IdentityIngestionIntegrationTests
{
    private sealed record DoubtRun(IdentityDecision Return, IdentityDecision Third, string CoachId, int Holders,
        Fact Prior, Fact? ThirdFact, long Unresolved, IReadOnlyList<Message> Chat, IReadOnlyList<Fact> Recalled);

    private async Task<DoubtRun> RunDoubtAsync(string later, string third, string thirdPredicate, string thirdObject,
        bool targetsPrior, bool separate)
    {
        string first = $"{Sibling} introduced me to his sister {Coach}, who coaches the chess club.";
        await SaveInitialMessages(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'})
            SET c.session_id = 'scenario'
            CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'turn-3', role:'user', content:$third,
                conversation_id:c.id, session_id:'scenario', timestamp:datetime()})
            """, new { third }));
        static AI.ChatResponse Reply(object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
        int calls = 0;
        var client = Substitute.For<AI.IChatClient>();
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string context = call.Arg<IEnumerable<AI.ChatMessage>>().Last(m => m.Role == AI.ChatRole.User).Text;
                if (!context.Contains("STORED (live, most relevant):")) return Reply([]);
                calls++;
                if (calls == 1)
                    return Reply([ObserveName(Sibling), ObserveName(Coach),
                        ObserveFact($"{Sibling} | sister | {Coach}", first), ObserveFact($"{Coach} | coaches | the chess club", first)]);
                if (calls == 2) return Reply([ObserveName(Coach), ObserveFact($"{Coach} | runs | the bakery on Elm Street", later)]);
                var stored = Regex.Match(context, @"(?m)^(F[0-9]+): " + Regex.Escape($"{Coach} | runs | the bakery on Elm Street"));
                bool target = targetsPrior && stored.Success;
                return Reply([ObserveName(Coach), new
                {
                    op = target ? "correct" : "add", id = target ? stored.Groups[1].Value : null,
                    kind = "fact", text = $"{Coach} | {thirdPredicate} | {thirdObject}", quote = third
                }]);
            });
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<string>().StartsWith(Coach, StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } :
            call.Arg<string>().StartsWith(Sibling, StringComparison.Ordinal) ? new float[] { 0, 0, 1, 0 } : [1, 0, 0, 0]);
#pragma warning disable AMGATE001
        var judge = Substitute.For<IMemoryUpdateJudge>();
        judge.IsEnabled.Returns(true);
        judge.JudgeAsync(Arg.Any<MemoryUpdateRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => (IReadOnlyDictionary<string, double>)call.Arg<MemoryUpdateRequest>().Pairs.ToDictionary(p => p.Key, _ => 1d));
        await using var host = Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true, vectors: vectors,
            configure: services =>
            {
                services.AddSingleton(judge);
                services.Configure<MemoryOptions>(o =>
                {
                    o.Extraction.RequireSameSubjectForWriterReplacements = true;
                    o.Extraction.RequireExplicitSubjectCorrections = true;
                    o.Extraction.BitemporalChanges = true;
                    o.Extraction.RetireWriterTargetedCorrections = true;
                });
                services.Configure<IdentityResolutionOptions>(o =>
                {
                    o.LinkPeopleByExactName = true;
                    o.SeparateClaimDoubtFromIdentity = separate;
                    o.ApplyConversationalPolicies();
                });
            });
#pragma warning restore AMGATE001
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        Task<ExtractionStageResult> Read(int n, string text) => stage.ExtractAsync([InitialTurn(text) with
        {
            MessageId = $"turn-{n}", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(n - 3)
        }], ExtractionTypes.All, Scope);

        await save.PersistAsync(await Read(1, first), Scope.OwnerId);
        var coach = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains(Coach)).EntityId;
        var returning = await Read(2, later);
        await save.PersistAsync(returning, Scope.OwnerId);
        var prior = (await store.FindByTripleAsync(Coach, "runs", "the bakery on Elm Street", Scope))!;
        var edit = await Read(3, third);
        await save.PersistAsync(edit, Scope.OwnerId);
        var holders = (await store.GetPersonIdentitiesAsync(100, Scope)).Count(p => p.Surfaces.Contains(Coach));
        var unresolved = await fixture.TransactionRunner.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync("MATCH (:Fact)-[r:UNRESOLVED_UPDATE_OF]->(:Fact) RETURN count(r) AS n");
            return global::Neo4j.Driver.ValueExtensions.As<long>((await cursor.SingleAsync())["n"]);
        });
        var question = $"Which bakery does {Coach} run?";
        var recalled = await services.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
        {
            UserId = Scope.OwnerId, SessionId = "scenario", Query = question, Question = question, QueryEmbedding = [0, 1, 0, 0],
            Options = new RecallOptions { Scope = Scope, OmitWithdrawnStatements = true, ValidTime = ValidTimeMode.Current,
                MaxRecentMessages = 4, MaxRelevantMessages = 4 }
        });
        return new(returning.IdentityPlans.Single(p => p.Decision.Observation.Name == Coach).Decision,
            edit.IdentityPlans.Single(p => p.Decision.Observation.Name == Coach).Decision, coach, holders,
            (await store.GetByIdAsync(prior.FactId))!,
            await store.FindByTripleAsync(Coach, thirdPredicate, thirdObject, Scope), unresolved,
            recalled.Context.RecentMessages.Items.Concat(recalled.Context.RelevantMessages.Items).ToList(),
            recalled.Context.RelevantFacts.Items);
    }

    private static bool LinkedTo(IdentityDecision decision, string id) =>
        decision.Status == IdentityDecisionKind.Confirmed && decision.ConfirmedEntityId == id;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_hedged_correction_links_its_person_and_leaves_both_claims_unresolved(bool separate)
    {
        var run = await RunDoubtAsync($"{Coach} also runs the bakery on Elm Street.",
            $"I'm not sure, but maybe {Coach} runs the bakery on Oak Street.", "runs", "the bakery on Oak Street",
            targetsPrior: true, separate);

        LinkedTo(run.Return, run.CoachId).Should().BeTrue();
        run.Prior.InvalidatedAtUtc.Should().BeNull("a hedged statement never retires a claim");
        run.ThirdFact.Should().NotBeNull();
        // Recalled chat never shows the two live values side by side, whichever layer holds the doubt.
        run.Chat.Select(m => m.MessageId).Should().NotContain(["turn-2", "turn-3"]);
        if (separate)
        {
            LinkedTo(run.Third, run.CoachId).Should().BeTrue(
                $"the edit's subject was {run.Third.Status} with [{string.Join(", ", run.Third.Diagnostics)}]");
            run.Holders.Should().Be(1, "no waiting copy of the person is created");
            run.Unresolved.Should().Be(1);
            run.Recalled.Should().NotContain(f => f.Object.Contains("bakery"), "both claims of an unresolved pair are withheld");
        }
        else
        {
            run.Third.Status.Should().Be(IdentityDecisionKind.Pending);
            run.Unresolved.Should().Be(0);
        }
    }

    [Fact]
    public async Task A_namesake_introduction_still_waits_when_doubt_is_kept_with_the_claim()
    {
        var run = await RunDoubtAsync($"{Coach} also runs the bakery on Elm Street.",
            $"Another {Coach}, a pilot I met, runs the bakery on Oak Street.", "runs", "the bakery on Oak Street",
            targetsPrior: true, separate: true);

        run.Third.Status.Should().Be(IdentityDecisionKind.Pending);
        run.Prior.InvalidatedAtUtc.Should().BeNull();
        run.Unresolved.Should().Be(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_hedged_return_leaves_no_waiting_copy_to_block_the_next_mention(bool separate)
    {
        var run = await RunDoubtAsync($"{Coach} runs the bakery on Elm Street, apparently.",
            $"{Coach} also teaches piano on Sundays.", "teaches", "piano on Sundays", targetsPrior: false, separate);

        if (separate)
        {
            LinkedTo(run.Return, run.CoachId).Should().BeTrue();
            LinkedTo(run.Third, run.CoachId).Should().BeTrue(
                $"the next mention was {run.Third.Status} with [{string.Join(", ", run.Third.Diagnostics)}]");
            run.Holders.Should().Be(1);
            run.Unresolved.Should().Be(0, "an addition is not an unresolved update");
        }
        else
        {
            // Today the hedged return waits as a second holder of the name, and the plain mention after it waits too.
            run.Return.Status.Should().Be(IdentityDecisionKind.Pending);
            run.Third.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
            run.Holders.Should().BeGreaterThan(1);
        }
    }
}
