using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;

namespace Fermata.Core.Stores;

public sealed class ObjectStorageCommunityIndex(IObjectStorage storage) : ICommunityIndex
{
    private readonly StoredDocuments documents = new(storage);

    public Task UpsertAsync(SharedLessonIndexEntry entry, CancellationToken ct = default) =>
        storage.WriteJsonAsync(StorageKeys.CommunityToken(entry.ShareToken), entry, ct);

    public Task RemoveAsync(string shareToken, CancellationToken ct = default) =>
        storage.DeleteAsync(StorageKeys.CommunityToken(shareToken), ct);

    public Task<SharedLessonIndexEntry?> FindByTokenAsync(string shareToken, CancellationToken ct = default) =>
        documents.FindAsync<SharedLessonIndexEntry>(StorageKeys.CommunityToken(shareToken), ct);

    public async Task<IReadOnlyList<SharedLessonIndexEntry>> ListCommunityAsync(string? instrument = null,
        string? query = null, int limit = 30, CancellationToken ct = default)
    {
        var entries = await documents.ListAsync<SharedLessonIndexEntry>(StorageKeys.CommunityTokensPrefix,
            StoredDocuments.IsDirectJson, ct).ConfigureAwait(false);
        return entries.Where(e => e.Visibility == LessonVisibility.Community
            && (string.IsNullOrWhiteSpace(instrument) || string.Equals(e.Instrument, instrument, StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrWhiteSpace(query) || e.PieceName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || e.SummarySnippet.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (e.Movement?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)))
            .OrderByDescending(e => e.PublishedAt).ThenBy(e => e.ShareToken, StringComparer.Ordinal)
            .Take(Math.Clamp(limit, 1, 50)).ToArray();
    }
}
