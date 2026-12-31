namespace AgentMemory.Neo4j.Services;

/// <summary>
/// The id a message is written under when another conversation already holds the
/// one it came with. The message write queries compute the same value in Cypher (<c>id + '@' + conversation</c>).
/// </summary>
internal static class MessageIds
{
    public static string ConversationQualified(string messageId, string conversationId) => $"{messageId}@{conversationId}";
}
