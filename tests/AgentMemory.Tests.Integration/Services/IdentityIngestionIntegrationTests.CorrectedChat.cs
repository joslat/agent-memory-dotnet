using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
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
    public async Task A_corrected_activity_leaves_the_other_words_in_both_chat_sections(
        bool repeat, string later, string? excerpt, string control = "")
    {
        const string first = "Bea Wells's cousin is Pat Dale. Pat Dale carves masks.";
        await StoreTwoTurns(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'}), (a:Message {id:'turn-1'}), (b:Message {id:'turn-2'}), (s:Message {id:'source'})
            SET c.session_id='scenario', s.role='user', s.timestamp=datetime()-duration('PT3M'),
                a.role='user', a.timestamp=datetime()-duration('PT2M'), b.role='user', b.timestamp=datetime()-duration('PT1M'),
                a.embedding=[1.0,0.0,0.0,0.0], b.embedding=[1.0,0.0,0.0,0.0]
            """));
        object actor = new { op = "add", kind = "entity", text = "Pat Dale (PERSON)", quote = "Pat Dale" };
        bool split = control.StartsWith("overlap", StringComparison.Ordinal);
        int from = later.IndexOf("Pat Dale", StringComparison.Ordinal);
        object role = new { op = "add", kind = "fact", text = "Bea Wells | cousin | Pat Dale",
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
            Facts = [new() { Subject = "Bea Wells", Predicate = "cousin", Object = "Pat Dale",
                    SourceQuoteStart = 0, SourceQuoteEnd = first.Length },
                new() { Subject = "Pat Dale", Predicate = "carves", Object = "masks",
                    SourceQuoteStart = 0, SourceQuoteEnd = first.Length }]
        }, messageId: "turn-1", content: first);
        var turn = new Message { MessageId = "turn-2", ConversationId = "conversation", SessionId = "scenario",
            Role = "user", Content = later, TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var extraction = await services.GetRequiredService<IExtractionStage>().ExtractAsync([turn], ExtractionTypes.All, Scope);
        await services.GetRequiredService<IPersistenceStage>().PersistAsync(extraction, Scope.OwnerId);
        var facts = services.GetRequiredService<IFactRepository>();
        var old = (await facts.FindByTripleAsync("Pat Dale", "repairs", "clocks", Scope))!;
        old.SourceMessageIds.Should().Equal("turn-2");
        var replacement = await facts.UpsertAsync(new Fact
        {
            FactId = "replacement", OwnerId = Scope.OwnerId, Subject = "Pat Dale", Predicate = "repairs",
            Object = "lamps", Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow, Embedding = [1, 0, 0, 0]
        });
        (await facts.SupersedeAsync(old.FactId, replacement.FactId,
            control == "change" ? FactClosureReason.Change : FactClosureReason.Correction, null, Scope)).Should().BeTrue();
        if (control == "foreign")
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
        var original = (await facts.FindByTripleAsync("Bea Wells", "cousin", "Pat Dale", Scope))!;
        original.SourceMessageIds.Should().Equal("turn-1");
        if (control == "overlap-ended")
            (await facts.InvalidateAsync(original.FactId, Scope)).Should().BeTrue();
        if (control == "overlap-edited")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.content = m.content + ' That is wrong.'"));
        var before = (await StoredDecisions()).Select(d => (d.DecisionId, d.Version, d.Status, d.ConfirmedEntityId)).ToArray();
        if (control == "distinct")
            before.Any(d => d.Status == IdentityDecisionKind.Pending && d.ConfirmedEntityId is null).Should().BeTrue();
        await using var read = host.CreateAsyncScope();
        var reader = read.ServiceProvider.GetRequiredService<IMemoryService>();
        var messages = read.ServiceProvider.GetRequiredService<IMessageRepository>();
        foreach (var question in new[] { "What does Bea Wells's cousin repair?", "What does Pat Dale repair?" })
        {
            var request = new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "scenario", Query = question, Question = question, QueryEmbedding = [1, 0, 0, 0],
                Options = new RecallOptions { Scope = Scope, PersonDetails = true, PersonActionOnly = true,
                    IncludeRelatedActivities = true, VerifyRankedPersonActions = true, ValidTime = ValidTimeMode.Current,
                    MaxRelatedPersonFacts = 2, MaxRelevantMessages = 4, MaxRecentMessages = 4, MaxFacts = 3,
                    MaxRelationships = 0, MaxEntities = 0, MaxTraces = 0, MaxPreferences = 0, EventDetails = false }
            };
            var raw = await reader.RecallAsync(request);
            var enabled = request with { Options = request.Options with { OmitWithdrawnStatements = true } };
            var result = await reader.RecallAsync(enabled);
            if (control == "overlap")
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
            }
            var prompt = MemoryContextFormatter.FormatRecallResult(result);
            prompt.Should().Contain(control == "overlap-ended" ? "[…] Pat Dale carves masks." : first)
                .And.Contain(excerpt ?? later);
            if (excerpt is not null) prompt.Should().NotContain("clocks");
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
