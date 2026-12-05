using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;

namespace Fermata.Core.Stores;

public sealed class PeerCommentStore(IObjectStorage storage)
{
    private readonly StoredDocuments documents = new(storage);

    public Task SaveAsync(PeerComment comment, CancellationToken ct = default) =>
        storage.WriteJsonAsync(StorageKeys.CommunityComment(comment.ShareToken, comment.CommentId), comment, ct);

    public Task<PeerComment?> LoadAsync(string shareToken, string commentId, CancellationToken ct = default) =>
        documents.FindAsync<PeerComment>(StorageKeys.CommunityComment(shareToken, commentId), ct);

    public async Task<IReadOnlyList<PeerComment>> ListAsync(string shareToken, CancellationToken ct = default) =>
        (await documents.ListAsync<PeerComment>(StorageKeys.CommunityCommentsPrefix(shareToken),
            StoredDocuments.IsDirectJson, ct).ConfigureAwait(false))
        .OrderBy(c => c.TimestampSec ?? double.MaxValue).ThenBy(c => c.CreatedAt).ToArray();

    public Task DeleteAsync(string shareToken, string commentId, CancellationToken ct = default) =>
        storage.DeleteAsync(StorageKeys.CommunityComment(shareToken, commentId), ct);
}
