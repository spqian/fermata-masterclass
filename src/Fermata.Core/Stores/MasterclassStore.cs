using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;

namespace Fermata.Core.Stores;

public sealed class MasterclassStore(IObjectStorage storage)
{
    private readonly StoredDocuments documents = new(storage);

    public async Task<MasterclassManifest> CreateAsync(TenantContext tenant, string pieceName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pieceName);
        var manifest = new MasterclassManifest
        {
            Masterclass = new(tenant.TenantId, tenant.UserId, Guid.NewGuid().ToString("N")),
            PieceName = pieceName
        };
        await SaveAsync(manifest, ct).ConfigureAwait(false);
        return manifest;
    }

    public Task SaveAsync(MasterclassManifest manifest, CancellationToken ct = default) =>
        storage.WriteJsonAsync(StorageKeys.MasterclassManifest(manifest.Masterclass),
            manifest with { UpdatedAt = DateTimeOffset.UtcNow }, ct);

    public Task<MasterclassManifest?> LoadAsync(MasterclassRef reference, CancellationToken ct = default) =>
        documents.FindAsync<MasterclassManifest>(StorageKeys.MasterclassManifest(reference), ct);

    public Task<MasterclassManifest?> LoadAsync(TenantContext tenant, string masterclassId, CancellationToken ct = default) =>
        LoadAsync(new(tenant.TenantId, tenant.UserId, masterclassId), ct);

    public async Task<IReadOnlyList<MasterclassManifest>> ListAsync(TenantContext tenant, CancellationToken ct = default)
    {
        var manifests = await documents.ListAsync<MasterclassManifest>(StorageKeys.MasterclassesPrefix(tenant),
            key => StoredDocuments.IsManifest(key, StorageKeys.MasterclassManifestName), ct).ConfigureAwait(false);
        return manifests.OrderByDescending(manifest => manifest.UpdatedAt).ToArray();
    }

    public Task<int> DeleteAsync(MasterclassRef reference, CancellationToken ct = default) =>
        documents.DeleteTreeAsync(StorageKeys.MasterclassPrefix(reference), StorageKeys.MasterclassManifest(reference), ct);
}
