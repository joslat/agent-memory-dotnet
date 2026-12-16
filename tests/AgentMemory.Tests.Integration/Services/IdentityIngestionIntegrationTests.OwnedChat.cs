using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Fact]
    public async Task Strict_chat_recall_applies_the_transaction_clock_before_both_limits()
    {
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'}), (s:Message {id:'source'})
            SET c.session_id='scenario', s.role='user', s.timestamp=datetime()-duration('PT6M'),
                s.invalidated_at=datetime()-duration('PT2M'), s.embedding=[1.0,0.2,0.0,0.0]
            CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'later', conversation_id:'conversation', session_id:'scenario',
                content:'After the cutoff', role:'user', timestamp:datetime()-duration('PT1M'), embedding:[1.0,0.0,0.0,0.0]})
            """));
        await using var host = Host(configure: services => services.Configure<MemoryOptions>(options =>
            options.Isolation.Mode = MemoryIsolationMode.StrictMultiTenant));
        await using var scope = host.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<IMemoryService>();
        var request = new RecallRequest
        {
            UserId = Scope.OwnerId, SessionId = "scenario", Query = "Plans", Question = "Plans", QueryEmbedding = [1, 0, 0, 0],
            Options = new RecallOptions
            {
                MaxRecentMessages = 1, MaxRelevantMessages = 1, MaxFacts = 0, MaxRelationships = 0,
                MaxTraces = 0, MaxPreferences = 0, MaxEntities = 0, EventDetails = false
            }
        };
        var then = await reader.RecallAsOfAsync(request, DateTimeOffset.UtcNow.AddMinutes(-4));
        then.Context.RecentMessages.Items.Single().MessageId.Should().Be("source");
        then.Context.RelevantMessages.Items.Single().MessageId.Should().Be("source");
        var now = await reader.RecallAsync(request);
        now.Context.RecentMessages.Items.Single().MessageId.Should().Be("later");
        now.Context.RelevantMessages.Items.Single().MessageId.Should().Be("later");
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    public async Task Strict_chat_recall_checks_ownership_before_limiting_both_sections(
        bool strict, bool scores, bool historical)
    {
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (a:Conversation {id:'conversation'}), (s:Message {id:'source'})
            SET a.session_id='scenario', s.role='user', s.timestamp=datetime()-duration('PT5M'),
                s.embedding=[1.0,0.2,0.0,0.0]
            CREATE (b:Conversation {id:'second', user_id:'another-owner', session_id:'scenario'}),
                   (u:Conversation {id:'unattributed', session_id:'scenario'}),
                   (other:Message {id:'other', conversation_id:'second', session_id:'scenario', role:'user',
                       content:'Private piano lesson', embedding:[1.0,0.1,0.0,0.0], timestamp:datetime()-duration('PT4M')}),
                   (missing:Message {id:'missing', conversation_id:'unattributed', session_id:'scenario', role:'user',
                       content:'Old chat', embedding:[1.0,0.08,0.0,0.0], timestamp:datetime()-duration('PT3M')}),
                   (mismatch:Message {id:'mismatch', conversation_id:'second', session_id:'scenario', role:'user',
                       content:'Bad parent', embedding:[1.0,0.06,0.0,0.0], timestamp:datetime()-duration('PT2M')}),
                   (conflict:Message {id:'conflict', conversation_id:'conversation', session_id:'scenario', role:'user',
                       content:'Two parents', embedding:[1.0,0.0,0.0,0.0], timestamp:datetime()-duration('PT1M')}),
                   (b)-[:HAS_MESSAGE]->(other), (u)-[:HAS_MESSAGE]->(missing),
                   (a)-[:HAS_MESSAGE]->(mismatch), (a)-[:HAS_MESSAGE]->(conflict), (b)-[:HAS_MESSAGE]->(conflict)
            """));
        await using var host = Host(configure: services => services.Configure<MemoryOptions>(options =>
            options.Isolation.Mode = strict ? MemoryIsolationMode.StrictMultiTenant : MemoryIsolationMode.SingleTenant));
        await using var scope = host.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<IMemoryService>();
        foreach (var owner in new[] { "pablito", "another-owner", "absent" })
        {
            var request = new RecallRequest
            {
                UserId = owner, SessionId = "scenario", Query = "Plans", Question = "Plans", QueryEmbedding = [1, 0, 0, 0],
                Options = new RecallOptions
                {
                    Scope = MemoryScope.For(owner, includeShared: true), MaxRecentMessages = 1, MaxRelevantMessages = 1,
                    MaxFacts = 0, MaxRelationships = 0, MaxTraces = 0, MaxPreferences = 0, MaxEntities = 0,
                    EventDetails = false, IncludeDiagnostics = scores
                }
            };
            var result = historical
                ? await reader.RecallAsOfAsync(request, DateTimeOffset.UtcNow)
                : await reader.RecallAsync(request);
            string[] expected = !strict ? ["conflict"] : owner switch
            {
                "pablito" => ["source"], "another-owner" => ["other"], _ => []
            };
            result.Context.RecentMessages.Items.Select(m => m.MessageId).Should().Equal(expected);
            result.Context.RelevantMessages.Items.Select(m => m.MessageId).Should().Equal(expected);
            if (scores && !historical)
                result.Context.RelevantMessages.RankedItems.Select(m => m.ItemId).Should().Equal(expected);
            var prompt = MemoryContextFormatter.FormatRecallResult(result);
            if (strict)
            {
                prompt.Should().NotContain("Old chat").And.NotContain("Bad parent").And.NotContain("Two parents");
                prompt.Contains("Private piano lesson").Should().Be(owner == "another-owner");
                prompt.Contains("Acme").Should().Be(owner == "pablito");
            }
            else prompt.Should().Contain("Two parents");
        }
    }
}
