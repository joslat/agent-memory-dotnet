using System.Diagnostics;
using System.Text.Json;
using AgentMemory.Abstractions.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Services;
using AgentMemory.Gate;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Queries;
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
    [InlineData("literal-related")]
    [InlineData("literal-direct")]
    [InlineData("literal-partial")]
    [InlineData("literal-kind")]
    [InlineData("literal-declaration")]
    [InlineData("broad")]
    [InlineData("direct")]
    [InlineData("ranked")]
    [InlineData("chat")]
    [InlineData("small")]
    [InlineData("small-plain")]
    [InlineData("small-edited")]
    [InlineData("small-change")]
    [InlineData("small-category")]
    [InlineData("small-category-plain")]
    [InlineData("small-category-off")]
    [InlineData("small-category-other-verb")]
    [InlineData("small-category-other-person")]
    [InlineData("three")]
    [InlineData("three-ranked")]
    [InlineData("three-ranked-off")]
    [InlineData("three-ranked-edited")]
    [InlineData("three-ranked-late")]
    [InlineData("three-ranked-other")]
    [InlineData("declaration")]
    [InlineData("declaration-direct")]
    [InlineData("declaration-ranked")]
    [InlineData("declaration-read-off")]
    [InlineData("declaration-plain")]
    [InlineData("declaration-edit")]
    [InlineData("declaration-foreign")]
    [InlineData("declaration-intervening")]
    [InlineData("declaration-reversed")]
    [InlineData("declaration-other-session")]
    [InlineData("declaration-tie")]
    [InlineData("declaration-rival")]
    [InlineData("limited")]
    [InlineData("tool")]
    [InlineData("moved-intro")]
    [InlineData("reversed")]
    [InlineData("off-ranked")]
    [InlineData("gate-accept")]
    [InlineData("gate-accept-broad")]
    [InlineData("gate-late-claim")]
    [InlineData("gate-late-broad")]
    [InlineData("gate-late-actor")]
    [InlineData("gate-late-anchor")]
    [InlineData("gate-refuse")]
    [InlineData("gate-unavailable")]
    [InlineData("gate-chat-reject")]
    [InlineData("gate-chat-second")]
    [InlineData("gate-chat-off")]
    [InlineData("gate-chat-accept")]
    [InlineData("gate-chat-silent")]
    [InlineData("gate-chat-broad")]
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
    [InlineData("repeat")]
    [InlineData("repeat-off")]
    [InlineData("declaration-repeat")]
    [InlineData("repeat-first")]
    [InlineData("repeat-retry")]
    [InlineData("repeat-revoked")]
    [InlineData("repeat-edited")]
    [InlineData("repeat-foreign")]
    [InlineData("repeat-case")]
    [InlineData("repeat-deleted")]
    [InlineData("repeat-superseded")]
    [InlineData("declaration-repeat-retry")]
    [InlineData("repeat-uncertain")]
    [InlineData("repeat-namesake-first")]
    [InlineData("repeat-namesake-retry")]
    [InlineData("declaration-repeat-namesake")]
    [InlineData("repeat-bare")]
    [InlineData("repeat-namesake-distinct")]
    [InlineData("repeat-namesake-preserve-off")]
    [InlineData("repeat-namesake-defer-off")]
    [InlineData("repeat-clause-revoked")]
    [InlineData("repeat-clause")]
    [InlineData("repeat-missing-person")]
    [InlineData("repeat-entities-first")]
    [InlineData("declaration-repeat-disputed")]
    [InlineData("embedded-connected")]
    [InlineData("embedded-direct")]
    [InlineData("embedded-chat")]
    [InlineData("embedded-three-ranked")]
    [InlineData("embedded-declaration")]
    [InlineData("embedded-declaration-direct")]
    [InlineData("embedded-declaration-ranked")]
    [InlineData("embedded-gate-accept")]
    [InlineData("embedded-gate-chat-reject")]
    [InlineData("embedded-gate-late-claim")]
    [InlineData("embedded-gate-late-actor")]
    [InlineData("embedded-gate-late-anchor")]
    [InlineData("embedded-gate-refuse")]
    [InlineData("embedded-small")]
    [InlineData("embedded-off")]
    [InlineData("embedded-plain")]
    [InlineData("embedded-edited")]
    [InlineData("embedded-change")]
    [InlineData("embedded-foreign")]
    [InlineData("embedded-reversed")]
    [InlineData("embedded-rival")]
    [InlineData("embedded-declaration-intervening")]
    public async Task Additive_person_activities_need_both_citations_and_their_role(string mode)
    {
        bool embedded = mode.StartsWith("embedded-", StringComparison.Ordinal);
        if (embedded) mode = mode["embedded-".Length..];
        bool second = mode == "gate-chat-second";
        string source = second ? "Ravi Hill" : "Alma Reed";
        string actor = second ? "Anita King" : "Dana Moore";
        bool restricted = mode.StartsWith("literal-", StringComparison.Ordinal);
        bool declaration = mode.StartsWith("declaration", StringComparison.Ordinal) || mode == "literal-declaration";
        bool repeating = mode.Contains("repeat", StringComparison.Ordinal);
        bool namesake = mode.Contains("repeat-namesake", StringComparison.Ordinal);
        bool repeatedClause = mode is "repeat-clause" or "repeat-clause-revoked";
        string repeatedValue = mode is "repeat-first" or "repeat-namesake-first" ? "clocks" :
            mode == "repeat-namesake-distinct" ? "watches" : "bicycles";
        string spelling = mode == "repeat-case" ? actor.ToUpperInvariant() : actor;
        string repetition = $"{spelling}, {source}'s sister, repairs {repeatedValue}.";
        if (mode == "repeat-uncertain") repetition = "Maybe " + repetition;
        if (namesake) repetition = $"Another {spelling} repairs {repeatedValue}.";
        if (mode == "repeat-bare") repetition = $"{spelling} repairs {repeatedValue}.";
        if (repeatedClause) repetition = $"{spelling}, who repairs {repeatedValue}, is {source}'s sister.";
        bool limitedPage = mode.StartsWith("three-ranked", StringComparison.Ordinal);
        string first = declaration ? $"{actor} is {source}'s sister." : $"{source}'s sister {actor} paints flowers.";
        string later = embedded ? $"{actor}, who repairs clocks, is {source}'s sister." :
            $"{actor}, {source}'s sister, repairs clocks.";
        string final = mode switch
        {
            "plain" or "small-plain" or "small-category-plain" or "declaration-plain" =>
                "Dana Moore, the sister of Alma Reed, repairs bicycles.",
            "change" or "small-change" => "Dana Moore, the sister of Alma Reed, now repairs bicycles.",
            "gate-chat-second" => $"{source}'s sister {actor} also repairs bicycles.",
            _ => "Dana Moore, the sister of Alma Reed, also repairs bicycles."
        };
        string oldValue = restricted ? "wall clocks" : "clocks";
        string addedValue = mode == "literal-kind" ? "clocks" :
            restricted && mode != "literal-partial" ? "desk clocks" : "bicycles";
        later = later.Replace("repairs clocks.", $"repairs {oldValue}.", StringComparison.Ordinal);
        final = final.Replace("repairs bicycles.", $"repairs {addedValue}.", StringComparison.Ordinal);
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
            .Returns(declaration
                ? Reply(ObserveName(source), ObserveName(actor), ObserveFact($"{source} | sister | {actor}", first))
                : Reply(ObserveName(source), ObserveName(actor), ObserveFact($"{source} | sister | {actor}", first),
                    ObserveFact($"{actor} | paints | flowers", first)),
                Reply(ObserveName(actor), ObserveFact($"{actor} | repairs | {oldValue}", later)),
                Reply(ObserveName(actor), ObserveFact($"{actor} | repairs | {addedValue}", final)));
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<string>().StartsWith(actor, StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } : [1, 0, 0, 0]);
        await using var host = Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true,
            vectors: vectors, configure: services => services.Configure<IdentityResolutionOptions>(o =>
            {
                o.ConfirmPeopleByPriorFact = true;
                o.ObserveQuotedFamilyIntroductions = true;
                o.ConfirmPeopleByFamilyDeclaration = declaration;
                o.ConfirmPeopleByRelativeClause = embedded || repeatedClause;
                o.ObserveQuotedFamilyDeclarations = declaration;
                o.PreserveRepeatedRoles = repeating && mode is not ("repeat-off" or "repeat-namesake-preserve-off");
                o.DeferUncertainPersonReferences = repeatedClause || (namesake && mode != "repeat-namesake-defer-off") ||
                    mode is "repeat-uncertain" or "repeat-bare";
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
        var a = (await store.FindByTripleAsync(actor, "repairs", oldValue, Scope))!;
        var b = (await store.FindByTripleAsync(actor, "repairs", addedValue, Scope))!;
        var original = (await store.FindByTripleAsync(actor, "paints", "flowers", Scope))!;
        var holder = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains(actor));
        (await store.GetPersonDetailsAsync([holder.EntityId], [], 8, Scope)).Select(f => f.FactId)
            .Should().Contain([a.FactId, b.FactId]);
        if (restricted)
        {
            await CheckLiteralSet(host, mode, role, a, b);
            return;
        }
        if (repeating)
        {
            var previous = repeatedValue == "clocks" ? a : b;
            client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
                .Returns(Reply(ObserveName(spelling), ObserveFact($"{spelling} | repairs | {repeatedValue}", repetition)));
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (c:Conversation {id:'conversation'}), (b:Message {id:'turn-3'})
                CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'turn-4', role:'user', content:$text,
                    conversation_id:c.id, session_id:c.session_id, timestamp:b.timestamp+duration('PT5S'),
                    embedding:[1.0,0.0,0.0,0.0]})
                """, new { text = repetition }));
            var next = InitialTurn(repetition) with { MessageId = "turn-4", TimestampUtc = DateTimeOffset.UtcNow };
            var input = await stage.ExtractAsync([next], ExtractionTypes.All, Scope);
            if (repeatedClause)
            {
                input.RelativeClause.Should().BeTrue();
                if (mode == "repeat-clause-revoked")
                    (await store.InvalidateAsync(role.FactId, Scope)).Should().BeTrue();
                Func<Task> collision = () => save.PersistAsync(input, Scope.OwnerId);
                await collision.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
                (await store.GetByIdAsync(previous.FactId))!.SourceMessageIds.Should().Equal(previous.SourceMessageIds);
                (await StoredDecisions()).Should().NotContain(d => d.Observation.SourceMessageIds.Contains("turn-4"));
                return;
            }
            if (mode == "repeat-entities-first")
            {
                await save.PersistAsync(input with { RawFacts = [], FilteredFacts = [] }, Scope.OwnerId);
                Func<Task> reuse = () => save.PersistAsync(input, Scope.OwnerId);
                await reuse.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
                (await store.GetByIdAsync(previous.FactId))!.SourceMessageIds.Should().Equal("turn-3");
                return;
            }
            if (mode == "declaration-repeat-disputed")
                (await store.InvalidateAsync(role.FactId, Scope)).Should().BeTrue();
            if (mode == "repeat-revoked") (await store.InvalidateAsync(previous.FactId, Scope)).Should().BeTrue();
            for (int attempt = 0; attempt < (mode.EndsWith("-retry", StringComparison.Ordinal) ? 2 : 1); ++attempt)
            {
                var persisted = await save.PersistAsync(input, Scope.OwnerId);
                var current = (await store.GetByIdAsync(previous.FactId))!;
                (await services.GetRequiredService<IMessageRepository>().GetByIdAsync("turn-4"))!.Content.Should().Be(repetition);
                if (mode == "repeat-namesake-distinct")
                {
                    current.SourceMessageIds.Should().Equal(previous.SourceMessageIds);
                    var distinct = await store.FindByTripleAsync(actor, "repairs", repeatedValue, Scope);
                    distinct!.SourceMessageIds.Should().Equal("turn-4");
                    distinct.FactId.Should().NotBe(previous.FactId);
                    (await store.GetPersonDetailsAsync([holder.EntityId], [], 8, Scope))
                        .Should().NotContain(f => f.FactId == distinct.FactId);
                    return;
                }
                if (mode is "repeat-off" or "repeat-namesake-preserve-off" or "repeat-namesake-defer-off")
                {
                    current.SourceMessageIds.Should().Equal("turn-4");
                    return;
                }
                current.SourceMessageIds.Should().Equal(previous.SourceMessageIds);
                current.OwnerId.Should().Be(previous.OwnerId);
                current.Confidence.Should().Be(previous.Confidence);
                JsonSerializer.Serialize(current.Metadata).Should().Be(JsonSerializer.Serialize(previous.Metadata));
                var outcome = persisted.Outcomes.Single(o => o.Stage == IngestionStage.Persistence && o.Kind == MemoryItemKind.Fact);
                outcome.Status.Should().Be(IngestionItemStatus.Skipped);
                outcome.ErrorCode.Should().Be(AgentMemory.Abstractions.Exceptions.MemoryErrorCodes.FactCitationPreserved);
                outcome.PersistedId.Should().BeNull();
                outcome.Closed.Should().BeEmpty();
                if (mode == "repeat-revoked") current.InvalidatedAtUtc.Should().NotBeNull();
            }
            var actorPlan = input.IdentityPlans.Single(p => p.Decision.Observation.Name == spelling);
            var saved = (await StoredDecisions()).Single(d => d.DecisionId == actorPlan.Decision.DecisionId);
            if (namesake || mode is "repeat-bare" or "repeat-uncertain" or "declaration-repeat-disputed")
                saved.ConfirmedEntityId.Should().BeNull();
            if (mode is "declaration-repeat" or "declaration-repeat-retry")
                saved.ConfirmedEntityId.Should().Be(holder.EntityId);
            var bindings = await fixture.TransactionRunner.ReadAsync(async runner =>
            {
                var cursor = await runner.RunAsync("""
                    MATCH (:IdentityFactBinding)-[:DECIDED_BY]->(d:IdentityDecision {id:$id})
                    RETURN count(*) AS total
                    """, new { id = saved.DecisionId });
                return ValueExtensions.As<long>((await cursor.SingleAsync())["total"]);
            });
            bindings.Should().Be(0);
            if (namesake || mode == "repeat-bare")
            {
                saved.Status.Should().Be(IdentityDecisionKind.Pending);
                saved.Observation.SourceMessageIds.Should().Equal("turn-4");
                (await store.GetPersonDetailsAsync([holder.EntityId], [], 8, Scope)).Select(f => f.FactId)
                    .Should().Contain([a.FactId, b.FactId]);
            }
            if (mode == "repeat-missing-person")
            {
                (await store.DeleteAsync(previous.FactId, Scope)).Should().BeTrue();
                Func<Task> stripped = () => save.PersistAsync(input with { RawEntities = [], IdentityPlans = [] }, Scope.OwnerId);
                await stripped.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
                (await store.FindByTripleAsync(actor, "repairs", repeatedValue, Scope)).Should().BeNull();
                return;
            }
            if (mode is "repeat-deleted" or "repeat-superseded")
            {
                if (mode == "repeat-deleted") (await store.DeleteAsync(previous.FactId, Scope)).Should().BeTrue();
                else (await store.SupersedeAsync(previous.FactId, a.FactId, Scope)).Should().BeTrue();
                var replay = await save.PersistAsync(input, Scope.OwnerId);
                replay.Outcomes.Should().ContainSingle(o => o.Kind == MemoryItemKind.Fact &&
                    o.Status == IngestionItemStatus.Skipped && o.PersistedId == null);
                var historical = await store.FindByTripleAsync(actor, "repairs", repeatedValue, Scope);
                if (mode == "repeat-deleted") historical.Should().BeNull();
                else
                {
                    historical!.FactId.Should().Be(previous.FactId);
                    historical.SourceMessageIds.Should().Equal("turn-3");
                    historical.InvalidatedAtUtc.Should().NotBeNull();
                    historical.ValidUntil.Should().NotBeNull();
                }
                return;
            }
            if (mode is "repeat-uncertain" or "repeat-case" or "declaration-repeat-disputed") return;
        }
        string? edit = (declaration ? mode.Replace("declaration-", "", StringComparison.Ordinal) : mode) switch
        {
            "edited" or "small-edited" or "three-ranked-edited" or "repeat-edited" => "MATCH (m:Message {id:'turn-2'}) SET m.content='Withdrawn.'",
            "edit" => "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'",
            "moved-intro" => "MATCH (m:Message {id:'turn-1'}) SET m.session_id='another'",
            "tool" => "MATCH (m:Message {id:'turn-2'}) SET m.tool_call_ids=['call']",
            "reversed" => "MATCH (m:Message {id:'turn-2'}),(p:Message {id:'turn-3'}) SET m.timestamp=p.timestamp+duration('PT1S')",
            "foreign" or "repeat-foreign" => "MATCH (m:Message {id:'turn-3'}) CREATE (:Conversation {id:'other',user_id:'foreign'})-[:HAS_MESSAGE]->(m)",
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
        if (broadRanked || mode.StartsWith("small-category", StringComparison.Ordinal))
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (f:Fact {id:$id}) SET f.embedding=[1.0,0.0,0.0,0.0]", new { id = original.FactId }));
        if (mode == "revoked") (await store.InvalidateAsync(a.FactId, Scope)).Should().BeTrue();
        if (mode == "three-ranked-other")
        {
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (f:Fact {id:$id}) SET f.embedding=[0.8,0.6,0.0,0.0]", new { id = original.FactId }));
            await store.UpsertAsync(new Fact
            {
                FactId = "unrelated", OwnerId = Scope.OwnerId, Subject = "Lou Ames", Predicate = "grows",
                Object = "flowers", CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1, Embedding = [0, 1, 0, 0]
            });
        }

        bool gated = mode.StartsWith("gate-", StringComparison.Ordinal);
        bool lateClaim = mode.StartsWith("gate-late-", StringComparison.Ordinal);
        bool judgeChat = mode.StartsWith("gate-chat-", StringComparison.Ordinal);
        var gate = new AnswerGate(mode switch
        {
            "gate-accept" or "gate-chat-accept" or "gate-accept-broad" => "all",
            _ when lateClaim => "all",
            "gate-unavailable" => "unavailable",
            "gate-chat-silent" => "silent",
            _ when judgeChat => "chat",
            _ => "neither"
        });
        if (lateClaim)
            gate.BeforeVote = async () =>
            {
                if (mode is "gate-late-actor" or "gate-late-anchor")
                {
                    await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                        CREATE (:Entity {id:'company',owner_id:$owner,type:'ORGANIZATION',name:'Warehouse',
                            aliases:[$alias],created_at:datetime(),confidence:1.0})
                        """, new { owner = Scope.OwnerId, alias = mode == "gate-late-actor" ? actor : source }));
                    return;
                }
                await store.UpsertAsync(new Fact
                {
                    FactId = "late", OwnerId = Scope.OwnerId, Subject = actor, Predicate = "collects",
                    Object = "stamps", CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
                });
            };
        await using var judgeHost = !gated ? null : Host(conversationalPolicies: true,
            configure: s =>
            {
                s.Configure<IdentityResolutionOptions>(o => o.ConfirmPeopleByPriorFact = true);
                s.AddSingleton<IMemoryGate>(gate);
                s.AddAgentMemoryGate(o =>
                {
                    o.WideLimit = 4;
                    o.JudgeVerifiedPersonAnswers = true;
                    o.OmitRejectedPersonActivity = judgeChat && mode != "gate-chat-off";
                });
            });
        int finalChecks = 0;
        var intercepted = new BeforeRelatedRead(fixture.TransactionRunner, () => Task.CompletedTask);
        if (mode == "three-ranked-late")
            intercepted.Decorate = actual =>
            {
                var proxy = Substitute.For<IAsyncQueryRunner>();
                async Task<IResultCursor> RunAsync(string query, object parameters)
                {
                    if (query == PersonDetailQueries.SelectedPersonDecisions && ++finalChecks == 1)
                        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                            "MATCH (m:Message {id:'turn-3'}) SET m.content='Withdrawn.'"));
                    return await actual.RunAsync(query, parameters);
                }
                proxy.RunAsync(Arg.Any<string>(), Arg.Any<object>())
                    .Returns(call => RunAsync(call.Arg<string>(), call.ArgAt<object>(1)));
                proxy.RunAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object?>>())
                    .Returns(call => RunAsync(call.Arg<string>(), call.ArgAt<object>(1)));
                return proxy;
            };
        await using var alteredRead = mode is "declaration-read-off" or "three-ranked-late"
            ? Host(conversationalPolicies: true, vectors: vectors, configure: s =>
            {
                s.Configure<IdentityResolutionOptions>(o => o.ConfirmPeopleByPriorFact = true);
                if (mode == "three-ranked-late") s.AddSingleton<INeo4jTransactionRunner>(intercepted);
            }) : null;
        await using var read = (alteredRead ?? judgeHost ?? host).CreateAsyncScope();
        string question = mode switch
        {
            "direct" or "declaration-direct" => "What does Dana Moore repair?",
            "small-category-other-verb" => "Which clocks does Alma Reed's sister collect?",
            "small-category-other-person" => "Which clocks does Lana Vale's sister repair?",
            "small-category" or "small-category-plain" or "small-category-off" => "Which clocks does Alma Reed's sister repair?",
            "broad" or "broad-ranked-intervening" or "broad-ranked-off" or "gate-chat-broad" => "What does Alma Reed's sister do?",
            "gate-accept-broad" or "gate-late-broad" => $"What does {source}'s sister do?",
            _ => $"What does {source}'s sister repair?"
        };
        bool chat = mode == "chat" || judgeChat;
        bool small = mode.StartsWith("small", StringComparison.Ordinal) || broadRanked;
        var options = new RecallOptions
        {
            Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
            VerifyRankedPersonActions = true, VerifyPersonActionSources = true, VerifyReviewedPersonActions = true,
            CompleteRankedPersonPair = mode != "three-ranked-off", PrioritizeVerifiedPersonAction = !limitedPage,
            IncludeAdditivePersonActions = mode is not ("off" or "off-ranked" or "broad-ranked-off" or "small-category-off"),
            MaxFacts = small ? 2 : mode == "three" || limitedPage || declaration ? 3 : 4,
            MaxRelatedPersonFacts = mode == "limited" ? 1 : 3,
            MaxRelevantMessages = chat ? 4 : 0, MaxRecentMessages = chat ? 4 : 0,
            ValidTime = ValidTimeMode.Current, MaxEntities = 0, MaxRelationships = 0,
            MaxPreferences = 0, MaxTraces = 0, EventDetails = false, MinSimilarityScore = 0
        };
        var request = new RecallRequest
        {
            UserId = Scope.OwnerId, SessionId = chat ? "scenario" : "other", Query = question, Question = question,
            QueryEmbedding = chat ? [1, 0, 0, 0] :
                small || limitedPage || mode is "ranked" or "off-ranked" or "declaration-ranked" ? [0, 1, 0, 0] : [],
            Options = options
        };
        var namePages = new System.Collections.Concurrent.ConcurrentQueue<ActivitySpanId>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s == AgentMemoryDiagnostics.Source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a =>
            {
                if (a.OperationName == "memory.db.query" &&
                    a.GetTagItem("db.query.fingerprint") as string == "PersonDetailQueries.NamesPage")
                    namePages.Enqueue(a.ParentSpanId);
            }
        };
        if (mode is "connected" or "declaration") ActivitySource.AddActivityListener(listener);
        var result = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(request);
        if (mode is "connected" or "declaration")
        {
            // Read the directory once for both actions, then once more after
            // refreshing the group. Separate transactions do their own reads.
            namePages.GroupBy(id => id).Max(g => g.Count()).Should().Be(2);
        }
        var ids = result.Context.RelevantFacts.Items.Select(f => f.FactId).ToArray();
        ids.Should().OnlyHaveUniqueItems().And.HaveCountLessThanOrEqualTo(options.MaxFacts);
        if (gated)
        {
            var candidate = gate.Calls.Single().Candidates.Single(c => c.MemoryType == "semantic" && c.Text.Contains("repairs | clocks"));
            candidate.Text.Should().Contain($"sister | {actor}").And.Contain("repairs | clocks")
                .And.Contain("repairs | bicycles");
            if (mode == "gate-refuse") ids.Should().BeEmpty();
            if (lateClaim)
            {
                await using var fresh = host.CreateAsyncScope();
                var now = await fresh.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(request);
                now.Context.RelevantFacts.Items.Should().BeEmpty();
                ids.Should().BeEmpty();
                result.Context.RelevantFacts.RankedItems.Should().BeEmpty();
                MemoryContextFormatter.FormatRecallResult(result).Should().NotContain("clocks").And.NotContain("bicycles");
                return;
            }
            if (mode == "gate-accept-broad")
            {
                ids.Should().BeEquivalentTo([role.FactId, a.FactId, b.FactId, original.FactId]);
                return;
            }
        }
        if (judgeChat)
        {
            bool excerpt = mode is "gate-chat-reject" or "gate-chat-second";
            var sent = gate.Calls.Single().Conversation;
            sent.Should().Contain(m => m.Text == later).And.Contain(m => m.Text == final);
            var messages = services.GetRequiredService<IMessageRepository>();
            (await messages.GetByIdAsync("turn-2"))!.Content.Should().Be(later);
            (await messages.GetByIdAsync("turn-3"))!.Content.Should().Be(final);
            string expectedA = !excerpt ? later : embedded ? $"{actor} […] is {source}'s sister." :
                $"{actor}, {source}'s sister, […]";
            string expectedB = !excerpt ? final : second ? $"{source}'s sister {actor} […]" : $"{actor}, the sister of {source}, […]";
            foreach (var section in new[] { result.Context.RecentMessages, result.Context.RelevantMessages })
            {
                section.Items.Should().Contain(m => m.Content == first);
                section.Items.Should().Contain(m => m.MessageId == "turn-2" && m.Content == expectedA);
                section.Items.Should().Contain(m => m.MessageId == "turn-3" && m.Content == expectedB);
            }
            var prompt = MemoryContextFormatter.FormatRecallResult(result);
            prompt.Should().Contain("flowers");
            if (excerpt) prompt.Should().NotContain("clocks").And.NotContain("bicycles");
            else prompt.Should().Contain("clocks").And.Contain("bicycles");
            if (mode == "gate-chat-accept") ids.Should().Contain([a.FactId, b.FactId, role.FactId]);
            else if (mode != "gate-chat-silent") ids.Should().BeEmpty();
            return;
        }
        if (namesake || mode == "repeat-bare")
        {
            // The unresolved alternative still blocks a confident answer.
            ids.Should().NotContain(id => id == a.FactId || id == b.FactId);
        }
        else if (mode is "repeat" or "repeat-first" or "repeat-retry" or "declaration-repeat" or "declaration-repeat-retry")
        {
            ids.Should().Contain([role.FactId, a.FactId, b.FactId]);
            MemoryContextFormatter.FormatRecallResult(result).Should().Contain("clocks").And.Contain("bicycles");
        }
        else if (mode is "three-ranked" or "declaration" or "declaration-direct" or "declaration-ranked")
        {
            ids.Should().BeEquivalentTo([role.FactId, a.FactId, b.FactId]);
            MemoryContextFormatter.FormatRecallResult(result).Should().Contain("clocks").And.Contain("bicycles");
        }
        else if (mode == "three-ranked-other")
            ids.Should().Equal("unrelated");
        else if (mode == "three-ranked-late")
        {
            finalChecks.Should().BeGreaterThan(0);
            ids.Should().Equal(original.FactId);
        }
        else if (mode == "three-ranked-off")
            ids.Should().Equal(original.FactId);
        else if (declaration || limitedPage)
            ids.Should().NotContain(id => id == a.FactId || id == b.FactId);
        else if (mode is "connected" or "broad" or "direct" or "ranked" or "chat" or "three" or "gate-accept" or "gate-unavailable")
        {
            ids.Should().Contain([role.FactId, a.FactId, b.FactId]);
            if (mode == "broad") ids.Should().Contain(original.FactId);
            MemoryContextFormatter.FormatRecallResult(result).Should().Contain("clocks").And.Contain("bicycles");
        }
        else if (mode is "broad-ranked-off" or "small-category-off" or "small-category-other-verb" or "small-category-other-person")
            ids.Should().BeEquivalentTo([a.FactId, b.FactId]);
        else if (mode is "small-category" or "small-category-plain")
            ids.Should().NotContain(id => id == a.FactId || id == b.FactId);
        else if (mode == "repeat-revoked")
            ids.Should().NotContain(b.FactId);
        else if (mode == "revoked")
            ids.Should().NotContain(a.FactId);
        else
            ids.Should().NotContain([a.FactId, b.FactId]);
    }

    private async Task CheckLiteralSet(ServiceProvider host, string mode, Fact role, Fact first, Fact second)
    {
        string subject = mode == "literal-direct" ? role.Object : $"{role.Subject}'s {role.Predicate}";
        async Task<RecallResult> Ask(string what, int slots = 3, bool enabled = true, string? target = null,
            string? owner = null, AnswerGate? gate = null, bool joint = true, bool projected = false,
            INeo4jTransactionRunner? duringRead = null, int activities = 3)
        {
            string question = $"{what} does {target ?? subject} repair?";
            await using var gated = gate is null && duringRead is null ? null : Host(conversationalPolicies: true, configure: s =>
            {
                s.Configure<IdentityResolutionOptions>(o =>
                {
                    o.ConfirmPeopleByPriorFact = true;
                    o.ConfirmPeopleByFamilyDeclaration = mode == "literal-declaration";
                });
                if (duringRead is not null) s.AddSingleton(duringRead);
                if (gate is null) return;
                s.AddSingleton<IMemoryGate>(gate);
                s.AddAgentMemoryGate(o => { o.WideLimit = 4; o.JudgeVerifiedPersonAnswers = joint; });
            });
            await using var view = (gated ?? host).CreateAsyncScope();
            var reader = view.ServiceProvider.GetRequiredService<IMemoryService>();
            return await reader.RecallAsync(new RecallRequest
            {
                UserId = owner ?? Scope.OwnerId, SessionId = "other", Query = question, Question = question, QueryEmbedding = [],
                Options = new RecallOptions
                {
                    Scope = owner is null ? Scope : MemoryScope.For(owner, false), PersonDetails = true,
                    PersonActionOnly = true, IncludeRelatedActivities = true, IncludeAdditivePersonActions = enabled,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = true, VerifyReviewedPersonActions = true,
                    MaxFacts = slots, MaxRelatedPersonFacts = activities, ValidTime = ValidTimeMode.Current, EventDetails = false,
                    Projection = projected ? new MemoryProjectionOptions { AnnotateMatchQuality = true } : MemoryProjectionOptions.Default,
                    MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxRelationships = 0,
                    MaxPreferences = 0, MaxTraces = 0
                }
            });
        }
        void Complete(RecallResult answer)
        {
            answer.Context.RelevantFacts.Items.Select(f => f.FactId).Should().BeEquivalentTo(
                [role.FactId, first.FactId, second.FactId]);
            MemoryContextFormatter.FormatRecallResult(answer).Should().Contain(first.Object).And.Contain(second.Object);
        }
        void Refused(RecallResult answer) => answer.Context.RelevantFacts.Items.Should()
            .NotContain(f => f.FactId == first.FactId || f.FactId == second.FactId);

        Complete(await Ask("What"));
        Refused(await Ask("Which clocks", enabled: false));
        Refused(await Ask("Which clocks", slots: 2));
        Refused(await Ask("Which clocks", activities: 1));
        Refused(await Ask("Which clocks", target: "Leon Gray"));
        Refused(await Ask("Which clocks", owner: "different"));
        Refused(await Ask("Which locks"));
        Refused(await Ask("Which clocks", target: subject + " previously"));
        if (mode == "literal-partial")
        {
            Refused(await Ask("Which clocks"));
            Refused(await Ask("Which bicycles"));
            return;
        }
        using var checks = new FluentAssertions.Execution.AssertionScope();
        Complete(await Ask("Which clocks"));
        if (mode == "literal-kind") Refused(await Ask("What kinds of clocks"));
        else Complete(await Ask("What kinds of clocks"));
        if (mode == "literal-related")
        {
            var vote = new AnswerGate("desk");
            Complete(await Ask("Which clocks", gate: vote));
            vote.Calls.Single().Candidates.Should().ContainSingle(c => c.MemoryType == "semantic" &&
                c.Text.Contains("wall clocks") && c.Text.Contains("desk clocks") && c.Text.Contains("sister | "));
            Refused(await Ask("Which clocks", gate: new AnswerGate("desk"), joint: false));
            Refused(await Ask("Which clocks", gate: new AnswerGate("desk"), projected: true));
            Refused(await Ask("Which clocks", slots: 2, gate: new AnswerGate("all"), joint: false));
            Refused(await Ask("Which clocks", slots: 2, gate: new AnswerGate("all")));
            Refused(await Ask("Which clocks", gate: new AnswerGate("neither")));
            var withdrawn = new AnswerGate("all")
            {
                BeforeVote = async () => await fixture.TransactionRunner.WriteAsync(async runner =>
                    await runner.RunAsync("MATCH (m:Message {id:'turn-3'}) SET m.content='Withdrawn.'"))
            };
            Refused(await Ask("Which clocks", gate: withdrawn));
            withdrawn.Calls.Should().ContainSingle();
        }
        if (mode == "literal-declaration")
        {
            int checksStarted = 0;
            var late = new BeforeRelatedRead(fixture.TransactionRunner, () => Task.CompletedTask);
            late.Decorate = actual =>
            {
                var proxy = Substitute.For<IAsyncQueryRunner>();
                async Task<IResultCursor> RunAsync(string query, object parameters)
                {
                    if (query == PersonDetailQueries.SelectedPersonDecisions && ++checksStarted == 1)
                        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                            MATCH (c:Conversation {id:'conversation'}), (b:Message {id:'turn-2'})
                            CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'between', role:'user', content:'Another topic.',
                                conversation_id:c.id, session_id:c.session_id, timestamp:b.timestamp+duration('PT10S')})
                            """));
                    return await actual.RunAsync(query, parameters);
                }
                proxy.RunAsync(Arg.Any<string>(), Arg.Any<object>())
                    .Returns(call => RunAsync(call.Arg<string>(), call.ArgAt<object>(1)));
                proxy.RunAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object?>>())
                    .Returns(call => RunAsync(call.Arg<string>(), call.ArgAt<object>(1)));
                return proxy;
            };
            Refused(await Ask("Which clocks", duringRead: late));
            checksStarted.Should().BePositive();
        }
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
            "MATCH (m:Message {id:'turn-3'}) SET m.content='Withdrawn.'"));
        Refused(await Ask("Which clocks"));
    }
}
