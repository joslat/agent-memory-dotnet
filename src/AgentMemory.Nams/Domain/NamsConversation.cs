using System.Text.Json.Serialization;

namespace AgentMemory.Nams.Domain;

/// <summary>Result of <c>POST /v1/conversations</c> -- matches <c>handlers.CreateConversationResponse</c> in the
/// pinned OpenAPI snapshot.</summary>
internal sealed record NamsConversation(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("workspaceId")] string WorkspaceId,
    [property: JsonPropertyName("userId")] string? UserId,
    [property: JsonPropertyName("metadata")] IReadOnlyDictionary<string, string>? Metadata);
