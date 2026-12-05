using System.Text.Json;

namespace Fermata.Core.Models;

public sealed record ChatConversation
{
    public required string ConversationId { get; init; }
    public required string SessionId { get; init; }
    public required string UserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<ChatMessage> Messages { get; init; } = [];
    public int SchemaVersion { get; init; } = 1;
}

public sealed record ChatMessage
{
    public required string Role { get; init; }
    public required string Content { get; init; }
    public DateTimeOffset Ts { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<ToolCallAudit> ToolCalls { get; init; } = [];
    public LlmUsageRecord? Usage { get; init; }
    public IReadOnlyDictionary<string, JsonElement> Metadata { get; init; } = new Dictionary<string, JsonElement>();
}

public sealed record ChatStreamEvent
{
    public required string Type { get; init; }
    public string? ConversationId { get; init; }
    public string? Text { get; init; }
    public ToolCallAudit? ToolCall { get; init; }
    public LlmUsageRecord? Usage { get; init; }
    public string? Error { get; init; }
}
