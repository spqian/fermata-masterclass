using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;

namespace Fermata.Core.Stores;

public sealed class UserProfileStore(IObjectStorage storage)
{
    private readonly StoredDocuments documents = new(storage);

    public Task SaveAsync(UserProfile profile, CancellationToken ct = default) =>
        storage.WriteJsonAsync(StorageKeys.UserProfile(profile.GoogleSub), profile, ct);

    public Task<UserProfile?> LoadAsync(string googleSub, CancellationToken ct = default) =>
        documents.FindAsync<UserProfile>(StorageKeys.UserProfile(googleSub), ct);

    public Task<IReadOnlyList<UserProfile>> ListAsync(CancellationToken ct = default) =>
        documents.ListAsync<UserProfile>(StorageKeys.UserProfilesPrefix, StoredDocuments.IsDirectJson, ct);

    public Task DeleteAsync(string googleSub, CancellationToken ct = default) =>
        storage.DeleteAsync(StorageKeys.UserProfile(googleSub), ct);
}
