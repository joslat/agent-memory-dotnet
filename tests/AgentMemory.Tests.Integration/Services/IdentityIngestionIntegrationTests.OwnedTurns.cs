using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData("automatic")]
    [InlineData("explicit")]
    [InlineData("foreign-context")]
    [InlineData("edited-context")]
    [InlineData("foreign-target")]
    [InlineData("changed-target")]
    [InlineData("disputed-target")]
    [InlineData("wrong-session")]
    [InlineData("time")]
    [InlineData("policy")]
    [InlineData("off")]
    public async Task Owned_conversation_evidence_checks_the_whole_window_before_writing(string mode)
    {
        await SaveInitialMessages("Sofia Miller repairs instruments.", "She also restores pianos.");
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'}), (m:Message {id:'source'})
            SET c.session_id='scenario', m.session_id='setup'
            CREATE (f:Conversation {id:'other', user_id:'someone', session_id:'scenario'})
                -[:HAS_MESSAGE]->(:Message {id:'foreign', role:'user', session_id:'scenario', conversation_id:'other',
                    timestamp:datetime()-duration('PT90S'), content:'Different owner.'})
            """));
        if (mode == "disputed-target")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (c:Conversation {id:'other'}), (m:Message {id:'turn-2'}) CREATE (c)-[:HAS_MESSAGE]->(m)
                """));
        var policy = Substitute.For<IMemoryIsolationPolicy>();
        policy.ResolveReadScope(null, Scope.OwnerId, "ExtractAsync", MemoryOperationAccess.Tenant)
            .Returns(MemoryScope.For("someone"));
        policy.ResolveWriteOwner(Scope.OwnerId, "ExtractAsync", MemoryOperationAccess.Tenant).Returns(Scope.OwnerId);
        MemoryWriteRequest? observed = null;
        var writer = Substitute.For<IMemoryWriter>();
        writer.IsEnabled.Returns(true);
        writer.WriteAsync(Arg.Any<MemoryWriteRequest>(), Arg.Any<CancellationToken>()).Returns(c =>
        {
            observed = c.Arg<MemoryWriteRequest>();
            return new UnifiedExtractionResult();
        });
        await using var host = Host(conversationalPolicies: true, configure: services =>
        {
            services.Insert(0, ServiceDescriptor.Singleton(writer));
            if (mode == "policy") services.AddSingleton(policy);
            services.Configure<IdentityResolutionOptions>(o => o.UseOwnerOnlyConversationEvidence = mode != "off");
        });
        await using var work = host.CreateAsyncScope();
        var service = work.ServiceProvider.GetRequiredService<IMemoryService>();
        var messages = work.ServiceProvider.GetRequiredService<IMessageRepository>();
        var first = (await messages.GetByIdAsync("turn-1"))!;
        var target = (await messages.GetByIdAsync("turn-2"))!;
        var foreign = (await messages.GetByIdAsync("foreign"))!;
        var request = new ExtractionRequest
        {
            SessionId = mode == "wrong-session" ? "another" : "scenario",
            UserId = Scope.OwnerId, InputMode = ExtractionInputMode.ConversationTurn,
            Messages = [mode switch
            {
                "foreign-target" => foreign,
                "changed-target" => target with { Content = "Other statement." },
                "time" => target with { TimestampUtc = first.TimestampUtc.AddDays(-1) },
                _ => target
            }],
            ContextMessages = mode switch
            {
                "foreign-context" => [foreign],
                "edited-context" => [first with { Content = "Changed." }],
                "explicit" => [first],
                _ => []
            }
        };
        if (mode is not ("explicit" or "automatic" or "off" or "time"))
        {
            Func<Task> read = () => service.ExtractAndPersistAsync(request);
            await read.Should().ThrowAsync<InvalidOperationException>();
            observed.Should().BeNull();
            return;
        }
        var result = await service.ExtractAndPersistAsync(request);
        result.SourceMessageIds.Should().Equal(target.MessageId);
        observed.Should().NotBeNull();
        observed!.Scope.Should().Be(MemoryScope.For(Scope.OwnerId!, includeShared: mode == "off"));
        observed.Window.Targets.Single().TimestampUtc.Should().Be(target.TimestampUtc);
        if (mode != "off")
            observed.Window.Context.Select(m => m.MessageId).Should().Equal(first.MessageId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Owned_conversation_evidence_requires_a_resolved_actor_before_connected_recall(bool flat)
    {
        const string first = "Nina Hills is June Cook's sister.";
        const string later = "Nina Hills, June Cook's sister, repairs radios.";
        await SaveInitialMessages(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'}), (m:Message {id:'source'})
            SET c.session_id='scenario', m.session_id='setup'
            """));
        static AI.ChatResponse Reply(object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, System.Text.Json.JsonSerializer.Serialize(new { ops })));
        var client = Substitute.For<AI.IChatClient>();
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Reply([ObserveName("June Cook"), ObserveName("Nina Hills"), ObserveFact("June Cook | sister | Nina Hills", first)]),
                Reply([ObserveName("Nina Hills"), ObserveFact("Nina Hills | repairs | radios", later)]));
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(c =>
            !flat && c.Arg<string>().StartsWith("Nina Hills", StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } : [1, 0, 0, 0]);
        await using var host = Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true, vectors: vectors,
            configure: services => services.Configure<IdentityResolutionOptions>(o =>
            {
                o.ConfirmPeopleByPriorFact = true;
                o.ConfirmPeopleByFamilyDeclaration = true;
                o.UseOwnerOnlyConversationEvidence = true;
            }));
        await using var work = host.CreateAsyncScope();
        var services = work.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var memory = services.GetRequiredService<IMemoryService>();
        var messages = services.GetRequiredService<IMessageRepository>();
        async Task Record(string id) => await memory.ExtractAndPersistAsync(new ExtractionRequest
        {
            UserId = Scope.OwnerId, SessionId = "scenario", InputMode = ExtractionInputMode.ConversationTurn,
            Messages = [(await messages.GetByIdAsync(id))!]
        });
        await Record("turn-1");
        var actor = (await store.GetPersonIdentitiesAsync(8, Scope)).Single(p => p.Surfaces.Contains("Nina Hills"));
        await Record("turn-2");
        var activity = (await store.FindByTripleAsync("Nina Hills", "repairs", "radios", Scope))!;
        activity.SourceMessageIds.Should().Equal("turn-2");
        var decision = (await StoredDecisions()).Single(d => d.Observation.Name == "Nina Hills" &&
            d.Observation.SourceMessageIds.Contains("turn-2"));
        // Identical vectors put the other endpoint in review as well. A
        // private read alone cannot turn that ambiguity into a confirmation.
        if (flat)
        {
            decision.Status.Should().Be(IdentityDecisionKind.Pending);
            decision.PendingEntityIds.Should().HaveCount(2).And.Contain(actor.EntityId);
            decision.ConfirmedEntityId.Should().BeNull();
        }
        else decision.ConfirmedEntityId.Should().Be(actor.EntityId);
        var filed = await store.GetPersonDetailsAsync([actor.EntityId], [], 8, Scope);
        filed.Any(f => f.FactId == activity.FactId).Should().Be(!flat);
        const string question = "What does June Cook's sister repair?";
        var answer = await memory.RecallAsync(new RecallRequest
        {
            UserId = Scope.OwnerId, SessionId = "elsewhere", Query = question, Question = question,
            Options = new RecallOptions
            {
                Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
                VerifyRankedPersonActions = true, VerifyPersonActionSources = true, VerifyReviewedPersonActions = true,
                CompleteRankedPersonPair = true, ValidTime = ValidTimeMode.Current, MaxFacts = 2,
                MaxRelatedPersonFacts = 2, MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxRelationships = 0,
                MaxEntities = 0, MaxPreferences = 0, MaxTraces = 0, EventDetails = false, MinSimilarityScore = 0
            }
        });
        answer.Context.RelevantFacts.Items.Any(f => f.FactId == activity.FactId).Should().Be(!flat);
    }

    [Theory]
    [InlineData("target")]
    [InlineData("context")]
    [InlineData("revoked")]
    [InlineData("disputed")]
    [InlineData("time")]
    [InlineData("tool")]
    [InlineData("role")]
    [InlineData("session")]
    [InlineData("moved")]
    public async Task Owned_conversation_evidence_rechecks_the_input_after_a_writer_call(string change)
    {
        const string statement = "The library opens on Tuesday.";
        await SaveInitialMessages("We need to visit the library.", statement);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'}), (m:Message {id:'source'})
            SET c.session_id='scenario', m.session_id='setup'
            """));
        var writer = Substitute.For<IMemoryWriter>();
        writer.IsEnabled.Returns(true);
        var invoked = 0;
        writer.WriteAsync(Arg.Any<MemoryWriteRequest>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            call.Arg<MemoryWriteRequest>().Window.Context.Should().ContainSingle(m => m.MessageId == "turn-1");
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(change switch
            {
                "context" => "MATCH (m:Message {id:'turn-1'}) SET m.content='Changed.'",
                "revoked" => "MATCH (m:Message {id:'turn-2'}) SET m.invalidated_at=datetime()",
                "time" => "MATCH (m:Message {id:'turn-1'}) SET m.timestamp=datetime()",
                "tool" => "MATCH (m:Message {id:'turn-2'}) SET m.tool_call_ids=['tool']",
                "role" => "MATCH (m:Message {id:'turn-1'}) SET m.role='assistant'",
                "session" => "MATCH (c:Conversation {id:'conversation'}) SET c.session_id='separate'",
                "moved" => """
                    MATCH (:Conversation)-[r:HAS_MESSAGE]->(m:Message {id:'turn-2'})
                    DELETE r SET m.conversation_id='other'
                    CREATE (:Conversation {id:'other',user_id:'pablito',session_id:'scenario'})-[:HAS_MESSAGE]->(m)
                    """,
                "disputed" => """
                    MATCH (m:Message {id:'turn-2'})
                    CREATE (:Conversation {id:'other',user_id:'different',session_id:'scenario'})-[:HAS_MESSAGE]->(m)
                    """,
                _ => "MATCH (m:Message {id:'turn-2'}) SET m.content='Changed.'"
            }));
            invoked++;
            return new UnifiedExtractionResult
            {
                Facts = [new ExtractedFact
                {
                    Subject = "Library", Predicate = "opens on", Object = "Tuesday", Confidence = 1,
                    SourceRole = "user", SourceTurn = 1, SourceQuoteStart = 0, SourceQuoteEnd = statement.Length
                }]
            };
        });
        await using var host = Host(conversationalPolicies: true, configure: services =>
        {
            services.Insert(0, ServiceDescriptor.Singleton(writer));
            services.Configure<IdentityResolutionOptions>(o => o.UseOwnerOnlyConversationEvidence = true);
        });
        await using var work = host.CreateAsyncScope();
        var services = work.ServiceProvider;
        var target = (await services.GetRequiredService<IMessageRepository>().GetByIdAsync("turn-2"))!;
        Func<Task> store = () => services.GetRequiredService<IMemoryService>().ExtractAndPersistAsync(new ExtractionRequest
        {
            SessionId = "scenario", UserId = Scope.OwnerId, Messages = [target], InputMode = ExtractionInputMode.ConversationTurn
        });
        await store.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
        invoked.Should().Be(1);
        (await Count("(:Fact)")).Should().Be(0);
        (await StoredDecisions()).Should().BeEmpty();
    }
}
