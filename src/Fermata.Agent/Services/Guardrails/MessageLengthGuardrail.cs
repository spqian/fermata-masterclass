using System.Text;
using Microsoft.Extensions.Options;

namespace Fermata.Agent.Services.Guardrails;

public sealed class MessageLengthGuardrail(IOptions<ChatGuardrailOptions> options) : IChatGuardrail
{
    public Task<ChatGuardrailResult> CheckAsync(ChatGuardrailContext context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new ChatGuardrailResult(string.IsNullOrWhiteSpace(context.Message)
            ? "Enter a question about this lesson."
            : Encoding.UTF8.GetByteCount(context.Message) > options.Value.MaxMessageBytes
                ? $"Message is too large; maximum {options.Value.MaxMessageBytes} UTF-8 bytes." : null));
    }
}
