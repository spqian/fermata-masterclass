using Microsoft.Extensions.Options;

namespace Fermata.Agent.Services.Guardrails;

public sealed class ConversationTurnLimitGuardrail(IOptions<ChatGuardrailOptions> options) : IChatGuardrail
{
    public Task<ChatGuardrailResult> CheckAsync(ChatGuardrailContext context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var cap = options.Value.MaxConversationTurns;
        return Task.FromResult(new ChatGuardrailResult(context.Conversation.Messages.Count(message => message.Role == "user") >= cap
            ? $"This conversation has reached the {cap}-turn limit. Start a new conversation for more questions." : null));
    }
}
