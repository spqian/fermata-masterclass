using System.Globalization;
using Fermata.Core.Abstractions;
using Fermata.Core.Storage;
using Microsoft.Extensions.Options;

namespace Fermata.Agent.Services.Guardrails;

public sealed class DailyTurnLimitGuardrail(IObjectStorage storage, IOptions<ChatGuardrailOptions> options, TimeProvider clock)
    : IChatGuardrail
{
    private static readonly SemaphoreSlim[] Locks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1)).ToArray();

    public async Task<ChatGuardrailResult> CheckAsync(ChatGuardrailContext context, CancellationToken ct)
    {
        var session = context.Session.Session;
        var date = clock.GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var key = $"{StorageKeys.SessionsPrefix(new(session.TenantId, session.UserId))}_chat_quota/{date}.json";
        var gate = Locks[(uint)StringComparer.Ordinal.GetHashCode(key) % Locks.Length];
        await gate.WaitAsync(ct);
        try
        {
            var count = await storage.ExistsAsync(key, ct) ? await storage.ReadJsonAsync<int>(key, ct) : 0;
            if (count >= options.Value.MaxDailyTurns)
                return new($"Daily chat limit reached ({options.Value.MaxDailyTurns} turns). It resets at midnight UTC.");
            await storage.WriteJsonAsync(key, count + 1, ct);
            return new();
        }
        finally
        {
            gate.Release();
        }
    }
}
