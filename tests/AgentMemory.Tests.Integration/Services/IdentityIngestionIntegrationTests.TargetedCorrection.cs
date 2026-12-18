using System.Text.Json;
using System.Text.RegularExpressions;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

/// <summary>
/// A returning person named in full links on name evidence, and a writer's correction of that person's stored fact
/// retires it on evidence about the claim, whatever words the speaker used. Doubt, a namesake or a different predicate
/// keeps both facts.
/// </summary>
public sealed partial class IdentityIngestionIntegrationTests
{
    private const string Sibling = "Owen Pike";
    private const string Coach = "Marta Quinn";

    [Theory]
    [InlineData("plain", true, true, true, true)]
    [InlineData("apology", true, true, true, true)]
    [InlineData("plain", false, true, false, false)]
    [InlineData("plain", true, false, true, false)]
    [InlineData("doubt", true, true, true, false)]
    [InlineData("namesake", true, true, true, false)]
    [InlineData("other-predicate", true, true, true, false)]
    [InlineData("declined", true, true, true, false)]
    public async Task A_targeted_correction_retires_its_fact_on_claim_evidence(string mode, bool linkByName,
        bool retireTargeted, bool expectLinked, bool expectRetired)
    {
        string first = $"{Sibling} introduced me to his sister {Coach}, who coaches the chess club.";
        string later = $"{Coach} also runs the bakery on Elm Street.";
        string correction = mode switch
        {
            "apology" => $"Sorry, my mistake: {Coach} runs the bakery on Oak Street.",
            "doubt" => $"I'm not sure, but maybe {Coach} runs the bakery on Oak Street.",
            "namesake" => $"Another {Coach}, a pilot I met, runs the bakery on Oak Street.",
            "other-predicate" => $"{Coach} owns the bakery on Oak Street.",
            _ => $"{Coach} runs the bakery on Oak Street, not Elm Street."
        };
        string predicate = mode == "other-predicate" ? "owns" : "runs";
        // The statements are saved turns of the owner's conversation, as the pipeline stores them.
        await SaveInitialMessages(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'})
            SET c.session_id = 'scenario'
            CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'turn-3', role:'user', content:$correction,
                conversation_id:c.id, session_id:'scenario', timestamp:datetime()})
            """, new { correction }));
        static AI.ChatResponse Reply(object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
        int calls = 0;
        bool targeted = false;
        int judged = 0;
        string lastContext = "";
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
                // The writer targets the stored fact in every mode, a mistaken writer included.
                var stored = Regex.Match(context, @"(?m)^(F[0-9]+): " + Regex.Escape($"{Coach} | runs | the bakery on Elm Street"));
                targeted = stored.Success;
                lastContext = context;
                return Reply([ObserveName(Coach), new
                {
                    op = stored.Success ? "correct" : "add", id = stored.Success ? stored.Groups[1].Value : null,
                    kind = "fact", text = $"{Coach} | {predicate} | the bakery on Oak Street", quote = correction
                }]);
            });
        // Distinct vectors per person, so only names and context nominate candidates.
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<string>().StartsWith(Coach, StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } :
            call.Arg<string>().StartsWith(Sibling, StringComparison.Ordinal) ? new float[] { 0, 0, 1, 0 } : [1, 0, 0, 0]);
#pragma warning disable AMGATE001
        var judge = Substitute.For<IMemoryUpdateJudge>();
        judge.IsEnabled.Returns(true);
        judge.JudgeAsync(Arg.Any<MemoryUpdateRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                judged++;
                return (IReadOnlyDictionary<string, double>)call.Arg<MemoryUpdateRequest>().Pairs
                    .ToDictionary(p => p.Key, _ => mode == "declined" ? 0d : 1d);
            });
        await using var host = Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true, vectors: vectors,
            configure: services =>
            {
                services.AddSingleton(judge);
                services.Configure<MemoryOptions>(o =>
                {
                    o.Extraction.RequireSameSubjectForWriterReplacements = true;
                    o.Extraction.RequireExplicitSubjectCorrections = true;
                    o.Extraction.BitemporalChanges = true;
                    o.Extraction.RetireWriterTargetedCorrections = retireTargeted;
                });
                services.Configure<IdentityResolutionOptions>(o =>
                {
                    o.LinkPeopleByExactName = linkByName;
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
        var linked = returning.IdentityPlans.Single(p => p.Decision.Observation.Name == Coach).Decision;
        (linked.Status == IdentityDecisionKind.Confirmed && linked.ConfirmedEntityId == coach).Should().Be(expectLinked,
            $"the decision was {linked.Status} with {linked.PendingEntityIds.Count} pending and [{string.Join(", ", linked.Diagnostics)}]");
        var prior = (await store.FindByTripleAsync(Coach, "runs", "the bakery on Elm Street", Scope))!;

        var edit = await Read(3, correction);
        targeted.Should().BeTrue(lastContext);
        edit.RawFacts.Should().ContainSingle(f => f.ReplacesId != null);
        await save.PersistAsync(edit, Scope.OwnerId);
        var edited = edit.IdentityPlans.Single(p => p.Decision.Observation.Name == Coach).Decision;
        if (expectRetired)
            (edited.Status == IdentityDecisionKind.Confirmed && edited.ConfirmedEntityId == coach).Should().BeTrue(
                $"the edit's subject was {edited.Status} with [{string.Join(", ", edited.Diagnostics)}]");

        judged.Should().BeGreaterThan(0, "the update judge votes on the named pair");
        var after = await store.GetByIdAsync(prior.FactId);
        (after!.InvalidatedAtUtc is not null).Should().Be(expectRetired);
        (await store.FindByTripleAsync(Coach, predicate, "the bakery on Oak Street", Scope)).Should().NotBeNull();
        (await store.FindByTripleAsync(Coach, "coaches", "the chess club", Scope))!.InvalidatedAtUtc.Should().BeNull();

        // Recalled chat follows the claims: a retired value leaves both chat sections, and an edit whose person is still
        // undecided keeps both statements out rather than showing two live values side by side.
        var question = $"Which bakery does {Coach} run?";
        var recalled = await services.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
        {
            UserId = Scope.OwnerId, SessionId = "scenario", Query = question, Question = question, QueryEmbedding = [0, 1, 0, 0],
            Options = new RecallOptions { Scope = Scope, OmitWithdrawnStatements = true, ValidTime = ValidTimeMode.Current,
                MaxRecentMessages = 4, MaxRelevantMessages = 4 }
        });
        var chat = recalled.Context.RecentMessages.Items.Concat(recalled.Context.RelevantMessages.Items).ToList();
        if (expectRetired)
            chat.Where(m => m.MessageId == "turn-2").Should().OnlyContain(m => !m.Content.Contains("Elm Street"));
        else if (linkByName && mode is "doubt" or "namesake")
            chat.Select(m => m.MessageId).Should().NotContain(["turn-2", "turn-3"]);
        else
            chat.Should().Contain(m => m.MessageId == "turn-2" && m.Content == later);
    }
}
