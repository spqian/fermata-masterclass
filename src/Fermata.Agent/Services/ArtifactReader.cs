using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;
using Fermata.Core.Stores;

namespace Fermata.Agent.Services;

internal sealed class ArtifactReader(IObjectStorage storage, SessionManifest session, MasterclassManifest? masterclass = null)
{
    private readonly ArtifactCatalog catalog = new(session, masterclass);

    internal async Task<T?> ReadAsync<T>(string relative, CancellationToken ct, string? alias = null)
    {
        var key = await FindAsync(relative, ct, alias);
        return key is null ? default : await storage.ReadJsonAsync<T>(key, ct);
    }

    internal Task<string?> FindAsync(string relative, CancellationToken ct, string? alias = null) =>
        FindFirstAsync(storage, ct, alias is null ? null : catalog.Resolve(alias),
            session.Artifacts.GetValueOrDefault(relative), StorageKeys.SessionArtifact(session.Session, relative));

    internal async Task<T?> ReadScoreAsync<T>(string relative, string alias, CancellationToken ct)
    {
        var key = await FindFirstAsync(storage, ct, catalog.Resolve(alias), session.Artifacts.GetValueOrDefault(relative),
            masterclass?.Artifacts.GetValueOrDefault(relative),
            masterclass is null ? null : StorageKeys.MasterclassArtifact(masterclass.Masterclass, relative),
            StorageKeys.SessionArtifact(session.Session, relative));
        return key is null ? default : await storage.ReadJsonAsync<T>(key, ct);
    }

    internal static async Task<T?> ReadSessionAsync<T>(IObjectStorage storage, SessionRef reference, string relative,
        CancellationToken ct)
    {
        var key = StorageKeys.SessionArtifact(reference, relative);
        return await storage.ExistsAsync(key, ct) ? await storage.ReadJsonAsync<T>(key, ct) : default;
    }

    private static async Task<string?> FindFirstAsync(IObjectStorage storage, CancellationToken ct, params string?[] keys)
    {
        foreach (var key in keys.OfType<string>().Where(key => key.Length > 0).Distinct(StringComparer.Ordinal))
            if (await storage.ExistsAsync(key, ct))
                return key;
        return null;
    }

    internal static bool SameOwner(SessionRef session, MasterclassRef masterclass) =>
        session.TenantId == masterclass.TenantId && session.UserId == masterclass.UserId;
}
