using Fermata.Core.Models;
using Fermata.Core.Storage;
using Fermata.Core.Stores;

namespace Fermata.Agent.Services;

internal static class ConversationAccess
{
    private static readonly SemaphoreSlim[] Locks = Enumerable.Range(0, 128).Select(_ => new SemaphoreSlim(1)).ToArray();

    internal static async Task<IDisposable> LockAsync(SessionRef reference, string conversationId, CancellationToken ct)
    {
        var index = (uint)StringComparer.Ordinal.GetHashCode(StorageKeys.ChatConversation(reference, conversationId)) % Locks.Length;
        var gate = Locks[index];
        await gate.WaitAsync(ct);
        return new Lease(gate);
    }

    internal static async Task<ChatConversation> OpenAsync(ChatStore store, SessionRef reference, string conversationId, CancellationToken ct) =>
        await store.LoadAsync(reference, conversationId, ct) ?? new()
        {
            ConversationId = conversationId, SessionId = reference.SessionId, UserId = reference.UserId
        };

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
