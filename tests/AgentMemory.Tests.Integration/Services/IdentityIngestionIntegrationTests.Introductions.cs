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
                    Scope = Scope, PersonDetails = true, OmitWithdrawnStatements = true, ValidTime = ValidTimeMode.Current,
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
        }
        (await services.GetRequiredService<IMessageRepository>().GetByIdAsync("turn-2"))!.Content.Should().Be(later);
        (await store.GetByIdAsync(anchor.FactId))!.InvalidatedAtUtc.Should().BeNull();
    }
}
