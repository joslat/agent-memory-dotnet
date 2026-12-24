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

    private async Task SaidAsync(string session, string owner, params (string Id, string Role, string Content, int DaysAgo)[] messages)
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
        foreach (var (id, role, content, daysAgo) in messages)
            await _messages.AddAsync(new Message
            {
                MessageId = id, ConversationId = conversation.ConversationId, SessionId = session, Role = role,
                Content = content, TimestampUtc = DateTimeOffset.UtcNow.AddDays(-daysAgo),
            });
    }

    /// <summary>
    /// EVIDENCE-EDITOR: the sessions where the owner said a name are the owner's other sessions with a live user message that
    /// says one of the words whole (any case), most recently spoken first; never the current session, another owner's, a
    /// session where only the assistant said it, a disputed or a forgotten message.
    /// </summary>
    [Fact]
    public async Task The_sessions_saying_a_name_are_the_owners_own_where_they_said_it_most_recent_first()
    {
        await SaidAsync("old", "alice", ("o1", "user", "My cousin Ana started at the bakery.", 30));
        await SaidAsync("newer", "alice", ("n1", "user", "ANA called me about Porto.", 10));
        await SaidAsync("porto", "alice", ("p1", "user", "We flew to Porto in May.", 5));
        await SaidAsync("anagram", "alice", ("g1", "user", "I solved an anagram and met Anabel.", 4));
        await SaidAsync("assistant", "alice", ("a1", "user", "Tell me a story.", 3), ("a2", "assistant", "Once, Ana sailed away.", 3));
        await SaidAsync("forgotten", "alice", ("f1", "user", "Ana moved again.", 2));
        await SaidAsync("disputed", "alice", ("d1", "user", "Ana is back.", 2));
        await SaidAsync("bobs", "bob", ("b1", "user", "Ana is my neighbour.", 1));
        await SaidAsync("possessive", "alice", ("s1", "user", "We had dinner at Ana's flat.", 6));
        await SaidAsync("curly", "alice", ("s2", "user", "Ana’s brother came too.", 7));
        await SaidAsync("now", "alice", ("c1", "user", "Where does Ana work?", 0));
        await _fixture.TransactionRunner.WriteAsync(async runner =>
        {
            await runner.RunAsync("MATCH (m:Message {id:'f1'}) SET m.invalidated_at = datetime()");
            await runner.RunAsync("MATCH (m:Message {id:'d1'}), (c:Conversation {id:'conv-old'}) MERGE (c)-[:HAS_MESSAGE]->(m)");
        });

        var both = await _messages.FindOwnerSessionsSayingAsync("alice", "now", ["ana", "porto"], limit: 10);
        var ana = await _messages.FindOwnerSessionsSayingAsync("alice", "now", ["ana"], limit: 10);
        var one = await _messages.FindOwnerSessionsSayingAsync("alice", "now", ["ana", "porto"], limit: 1);

        // A name said possessively ("Ana's", "Ana’s") is the name said: the index keeps such a word whole.
        both.Should().Equal("porto", "possessive", "curly", "newer", "old");
        ana.Should().Equal("possessive", "curly", "newer", "old");
        one.Should().Equal("porto");
        (await _messages.FindOwnerSessionsSayingAsync("alice", "now", [], limit: 10)).Should().BeEmpty();
    }

    /// <summary>
    /// HOP-RANK: the ranked search finds the same sessions (a live user message of the owner's other sessions saying one of
    /// the names whole), ranked by how well such a message also says the rank words; a session counts by its best message,
    /// and sessions whose messages say none of them come most recent first. With no rank word it is the plain search.
    /// </summary>
    [Fact]
    public async Task The_ranked_search_orders_the_sessions_saying_a_name_by_the_rank_words()
    {
        await SaidAsync("husband", "alice", ("h1", "user", "Cara's husband is a nurse at the clinic.", 30));
        await SaidAsync("dinner", "alice", ("d1", "user", "Cara came over for dinner with the kids.", 3));
        await SaidAsync("call", "alice", ("k1", "user", "Cara called me.", 1));
        await SaidAsync("no-name", "alice", ("x1", "user", "My husband cooked.", 2));
        await SaidAsync("bobs", "bob", ("b1", "user", "Cara's husband visited.", 1));
        await SaidAsync("now", "alice", ("c1", "user", "Where does Cara's husband work?", 0));

        var ranked = await _messages.FindOwnerSessionsSayingRankedAsync("alice", "now", ["cara"], ["husband", "work"], limit: 10);
        var one = await _messages.FindOwnerSessionsSayingRankedAsync("alice", "now", ["cara"], ["husband"], limit: 1);
        var none = await _messages.FindOwnerSessionsSayingRankedAsync("alice", "now", ["cara"], [], limit: 10);

        ranked.Should().Equal("husband", "call", "dinner");
        one.Should().Equal("husband");
        none.Should().Equal(await _messages.FindOwnerSessionsSayingAsync("alice", "now", ["cara"], limit: 10)).And.Equal("call", "dinner", "husband");
        (await _messages.FindOwnerSessionsSayingRankedAsync("alice", "now", [], ["husband"], limit: 10)).Should().BeEmpty();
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
