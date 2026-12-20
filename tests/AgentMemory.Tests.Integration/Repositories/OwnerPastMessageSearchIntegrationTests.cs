using AgentMemory.Abstractions.Domain;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentMemory.Tests.Integration.Repositories;

/// <summary>
/// EPISODES-STATUS (<c>RecallOptions.PastConversationMessages</c>): the owner-wide past message search reads only the owner's
/// own conversations, never the current session, another owner's or a disputed message, ranks by the query embedding,
/// and marks a message every fact recorded from which was closed.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class OwnerPastMessageSearchIntegrationTests : IAsyncLifetime
{
    private static readonly float[] Query = [1f, 0f, 0f, 0f];

    private readonly Neo4jIntegrationFixture _fixture;
    private readonly Neo4jConversationRepository _conversations;
    private readonly Neo4jMessageRepository _messages;

    public OwnerPastMessageSearchIntegrationTests(Neo4jIntegrationFixture fixture)
    {
        _fixture = fixture;
        _conversations = new Neo4jConversationRepository(fixture.TransactionRunner, NullLogger<Neo4jConversationRepository>.Instance);
        _messages = new Neo4jMessageRepository(fixture.TransactionRunner, NullLogger<Neo4jMessageRepository>.Instance);
    }

    public Task InitializeAsync() => _fixture.CleanDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task ConversationAsync(string session, string owner, params (string Id, float[] Embedding, int DaysAgo)[] messages)
    {
        var conversation = await _conversations.UpsertAsync(new Conversation
        {
            ConversationId = $"conv-{session}", SessionId = session,
            CreatedAtUtc = DateTimeOffset.UtcNow.AddDays(-30), UpdatedAtUtc = DateTimeOffset.UtcNow,
        });
        await _fixture.TransactionRunner.WriteAsync(async runner =>
        {
            await runner.RunAsync("MATCH (c:Conversation {id:$id}) SET c.user_id = $owner", new { id = conversation.ConversationId, owner });
        });
        foreach (var (id, embedding, daysAgo) in messages)
            await _messages.AddAsync(new Message
            {
                MessageId = id, ConversationId = conversation.ConversationId, SessionId = session, Role = "user",
                Content = $"Message {id}.", TimestampUtc = DateTimeOffset.UtcNow.AddDays(-daysAgo), Embedding = embedding,
            });
    }

    private Task FactFromAsync(string factId, string messageId, bool closed) =>
        _fixture.TransactionRunner.WriteAsync(async runner =>
        {
            await runner.RunAsync("""
                MATCH (m:Message {id:$messageId})
                CREATE (f:Fact {id:$factId, subject:'Sandro', predicate:'lives in', object:'Seville'})
                SET f.invalidated_at = CASE WHEN $closed THEN datetime() ELSE null END
                CREATE (f)-[:EXTRACTED_FROM]->(m)
                """, new { factId, messageId, closed });
        });

    [Fact]
    public async Task Only_the_owners_other_conversations_are_searched_best_first_with_corrected_marked()
    {
        await ConversationAsync("alice-old", "alice",
            ("near", [1f, 0f, 0f, 0f], 20), ("mid", [0.8f, 0.6f, 0f, 0f], 19), ("closed", [0.9f, 0.1f, 0f, 0f], 18),
            ("mixed", [0.7f, 0.7f, 0f, 0f], 17), ("far", [0f, 1f, 0f, 0f], 16));
        await ConversationAsync("alice-ask", "alice", ("current", [1f, 0f, 0f, 0f], 0));
        await ConversationAsync("bob-old", "bob", ("bobs", [1f, 0f, 0f, 0f], 20));
        await FactFromAsync("f-closed", "closed", closed: true);
        await FactFromAsync("f-mixed-closed", "mixed", closed: true);
        await FactFromAsync("f-mixed-live", "mixed", closed: false);

        var found = await _messages.SearchOwnerPastMessagesAsync("alice", "alice-ask", Query, limit: 10, minScore: 0.75, asOfUtc: null);

        found.Select(f => f.Message.MessageId).Should().Equal("near", "closed", "mid", "mixed");
        found.Single(f => f.Message.MessageId == "closed").Corrected.Should().BeTrue();
        found.Where(f => f.Message.MessageId != "closed").Should().OnlyContain(f => !f.Corrected,
            "a message with no recorded fact, or with one still live, is not corrected");
        found.Select(f => f.Score).Should().BeInDescendingOrder();
    }

    /// <summary>
    /// STALE-SOURCE (iteration 392): the closure search finds the same messages in the same order, and marks partly corrected
    /// a message with any closed fact: the fully closed one and the mixed one, never one with only live facts or none.
    /// </summary>
    [Fact]
    public async Task The_closure_search_marks_a_message_with_any_closed_fact_partly_corrected()
    {
        await ConversationAsync("alice-old", "alice",
            ("near", [1f, 0f, 0f, 0f], 20), ("mid", [0.8f, 0.6f, 0f, 0f], 19), ("closed", [0.9f, 0.1f, 0f, 0f], 18),
            ("mixed", [0.7f, 0.7f, 0f, 0f], 17), ("far", [0f, 1f, 0f, 0f], 16));
        await ConversationAsync("alice-ask", "alice", ("current", [1f, 0f, 0f, 0f], 0));
        await FactFromAsync("f-closed", "closed", closed: true);
        await FactFromAsync("f-mixed-closed", "mixed", closed: true);
        await FactFromAsync("f-mixed-live", "mixed", closed: false);
        await FactFromAsync("f-mid-live", "mid", closed: false);

        var plain = await _messages.SearchOwnerPastMessagesAsync("alice", "alice-ask", Query, limit: 10, minScore: 0.75, asOfUtc: null);
        var found = await _messages.SearchOwnerPastMessageClosuresAsync("alice", "alice-ask", Query, limit: 10, minScore: 0.75, asOfUtc: null);

        found.Select(f => (f.Message.MessageId, f.Score, f.Corrected)).Should().Equal(plain.Select(f => (f.Message.MessageId, f.Score, f.Corrected)));
        found.Where(f => f.PartlyCorrected).Select(f => f.Message.MessageId).Should().BeEquivalentTo("closed", "mixed");
    }

    [Fact]
    public async Task The_limit_applies_and_a_disputed_or_forgotten_message_is_never_returned()
    {
        await ConversationAsync("alice-old", "alice", ("a", [1f, 0f, 0f, 0f], 20), ("b", [0.95f, 0.05f, 0f, 0f], 19),
            ("forgotten", [1f, 0f, 0f, 0f], 18));
        await ConversationAsync("alice-other", "alice", ("c", [0.9f, 0.1f, 0f, 0f], 10));
        await _fixture.TransactionRunner.WriteAsync(async runner =>
        {
            await runner.RunAsync("MATCH (m:Message {id:'forgotten'}) SET m.invalidated_at = datetime()");
            // A message another conversation also holds is disputed.
            await runner.RunAsync("MATCH (m:Message {id:'b'}), (c:Conversation {id:'conv-alice-other'}) MERGE (c)-[:HAS_MESSAGE]->(m)");
        });

        var found = await _messages.SearchOwnerPastMessagesAsync("alice", "alice-ask", Query, limit: 1, minScore: 0.5, asOfUtc: null);
        found.Select(f => f.Message.MessageId).Should().Equal("a");

        var all = await _messages.SearchOwnerPastMessagesAsync("alice", "alice-ask", Query, limit: 10, minScore: 0.5, asOfUtc: null);
        all.Select(f => f.Message.MessageId).Should().Equal("a", "c");
    }
}
