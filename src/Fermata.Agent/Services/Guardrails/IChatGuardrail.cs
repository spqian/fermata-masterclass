using Fermata.Core.Models;

namespace Fermata.Agent.Services.Guardrails;

public interface IChatGuardrail
{
    Task<ChatGuardrailResult> CheckAsync(ChatGuardrailContext context, CancellationToken ct);
}

public sealed record ChatGuardrailContext(SessionManifest Session, ChatConversation Conversation, string Message, string ApiKey);

public sealed record ChatGuardrailResult(string? Error = null, LlmUsageRecord? Usage = null);

public sealed class ChatGuardrailOptions
{
    public int MaxMessageBytes { get; set; } = 2 * 1024;
    public int MaxConversationTurns { get; set; } = 20;
    public int MaxDailyTurns { get; set; } = 50;
}
