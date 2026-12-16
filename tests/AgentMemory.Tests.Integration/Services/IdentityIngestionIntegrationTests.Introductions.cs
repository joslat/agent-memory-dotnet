using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    private async Task CheckIntroductionAsync(string mode, string first, IFactRepository store, Fact anchor)
    {
        var link = (await store.FindByTripleAsync("Bea Wells", "cousin", "Pat Dale", Scope))!;
        var initial = await ((IRelatedPersonRepository)store).ReadSettledPersonHitsAsync(
            [link.FactId], [anchor.FactId], Scope.OwnerId!, DateTimeOffset.UtcNow);
        initial.Select(f => f.FactId).Should().BeEquivalentTo([link.FactId, anchor.FactId]);
        initial.Should().OnlyContain(f => f.SourceMessageIds.Count == 1 && f.SourceMessageIds[0] == "turn-1");
        SourceQuoteMetadata.MatchesRange(anchor.Metadata, 0, first.Length).Should().BeTrue();
        SourceQuoteMetadata.MatchesRange(link.Metadata, 0, first.Length).Should().BeTrue();
        if (mode is "by-role-intro-short-role" or "by-role-intro-short-action")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (f:Fact {id:$id}) SET f.metadata=$metadata", new
                {
                    id = mode == "by-role-intro-short-role" ? link.FactId : anchor.FactId,
                    metadata = JsonSerializer.Serialize(new { source_quote_start = 1, source_quote_end = first.Length })
                }));
        if (mode == "by-role-intro-edited")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.content=replace(m.content, 'masks', 'boxes')"));
        if (mode == "by-role-intro-rebound")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (:Conversation {id:'conversation'})-[:HAS_MESSAGE]->(m:Message {id:'turn-1'})
                CREATE (:Conversation {id:'foreign', user_id:'someone-else'})-[:HAS_MESSAGE]->(m)
                """));
    }

    private static async Task CheckReturnedActivityAsync(IServiceProvider host, IFactRepository store, string id,
        bool linked, bool join, bool separateReturn)
    {
        var expected = (join, join, join, join, join);
        var laterActivity = (await store.FindByTripleAsync("Pat Dale", "repairs", "clocks", Scope))!;
        await using var verify = host.CreateAsyncScope();
        var memory = verify.ServiceProvider.GetRequiredService<IMemoryService>();
        async Task<string[]> GetActivities(string ask, bool ranked = false, int slots = 3, bool check = true)
        {
            var response = await memory.RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "elsewhere", Query = ask, Question = ask,
                QueryEmbedding = ranked ? [0, 1, 0, 0] : [],
                Options = new RecallOptions { Scope = Scope, PersonDetails = true, PersonActionOnly = true,
                    IncludeRelatedActivities = true, VerifyRankedPersonActions = check, ValidTime = ValidTimeMode.Current,
                    MaxRelatedPersonFacts = 2, MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxFacts = slots,
                    MaxRelationships = 0, MaxEntities = 0, MaxTraces = 0, MaxPreferences = 0, EventDetails = false }
            });
            return response.Context.RelevantFacts.Items.Select(f => f.Object).Order().ToArray();
        }
        bool filed = (await store.GetPersonDetailsAsync([id], [], 8, Scope)).Any(f => f.FactId == laterActivity.FactId);
        var direct = await GetActivities("What does Pat Dale repair?");
        var related = await GetActivities("What does Bea Wells's cousin repair?");
        var complete = await GetActivities("What does Bea Wells's cousin do?");
        (linked, filed, direct.Contains("clocks"), related.Contains("clocks"), complete.Contains("clocks"))
            .Should().Be(expected, "the only variable is the original introduction");
        var ranked = await GetActivities("What does Bea Wells's cousin do?", true);
        if (join)
        {
            direct.Should().Equal("clocks");
            related.Should().BeEquivalentTo(["Pat Dale", "clocks"]);
            complete.Should().BeEquivalentTo(["Pat Dale", "masks", "clocks"]);
            ranked.Should().BeEquivalentTo(complete);
        }
        else
        {
            if (separateReturn)
            {
                ranked.Should().Contain("masks", "the original person and activity are still settled");
                (await GetActivities("What does Bea Wells's cousin do?", true, 2)).Should().Equal("masks");
                (await GetActivities("What does Bea Wells's cousin carve?", true)).Should().Contain("masks");
                var link = (await store.FindByTripleAsync("Bea Wells", "cousin", "Pat Dale", Scope))!;
                var original = (await store.FindByTripleAsync("Pat Dale", "carves", "masks", Scope))!;
                var source = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains("Bea Wells"));
                var relatedStore = (IRelatedPersonRepository)store;
                var now = DateTimeOffset.UtcNow;
                (await relatedStore.ReadIntroducedActivitiesAsync(link, id, [original.FactId], Scope.OwnerId!, now))
                    .Should().BeEmpty();
                (await relatedStore.ReadIntroducedActivitiesAsync(link with { Metadata = new Dictionary<string, object>() },
                    source.EntityId, [original.FactId], Scope.OwnerId!, now)).Should().BeEmpty();
                (await relatedStore.ReadIntroducedActivitiesAsync(link, source.EntityId,
                    [original.FactId, laterActivity.FactId], Scope.OwnerId!, now)).Single().FactId.Should().Be(original.FactId);
            }
            ranked.Should().NotContain("clocks");
            (await GetActivities("What does Bea Wells's cousin do?", true, check: false)).Should().Contain("clocks");
            (await GetActivities("What does Amy Cook's cousin do?", true)).Should().Contain("clocks");
            (await GetActivities("What does Bea Wells's sister do?", true)).Should().Contain("clocks");
            (await GetActivities("What does Bea Wells's cousin do?", true, 2)).Should().NotContain("clocks");
            (await GetActivities("What does the cousin of Bea Wells repair?", true)).Should().NotContain("clocks");
        }
    }

    private async Task CheckCorrectedIntroductionAsync(IServiceProvider services, IFactRepository store,
        IMemoryService memory, Fact anchor, Fact current, string question, string first, string later)
    {
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'}), (a:Message {id:'turn-1'}), (b:Message {id:'turn-2'}),
                  (s:Message {id:'source'})
            SET c.session_id='scenario', s.role='user', s.timestamp=datetime()-duration('PT3M'),
                a.embedding=[1.0,0.0,0.0,0.0], b.embedding=[1.0,0.0,0.0,0.0]
            CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'turn-3', role:'user', content:'Pat Dale repairs lamps.',
                conversation_id:c.id, session_id:c.session_id, timestamp:datetime(), embedding:[1.0,0.0,0.0,0.0]})
            """));
        var replacement = await store.UpsertAsync(new Fact
        {
            FactId = "replacement", OwnerId = Scope.OwnerId, Subject = "Pat Dale", Predicate = "repairs",
            Object = "lamps", Confidence = 1, SourceMessageIds = ["turn-3"], CreatedAtUtc = DateTimeOffset.UtcNow
        });
        (await store.SupersedeAsync(current.FactId, replacement.FactId,
            FactClosureReason.Correction, null, Scope)).Should().BeTrue();
        foreach (string request in new[] { question, "What does Pat Dale repair?" })
        {
            var result = await memory.RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "scenario", Query = request, Question = request,
                QueryEmbedding = [1, 0, 0, 0], Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, OmitWithdrawnStatements = true,
                    VerifyRankedPersonActions = true, IncludeRelatedActivities = true, ValidTime = ValidTimeMode.Current,
                    MaxFacts = 3, MaxRelatedPersonFacts = 2, MaxRelevantMessages = 4, MaxRecentMessages = 4,
                    MaxRelationships = 0, MaxEntities = 0, MaxTraces = 0, MaxPreferences = 0, EventDetails = false
                }
            });
            foreach (var section in new[] { result.Context.RecentMessages, result.Context.RelevantMessages })
            {
                section.Items.Single(m => m.MessageId == "turn-1").Content.Should().Be(first);
                section.Items.Single(m => m.MessageId == "turn-2").Content.Should().Be("Pat Dale, Bea Wells's cousin, […]");
                section.Items.Single(m => m.MessageId == "turn-3").Content.Should().Be("Pat Dale repairs lamps.");
            }
            result.Context.RelevantFacts.Items.Should().NotContain(f => f.FactId == current.FactId);
            AgentMemory.Core.Services.MemoryContextFormatter.FormatRecallResult(result)
                .Should().Contain("masks").And.Contain("lamps").And.NotContain("clocks");
        }
        (await services.GetRequiredService<IMessageRepository>().GetByIdAsync("turn-2"))!.Content.Should().Be(later);
        (await store.GetByIdAsync(anchor.FactId))!.InvalidatedAtUtc.Should().BeNull();
    }
}
