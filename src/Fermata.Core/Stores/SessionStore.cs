using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;

namespace Fermata.Core.Stores;

public sealed class SessionStore(IObjectStorage storage)
{
    private readonly StoredDocuments documents = new(storage);

    public async Task<SessionManifest> CreateAsync(TenantContext tenant, SessionKind kind = SessionKind.Lesson,
        CancellationToken ct = default)
    {
        var manifest = new SessionManifest
        {
            Session = new(tenant.TenantId, tenant.UserId, Guid.NewGuid().ToString("N")),
            Kind = kind
        };
        await SaveAsync(manifest, ct).ConfigureAwait(false);
        return manifest;
    }

    public Task SaveAsync(SessionManifest manifest, CancellationToken ct = default) =>
        storage.WriteJsonAsync(StorageKeys.SessionManifest(manifest.Session),
            manifest with { UpdatedAt = DateTimeOffset.UtcNow }, ct);

    public Task<SessionManifest?> LoadAsync(SessionRef reference, CancellationToken ct = default) =>
        documents.FindAsync<SessionManifest>(StorageKeys.SessionManifest(reference), ct);

    public Task<SessionManifest?> LoadAsync(TenantContext tenant, string sessionId, CancellationToken ct = default) =>
        LoadAsync(new(tenant.TenantId, tenant.UserId, sessionId), ct);

    public async Task<IReadOnlyList<SessionManifest>> ListAsync(TenantContext tenant, CancellationToken ct = default)
    {
        var manifests = await documents.ListAsync<SessionManifest>(StorageKeys.SessionsPrefix(tenant),
            key => StoredDocuments.IsManifest(key, StorageKeys.SessionManifestName), ct).ConfigureAwait(false);
        return manifests.OrderByDescending(manifest => manifest.UpdatedAt).ToArray();
    }

    public Task<int> DeleteAsync(SessionRef reference, CancellationToken ct = default) =>
        documents.DeleteTreeAsync(StorageKeys.SessionPrefix(reference), StorageKeys.SessionManifest(reference), ct);
}
