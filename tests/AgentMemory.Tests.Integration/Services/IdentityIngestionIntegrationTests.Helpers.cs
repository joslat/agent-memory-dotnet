using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    private async Task SaveInitialMessages(string first, string later)
    {
        await StoreTwoTurns(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (a:Message {id:'turn-1'}), (b:Message {id:'turn-2'}), (prior:Message {id:'source'})
            SET prior.role='user', prior.timestamp=datetime()-duration('PT3M')
            SET a.role='user', b.role='user', a.timestamp=datetime()-duration('PT2M'), b.timestamp=datetime()-duration('PT1M')
            """));
    }

    private static Message InitialTurn(string text) => new()
    {
        MessageId = "turn-1", ConversationId = "conversation", SessionId = "scenario",
        Role = "user", Content = text, TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-2)
    };

    private static object ObserveName(string name) =>
        new { op = "add", kind = "entity", text = name + " (PERSON)", quote = name };

    private static object ObserveFact(string fact, string quote) =>
        new { op = "add", kind = "fact", text = fact, quote };
}
