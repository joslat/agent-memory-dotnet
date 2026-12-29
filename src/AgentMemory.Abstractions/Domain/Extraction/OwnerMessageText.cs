namespace AgentMemory.Abstractions.Domain;

/// <summary>One stored message of an owner as the held-record pass reads it: its id, session, text and time.</summary>
public sealed record OwnerMessageText(string MessageId, string SessionId, string Text, DateTimeOffset TimestampUtc);
