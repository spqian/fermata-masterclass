using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;

namespace Fermata.Core.Stores;

public sealed class ChatStore(IObjectStorage storage)
{
    private readonly StoredDocuments documents = new(storage);

    public async Task<ChatConversation> CreateAsync(SessionRef reference, CancellationToken ct = default)
    {
        var conversation = new ChatConversation
        {
            ConversationId = Guid.NewGuid().ToString("N"),
            SessionId = reference.SessionId,
            UserId = reference.UserId
        };
        await SaveAsync(reference, conversation, ct).ConfigureAwait(false);
        return conversation;
    }

    public Task SaveAsync(SessionRef reference, ChatConversation conversation, CancellationToken ct = default)
    {
        if (!BelongsTo(reference, conversation))
            throw new ArgumentException("Conversation does not belong to the supplied session.", nameof(conversation));
        return storage.WriteJsonAsync(StorageKeys.ChatConversation(reference, conversation.ConversationId),
            conversation with { UpdatedAt = DateTimeOffset.UtcNow }, ct);
    }

    public async Task<ChatConversation?> LoadAsync(SessionRef reference, string conversationId, CancellationToken ct = default)
    {
        var conversation = await documents.FindAsync<ChatConversation>(
            StorageKeys.ChatConversation(reference, conversationId), ct).ConfigureAwait(false);
        return conversation is not null && BelongsTo(reference, conversation) && conversation.ConversationId == conversationId
            ? conversation : null;
    }

    public async Task<IReadOnlyList<ChatConversation>> ListAsync(SessionRef reference, CancellationToken ct = default)
    {
        var conversations = await documents.ListAsync<ChatConversation>(
            StorageKeys.ChatPrefix(reference), StoredDocuments.IsDirectJson, ct).ConfigureAwait(false);
        return conversations.Where(conversation => BelongsTo(reference, conversation))
            .OrderByDescending(conversation => conversation.UpdatedAt).ToArray();
    }

    public Task DeleteAsync(SessionRef reference, string conversationId, CancellationToken ct = default) =>
        storage.DeleteAsync(StorageKeys.ChatConversation(reference, conversationId), ct);

    private static bool BelongsTo(SessionRef reference, ChatConversation conversation) =>
        conversation.SessionId == reference.SessionId && conversation.UserId == reference.UserId;
}
