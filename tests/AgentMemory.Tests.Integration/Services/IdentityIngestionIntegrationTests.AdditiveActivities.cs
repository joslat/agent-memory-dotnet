using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Services;
using AgentMemory.Gate;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData("connected")]
    [InlineData("broad")]
    [InlineData("direct")]
    [InlineData("ranked")]
    [InlineData("chat")]
    [InlineData("small")]
    [InlineData("small-plain")]
    [InlineData("small-edited")]
    [InlineData("small-change")]
    [InlineData("three")]
    [InlineData("limited")]
    [InlineData("tool")]
    [InlineData("moved-intro")]
    [InlineData("reversed")]
    [InlineData("off-ranked")]
    [InlineData("gate-accept")]
    [InlineData("gate-refuse")]
    [InlineData("gate-unavailable")]
    [InlineData("broad-ranked-intervening")]
    [InlineData("broad-ranked-off")]
    [InlineData("off")]
    [InlineData("plain")]
    [InlineData("change")]
    [InlineData("edited")]
    [InlineData("foreign")]
    [InlineData("other-session")]
    [InlineData("intervening")]
    [InlineData("revoked")]
    [InlineData("tie")]
    [InlineData("rival")]
    public async Task Additive_person_activities_need_both_citations_and_their_role(string mode)
    {
        const string source = "Alma Reed", actor = "Dana Moore";
        const string first = "Alma Reed's sister Dana Moore paints flowers.";
        const string later = "Dana Moore, Alma Reed's sister, repairs clocks.";
        string final = mode switch
        {
            "plain" or "small-plain" => "Dana Moore, the sister of Alma Reed, repairs bicycles.",
            "change" or "small-change" => "Dana Moore, the sister of Alma Reed, now repairs bicycles.",
            _ => "Dana Moore, the sister of Alma Reed, also repairs bicycles."
        };
        await SaveInitialMessages(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'}), (a:Message {id:'turn-1'}), (b:Message {id:'turn-2'})
            SET c.session_id='scenario', a.embedding=[1.0,0.0,0.0,0.0], b.embedding=[1.0,0.0,0.0,0.0]
            CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'turn-3', role:'user', content:$text,
                conversation_id:c.id, session_id:c.session_id, timestamp:b.timestamp+duration('PT40S'),
                embedding:[1.0,0.0,0.0,0.0]})
            """, new { text = final }));
        static AI.ChatResponse Reply(params object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
        var client = Substitute.For<AI.IChatClient>();
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Reply(ObserveName(source), ObserveName(actor), ObserveFact($"{source} | sister | {actor}", first),
                    ObserveFact($"{actor} | paints | flowers", first)),
                Reply(ObserveName(actor), ObserveFact($"{actor} | repairs | clocks", later)),
                Reply(ObserveName(actor), ObserveFact($"{actor} | repairs | bicycles", final)));
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<string>().StartsWith(actor, StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } : [1, 0, 0, 0]);
        await using var host = Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true,
            vectors: vectors, configure: services => services.Configure<IdentityResolutionOptions>(o =>
            {
                o.ConfirmPeopleByPriorFact = true;
                o.ObserveQuotedFamilyIntroductions = true;
            }));
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        int n = 0;
        foreach (var text in new[] { first, later, final })
        {
            var turn = InitialTurn(text) with { MessageId = $"turn-{++n}", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(n - 4) };
            await save.PersistAsync(await stage.ExtractAsync([turn], ExtractionTypes.All, Scope), Scope.OwnerId);
        }

        var role = (await store.FindByTripleAsync(source, "sister", actor, Scope))!;
        var a = (await store.FindByTripleAsync(actor, "repairs", "clocks", Scope))!;
        var b = (await store.FindByTripleAsync(actor, "repairs", "bicycles", Scope))!;
        var original = (await store.FindByTripleAsync(actor, "paints", "flowers", Scope))!;
        var holder = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains(actor));
        (await store.GetPersonDetailsAsync([holder.EntityId], [], 8, Scope)).Select(f => f.FactId)
            .Should().Contain([a.FactId, b.FactId]);
        string? edit = mode switch
        {
            "edited" or "small-edited" => "MATCH (m:Message {id:'turn-2'}) SET m.content='Withdrawn.'",
            "moved-intro" => "MATCH (m:Message {id:'turn-1'}) SET m.session_id='another'",
            "tool" => "MATCH (m:Message {id:'turn-2'}) SET m.tool_call_ids=['call']",
            "reversed" => "MATCH (m:Message {id:'turn-2'}),(p:Message {id:'turn-3'}) SET m.timestamp=p.timestamp+duration('PT1S')",
            "foreign" => "MATCH (m:Message {id:'turn-3'}) CREATE (:Conversation {id:'other',user_id:'foreign'})-[:HAS_MESSAGE]->(m)",
            "other-session" => "MATCH (m:Message {id:'turn-2'}) SET m.session_id='other'",
            "tie" => "MATCH (m:Message {id:'turn-3'}),(p:Message {id:'turn-2'}) SET m.timestamp=p.timestamp",
            "intervening" or "broad-ranked-intervening" or "broad-ranked-off" => """
                MATCH (c:Conversation {id:'conversation'}), (p:Message {id:'turn-2'})
                CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'aside', role:'user', content:'One more point.',
                    conversation_id:c.id, session_id:c.session_id, timestamp:p.timestamp+duration('PT5S')})
                """,
            "rival" => """
                CREATE (:Entity {id:'rival',owner_id:$owner,type:'PERSON',name:$actor,
                    canonical_name:$actor,created_at:datetime(),confidence:1.0})
                """,
            _ => null
        };
        if (edit is not null)
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(edit, new { owner = Scope.OwnerId, actor }));
        bool broadRanked = mode is "broad-ranked-intervening" or "broad-ranked-off";
        if (broadRanked)
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (f:Fact {id:$id}) SET f.embedding=[1.0,0.0,0.0,0.0]", new { id = original.FactId }));
        if (mode == "revoked") (await store.InvalidateAsync(a.FactId, Scope)).Should().BeTrue();

        bool gated = mode.StartsWith("gate-", StringComparison.Ordinal);
        var gate = new AnswerGate(mode switch
        {
            "gate-accept" => "all",
            "gate-unavailable" => "unavailable",
            _ => "neither"
        });
        await using var judgeHost = !gated ? null : Host(conversationalPolicies: true,
            configure: s =>
            {
                s.Configure<IdentityResolutionOptions>(o => o.ConfirmPeopleByPriorFact = true);
                s.AddSingleton<IMemoryGate>(gate);
                s.AddAgentMemoryGate(o => { o.WideLimit = 4; o.JudgeVerifiedPersonAnswers = true; });
            });
        await using var read = (judgeHost ?? host).CreateAsyncScope();
        string question = mode switch
        {
            "direct" => "What does Dana Moore repair?",
            "broad" or "broad-ranked-intervening" or "broad-ranked-off" => "What does Alma Reed's sister do?",
            _ => "What does Alma Reed's sister repair?"
        };
        bool chat = mode == "chat";
        bool small = mode.StartsWith("small", StringComparison.Ordinal) || broadRanked;
        var options = new RecallOptions
        {
            Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
            VerifyRankedPersonActions = true, VerifyPersonActionSources = true, VerifyReviewedPersonActions = true,
            CompleteRankedPersonPair = true, PrioritizeVerifiedPersonAction = true,
            IncludeAdditivePersonActions = mode is not ("off" or "off-ranked" or "broad-ranked-off"),
            MaxFacts = small ? 2 : mode == "three" ? 3 : 4,
            MaxRelatedPersonFacts = mode == "limited" ? 1 : 3,
            MaxRelevantMessages = chat ? 4 : 0, MaxRecentMessages = chat ? 4 : 0,
            ValidTime = ValidTimeMode.Current, MaxEntities = 0, MaxRelationships = 0,
            MaxPreferences = 0, MaxTraces = 0, EventDetails = false, MinSimilarityScore = 0
        };
        var result = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
        {
            UserId = Scope.OwnerId, SessionId = chat ? "scenario" : "other", Query = question, Question = question,
            QueryEmbedding = chat ? [1, 0, 0, 0] : small || mode is "ranked" or "off-ranked" ? [0, 1, 0, 0] : [],
            Options = options
        });
        var ids = result.Context.RelevantFacts.Items.Select(f => f.FactId).ToArray();
        ids.Should().OnlyHaveUniqueItems().And.HaveCountLessThanOrEqualTo(options.MaxFacts);
        if (gated)
        {
            var candidate = gate.Calls.Single().Candidates.Single(c => c.MemoryType == "semantic");
            candidate.Text.Should().Contain("sister | Dana Moore").And.Contain("repairs | clocks")
                .And.Contain("repairs | bicycles");
            if (mode == "gate-refuse") ids.Should().BeEmpty();
        }
        if (mode is "connected" or "broad" or "direct" or "ranked" or "chat" or "three" or "gate-accept" or "gate-unavailable")
        {
            ids.Should().Contain([role.FactId, a.FactId, b.FactId]);
            if (mode == "broad") ids.Should().Contain(original.FactId);
            MemoryContextFormatter.FormatRecallResult(result).Should().Contain("clocks").And.Contain("bicycles");
        }
        else if (mode == "broad-ranked-off")
            ids.Should().BeEquivalentTo([a.FactId, b.FactId]);
        else if (mode == "revoked")
            ids.Should().NotContain(a.FactId);
        else
            ids.Should().NotContain([a.FactId, b.FactId]);
    }
}
