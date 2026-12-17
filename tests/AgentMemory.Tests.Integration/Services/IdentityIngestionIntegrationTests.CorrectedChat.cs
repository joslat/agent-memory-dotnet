using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Services;
using AgentMemory.Neo4j.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task An_unfamiliar_predicate_cannot_disqualify_an_activity_by_spelling(bool enabled, bool failRead)
    {
        int calls = 0;
        var intercepted = new BeforeRelatedRead(fixture.TransactionRunner, () => Task.CompletedTask);
        await using var host = Host(conversationalPolicies: true, configure: services =>
        {
            services.AddSingleton<INeo4jTransactionRunner>(intercepted);
            services.Configure<IdentityResolutionOptions>(o =>
            {
                o.ConfirmPeopleByPriorFact = true;
                o.PreserveRepeatedRoles = enabled;
            });
        });
        await using var scope = host.CreateAsyncScope();
        var facts = scope.ServiceProvider.GetRequiredService<IFactRepository>();
        await facts.UpsertAsync(new Fact
        {
            FactId = "link", Subject = "Amy Cook", Predicate = "bandmate", Object = "Lila Lake",
            OwnerId = Scope.OwnerId, CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1, Embedding = [1, 0, 0, 0]
        });
        await facts.UpsertAsync(new Fact
        {
            FactId = "activity", Subject = "Lila Lake", Predicate = "sews", Object = "bags",
            OwnerId = Scope.OwnerId, CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1, Embedding = [1, 0.1f, 0, 0]
        });
        intercepted.DecorateSingle = actual =>
        {
            var proxy = Substitute.For<IAsyncQueryRunner>();
            Task<IResultCursor> Run(string query, object parameters)
            {
                if (query == AgentMemory.Neo4j.Queries.PersonDetailQueries.ContestedRoles)
                {
                    calls++;
                    if (failRead) throw new InvalidOperationException("Dispute lookup unavailable");
                }
                return actual.RunAsync(query, parameters);
            }
            proxy.RunAsync(Arg.Any<string>(), Arg.Any<object>())
                .Returns(call => Run(call.Arg<string>(), call.ArgAt<object>(1)));
            proxy.RunAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object?>>())
                .Returns(call => Run(call.Arg<string>(), call.ArgAt<object>(1)));
            return proxy;
        };
        var result = await scope.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
        {
            UserId = Scope.OwnerId, SessionId = "elsewhere", Query = "What does Amy Cook's bandmate repair?",
            QueryEmbedding = [1, 0, 0, 0], Options = new RecallOptions
            {
                Scope = Scope, PersonDetails = true, PersonActionOnly = true, VerifyRankedPersonActions = true,
                MaxRelatedPersonFacts = 2, ValidTime = ValidTimeMode.Current, MaxFacts = 2,
                MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxRelationships = 0,
                MaxEntities = 0, MaxTraces = 0, MaxPreferences = 0, EventDetails = false
            }
        });
        calls.Should().Be(enabled ? 1 : 0);
        string[] expected = enabled && failRead ? ["activity"] : ["link", "activity"];
        result.Context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal(expected);
    }

    [Theory]
    [InlineData(true, "Pat Dale, Bea Wells's cousin, repairs clocks.", "Pat Dale, Bea Wells's cousin, […]")]
    [InlineData(false, "Pat Dale, Bea Wells's cousin, repairs clocks.", "Pat Dale, Bea Wells's cousin, […]")]
    [InlineData(true, "Bea Wells's cousin is Pat Dale. Pat Dale repairs clocks.", "Bea Wells's cousin is Pat Dale. […]")]
    [InlineData(false, "Bea Wells's cousin is Pat Dale. Pat Dale repairs clocks.", "Bea Wells's cousin is Pat Dale. […]")]
    [InlineData(false, "Pat Dale repairs clocks.  Pat Dale is the cousin of Bea Wells.", "[…]  Pat Dale is the cousin of Bea Wells.")]
    [InlineData(false, "Pat Dale repairs clocks.", "[…]")]
    // Keep the entire ambiguous subject in the excerpt. The exact action
    // was corrected independently of deciding which Pat the writer meant.
    [InlineData(true, "Another Pat Dale (Bea Wells's cousin) repairs clocks.", "Another Pat Dale (Bea Wells's cousin) […]", "distinct")]
    [InlineData(false, "Bea Wells's cousin is Pat Dale. Pat Dale never repairs clocks.", null)]
    [InlineData(false, "Bea Wells's cousin is Pat Dale. \"Pat Dale repairs clocks.\"", null)]
    [InlineData(false, "Bea Wells's cousin is Pat Dale. Lee Hill repairs clocks.", null)]
    [InlineData(false, "Bea Wells's cousin is Pat Dale. Pat Dale repairs clocks.", null, "foreign")]
    [InlineData(false, "Bea Wells's cousin is Pat Dale. Pat Dale repairs clocks.", null, "second-withdrawal")]
    [InlineData(false, "Bea Wells's cousin is Pat Dale. Pat Dale repairs clocks.", null, "change")]
    [InlineData(true, "Bea Wells's cousin Pat Dale repairs clocks.", "Bea Wells's cousin Pat Dale […]", "overlap")]
    [InlineData(true, "Bea Wells’s cousin, Pat Dale, repairs clocks.", "Bea Wells’s cousin, Pat Dale, […]", "overlap")]
    [InlineData(true, "Another Pat Dale (Bea Wells's cousin) repairs clocks.", null, "foreign")]
    [InlineData(true, "A different Pat Dale, the cousin of Bea Wells, repairs clocks.", "A different Pat Dale, the cousin of Bea Wells, […]", "distinct")]
    [InlineData(true, "Another Pat Dale (Bea Wells's cousin) repairs clocks.", null, "change")]
    [InlineData(true, "Another Pat Dale (Bea Wells's cousin) repairs clocks.", null, "second-withdrawal")]
    [InlineData(true, "Bea Wells's cousin Pat Dale repairs clocks.", null, "overlap-ended")]
    [InlineData(true, "Bea Wells's cousin Pat Dale repairs clocks.", null, "overlap-edited")]
    [InlineData(true, "Bea Wells's cousin Pat Dale repairs clocks.", "Bea Wells's cousin Pat Dale […]", "pending")]
    [InlineData(true, "Bea Wells's cousin Pat Dale repairs clocks.", "Bea Wells's cousin Pat Dale […]", "pending-overlap")]
    [InlineData(true, "Bea Wells’s cousin, Pat Dale, repairs clocks.", "Bea Wells’s cousin, Pat Dale, […]", "pending-overlap")]
    [InlineData(true, "Bea Wells's bandmate Pat Dale repairs clocks.", "Bea Wells's bandmate Pat Dale […]", "pending-unfamiliar")]
    [InlineData(true, "Bea Wells's cousin Pat Dale repairs clocks.", null, "pending-overlap-foreign")]
    [InlineData(true, "Bea Wells's cousin Pat Dale repairs clocks.", null, "pending-overlap-ended")]
    [InlineData(true, "Bea Wells's cousin Pat Dale repairs clocks.", null, "pending-overlap-changed")]
    [InlineData(true, "Bea Wells's cousin Pat Dale repairs clocks.", "Bea Wells's cousin Pat Dale […]", "pending-overlap-reviewed")]
    [InlineData(true, "Bea Wells's cousin Pat Dale repairs clocks.", "Bea Wells's cousin Pat Dale […]", "pending-overlap-future")]
    [InlineData(true, "Bea Wells's cousin Pat Dale repairs clocks.", null, "pending-overlap-confirmed")]
    [InlineData(false, "Pat Dale, an experienced diver, repairs clocks.", "Pat Dale, an experienced diver, […]", "description")]
    [InlineData(false, "Pat Dale (the former pilot) repairs clocks.", "Pat Dale (the former pilot) […]")]
    [InlineData(false, "Pat Dale — who has a studio — repairs clocks.", "Pat Dale — who has a studio — […]")]
    [InlineData(false, "Remember the brother of Anne Brook? Pat Dale repairs clocks.",
        "Remember the brother of Anne Brook? Pat Dale […]")]
    [InlineData(false, "I mean the same Pat Dale. Pat Dale repairs clocks.", "I mean the same Pat Dale. Pat Dale […]")]
    [InlineData(false, "Pat Dale, a local diver, never repairs clocks.", null)]
    [InlineData(false, "Pat Dale, an artist, says Sam Reed repairs clocks.", null)]
    [InlineData(false, "Pat Dale, a baker and Sam Reed, repairs clocks.", null)]
    [InlineData(false, "Pat Dale, a musician, repairs clocks.", null, "foreign")]
    [InlineData(false, "Pat Dale, a musician, repairs clocks.", null, "change")]
    [InlineData(false, "Pat Dale, a musician, repairs clocks.", null, "second-withdrawal")]
    [InlineData(false, "Pat Dale, a local diver, repairs clocks.", null, "edited-description")]
    public async Task A_corrected_activity_leaves_the_other_words_in_both_chat_sections(
        bool repeat, string later, string? excerpt, string control = "")
    {
        bool pending = control.StartsWith("pending", StringComparison.Ordinal);
        string relation = control == "pending-unfamiliar" ? "bandmate" : "cousin";
        string first = $"Bea Wells's {relation} is Pat Dale." + (pending ? "" : " Pat Dale carves masks.");
        await StoreTwoTurns(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'}), (a:Message {id:'turn-1'}), (b:Message {id:'turn-2'}), (s:Message {id:'source'})
            SET c.session_id='scenario', s.role='user', s.timestamp=datetime()-duration('PT3M'),
                a.role='user', a.timestamp=datetime()-duration('PT2M'), b.role='user', b.timestamp=datetime()-duration('PT1M'),
                a.embedding=[1.0,0.0,0.0,0.0], b.embedding=[1.0,0.0,0.0,0.0]
            """));
        object actor = new { op = "add", kind = "entity", text = "Pat Dale (PERSON)", quote = "Pat Dale" };
        bool split = control.Contains("overlap", StringComparison.Ordinal);
        int from = later.IndexOf("Pat Dale", StringComparison.Ordinal);
        object role = new { op = "add", kind = "fact", text = $"Bea Wells | {relation} | Pat Dale",
            quote = split ? later[..(from + "Pat Dale".Length)] : later };
        object action = new { op = "add", kind = "fact", text = "Pat Dale | repairs | clocks",
            quote = split ? later[from..] : later };
        object[] ops = repeat ? [actor, role, action] : [actor, action];
        var client = Substitute.For<AI.IChatClient>();
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops }))));
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<string>().StartsWith("Pat Dale", StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } : [1, 0, 0, 0]);
        await using var host = Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true,
            vectors: vectors, configure: services => services.Configure<IdentityResolutionOptions>(o =>
            {
                o.ConfirmPeopleByPriorFact = true;
                o.PreserveRepeatedRoles = true;
            }));
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Bea Wells", Type = "PERSON" }, new() { Name = "Pat Dale", Type = "PERSON" }],
            Facts = new ExtractedFact[] { new() { Subject = "Bea Wells", Predicate = relation, Object = "Pat Dale",
                    SourceQuoteStart = 0, SourceQuoteEnd = first.Length },
                new() { Subject = "Pat Dale", Predicate = "carves", Object = "masks",
                    SourceQuoteStart = 0, SourceQuoteEnd = first.Length } }.Take(pending ? 1 : 2).ToArray()
        }, messageId: "turn-1", content: first);
        var turn = new Message { MessageId = "turn-2", ConversationId = "conversation", SessionId = "scenario",
            Role = "user", Content = later, TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var extraction = await services.GetRequiredService<IExtractionStage>().ExtractAsync([turn], ExtractionTypes.All, Scope);
        var stored = await services.GetRequiredService<IPersistenceStage>().PersistAsync(extraction, Scope.OwnerId);
        var facts = services.GetRequiredService<IFactRepository>();
        var old = (await facts.FindByTripleAsync("Pat Dale", "repairs", "clocks", Scope))!;
        old.SourceMessageIds.Should().Equal("turn-2");
        const string correction = "Pat Dale repairs lamps.";
        if (pending)
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (c:Conversation {id:'conversation'})
                CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'turn-3', conversation_id:c.id, session_id:c.session_id,
                    timestamp:datetime(), role:'user', content:$correction, embedding:[1.0,0.0,0.0,0.0]})
                """, new { correction }));
        var replacement = await facts.UpsertAsync(new Fact
        {
            FactId = "replacement", OwnerId = Scope.OwnerId, Subject = "Pat Dale", Predicate = "repairs",
            SourceMessageIds = pending ? ["turn-3"] : [],
            Object = "lamps", Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow, Embedding = [1, 0, 0, 0]
        });
        (await facts.SupersedeAsync(old.FactId, replacement.FactId,
            control == "change" ? FactClosureReason.Change : FactClosureReason.Correction, null, Scope)).Should().BeTrue();
        if (control is "foreign" or "pending-overlap-foreign")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'turn-2'})
                CREATE (:Conversation {id:'other', user_id:'another-owner', session_id:'different'})-[:HAS_MESSAGE]->(m)
                """));
        if (control == "second-withdrawal")
        {
            var other = await facts.UpsertAsync(new Fact
            {
                FactId = "different", Subject = "Pat Dale", Predicate = "knows", Object = "Bea Wells", OwnerId = Scope.OwnerId,
                SourceMessageIds = ["turn-2"], Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow
            });
            (await facts.SupersedeAsync(other.FactId, replacement.FactId,
                FactClosureReason.Change, null, Scope)).Should().BeTrue();
        }
        var original = (await facts.FindByTripleAsync("Bea Wells", relation, "Pat Dale", Scope))!;
        original.SourceMessageIds.Should().Equal("turn-1");
        if (control == "edited-description")
        {
            later = later.Replace("diver", "pilot", StringComparison.Ordinal);
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'turn-2'}) SET m.content=$later
                """, new { later }));
        }
        if (control is "pending-overlap-ended" or "pending-overlap-future")
        {
            string claimId = stored.Outcomes.Single(o => o.Kind == MemoryItemKind.Relationship).PersistedId!;
            var until = DateTimeOffset.UtcNow.AddDays(control == "pending-overlap-future" ? 1 : 0);
            (await services.GetRequiredService<IRelationshipRepository>().EndAsync(claimId, until, Scope))
                .Should().BeTrue();
        }
        if (control == "pending-overlap-changed")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (o:IdentityRelationshipObservation)-[:SOURCE_IDENTITY]->(d:IdentityDecision)
                      -[:HAS_IDENTITY_REVISION]->(revision:IdentityDecisionRevision)
                SET revision.identity_record_json=replace(revision.identity_record_json, 'clocks', 'books')
                """));
        if (control is "pending-overlap-reviewed" or "pending-overlap-confirmed")
        {
            var actorDecision = (await StoredDecisions()).Single(d => d.Status == IdentityDecisionKind.Pending);
            var target = (await facts.GetPersonIdentitiesAsync(100, Scope))
                .Single(p => p.Surfaces.Contains("Pat Dale") && p.EntityId != actorDecision.Observation.EntityId).EntityId;
            await services.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(new()
            {
                DecisionId = actorDecision.DecisionId, OperationId = "review", ExpectedVersion = actorDecision.Version,
                Action = control == "pending-overlap-reviewed" ? IdentityReviewAction.Reject : IdentityReviewAction.Confirm,
                CandidateEntityId = target, Actor = "fixture:owner", Reason = "Review the proposed holder"
            }, Scope.OwnerId);
        }
        if (control == "pending-unfamiliar")
            await facts.UpsertAsync(new Fact
            {
                FactId = "other", OwnerId = Scope.OwnerId, Subject = "Amy Cook", Predicate = relation,
                Object = "Pat Dale", Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow, Embedding = [1, 0.1f, 0, 0]
            });
        if (control == "overlap-ended")
            (await facts.InvalidateAsync(original.FactId, Scope)).Should().BeTrue();
        if (control == "overlap-edited")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.content = m.content + ' That is wrong.'"));
        var before = (await StoredDecisions()).Select(d => (d.DecisionId, d.Version, d.Status, d.ConfirmedEntityId)).ToArray();
        if (control == "distinct" || pending && control is not ("pending-overlap-reviewed" or "pending-overlap-confirmed"))
            before.Any(d => d.Status == IdentityDecisionKind.Pending && d.ConfirmedEntityId is null).Should().BeTrue();
        await using var read = host.CreateAsyncScope();
        var reader = read.ServiceProvider.GetRequiredService<IMemoryService>();
        var messages = read.ServiceProvider.GetRequiredService<IMessageRepository>();
        if (control is "description" or "edited-description")
        {
            var history = await ((IWithdrawnStatementRepository)messages).ReadWithdrawnStatementsAsync(
                [(await messages.GetByIdAsync("turn-2"))!], Scope.OwnerId!, DateTimeOffset.UtcNow, null);
            history.Should().ContainSingle().Which.OriginalSubjectText.Should().Be(control != "edited-description");
        }
        foreach (var question in new[] { $"What does Bea Wells's {relation} repair?", "What does Pat Dale repair?" })
        {
            var request = new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "scenario", Query = question, Question = question, QueryEmbedding = [1, 0, 0, 0],
                Options = new RecallOptions { Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeDiagnostics = true,
                    IncludeRelatedActivities = true, VerifyRankedPersonActions = true, ValidTime = ValidTimeMode.Current,
                    MaxRelatedPersonFacts = 2, MaxRelevantMessages = 4, MaxRecentMessages = 4, MaxFacts = 3,
                    MaxRelationships = 0, MaxEntities = 0, MaxTraces = 0, MaxPreferences = 0, EventDetails = false }
            };
            var raw = await reader.RecallAsync(request);
            var enabled = request with { Options = request.Options with { OmitWithdrawnStatements = true } };
            var result = await reader.RecallAsync(enabled);
            if (control == "overlap" || pending && control != "pending")
            {
                await using var disabled = Host(conversationalPolicies: true,
                    configure: services => services.Configure<IdentityResolutionOptions>(o => o.ConfirmPeopleByPriorFact = true));
                await using var scope = disabled.CreateAsyncScope();
                var legacy = await scope.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(enabled);
                legacy.Context.RecentMessages.Items.Single(m => m.MessageId == "turn-2").Content.Should().Be(later);
                legacy.Context.RelevantMessages.Items.Single(m => m.MessageId == "turn-2").Content.Should().Be(later);
            }
            result.Context.RelevantFacts.Items.Select(f => f.FactId).Should()
                .Equal(raw.Context.RelevantFacts.Items.Select(f => f.FactId)).And.NotContain(old.FactId);
            if (control == "distinct")
                result.Context.RelevantFacts.Items.Select(f => f.FactId).Should().NotContain(original.FactId);
            if (pending && excerpt is not null) result.Context.RelevantFacts.Items.Select(f => f.FactId)
                .Should().NotContain(new[] { old.FactId, replacement.FactId });
            foreach (var section in new[] { raw.Context.RecentMessages, raw.Context.RelevantMessages })
                section.Items.Single(m => m.MessageId == "turn-2").Content.Should().Be(later);
            foreach (var section in new[] { result.Context.RecentMessages, result.Context.RelevantMessages })
            {
                section.Items.Single(m => m.MessageId == "turn-1").Content.Should().Be(control switch
                {
                    "overlap-ended" => "[…] Pat Dale carves masks.",
                    "overlap-edited" => first + " That is wrong.",
                    _ => first
                });
                section.Items.Single(m => m.MessageId == "turn-2").Content.Should().Be(excerpt ?? later);
                if (pending) section.Items.Single(m => m.MessageId == "turn-3").Content.Should().Be(correction);
            }
            var prompt = MemoryContextFormatter.FormatRecallResult(result);
            prompt.Should().Contain(control == "overlap-ended" ? "[…] Pat Dale carves masks." : first)
                .And.Contain(excerpt ?? later);
            if (excerpt is not null) prompt.Should().NotContain("clocks");
            if (pending) prompt.Should().Contain(correction);
            if (pending && excerpt is not null)
                result.Context.RelevantFacts.Items.Select(f => f.FactId).Should().NotContain(original.FactId);
            if (control == "pending-unfamiliar")
            {
                // A separate read host can enable verified person recall
                // without ever starting a memory writer.
                await using var readOnly = Host(conversationalPolicies: true,
                    configure: services => services.Configure<IdentityResolutionOptions>(o =>
                    {
                        o.Enabled = null;
                        o.ConfirmPeopleByPriorFact = true;
                        o.PreserveRepeatedRoles = true;
                    }));
                await using var isolated = readOnly.CreateAsyncScope();
                var inspected = await isolated.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(enabled);
                inspected.Context.RelevantFacts.Items.Select(f => f.FactId).Should().NotContain(original.FactId);
                MemoryContextFormatter.FormatRecallResult(inspected).Should().NotContain("clocks");
                var unverified = await reader.RecallAsync(request with
                {
                    Options = request.Options with { VerifyRankedPersonActions = false }
                });
                var ranked = unverified.Context.RelevantFacts.RankedItems;
                ranked.Select(r => r.ItemId).Should().Contain(original.FactId);
                var independent = ranked.Single(r => r.ItemId == "other");
                result.Context.RelevantFacts.RankedItems.Should().Equal(independent with { ContextRank = 1 });
            }
            var historic = await reader.RecallAsOfAsync(enabled with { Options = new RecallOptions
            {
                Scope = Scope, MaxRecentMessages = 4, MaxRelevantMessages = 4,
                OmitWithdrawnStatements = true, ValidTime = ValidTimeMode.Current
            } }, turn.TimestampUtc.AddSeconds(15));
            historic.Context.RecentMessages.Items.Single(m => m.MessageId == "turn-2").Content.Should().Be(later);
        }
        (await messages.GetByIdAsync("turn-2"))!.Content.Should().Be(later);
        (await facts.GetByIdAsync(old.FactId))!.InvalidatedAtUtc.Should().NotBeNull();
        (await facts.GetByIdAsync(original.FactId))!.SourceMessageIds.Should().Equal("turn-1");
        (await StoredDecisions()).Select(d => (d.DecisionId, d.Version, d.Status, d.ConfirmedEntityId)).Should().BeEquivalentTo(before);
    }
}
