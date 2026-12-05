using Fermata.Core.Abstractions;

namespace Fermata.Core.Stores;

internal sealed class StoredDocuments(IObjectStorage storage)
{
    internal async Task<T?> FindAsync<T>(string key, CancellationToken ct) where T : class
    {
        try { return await storage.ReadJsonAsync<T>(key, ct).ConfigureAwait(false); }
        catch (FileNotFoundException) { return null; }
    }

    internal async Task<IReadOnlyList<T>> ListAsync<T>(string prefix, Func<string, bool> match, CancellationToken ct)
        where T : class
    {
        var results = new List<T>();
        var keys = await storage.ListKeysAsync(prefix, ct).ConfigureAwait(false);
        foreach (var key in keys.Where(key => match(key[prefix.Length..])))
        {
            if (await FindAsync<T>(key, ct).ConfigureAwait(false) is { } document)
                results.Add(document);
        }
        return results;
    }

    internal async Task<int> DeleteTreeAsync(string prefix, string manifestKey, CancellationToken ct)
    {
        var keys = await storage.ListKeysAsync(prefix, ct).ConfigureAwait(false);
        foreach (var key in keys.Where(key => key != manifestKey))
            await storage.DeleteAsync(key, ct).ConfigureAwait(false);
        await storage.DeleteAsync(manifestKey, ct).ConfigureAwait(false);
        return keys.Count;
    }

    internal static bool IsDirectJson(string relative) =>
        !relative.Contains('/') && relative.EndsWith(".json", StringComparison.Ordinal);

    internal static bool IsManifest(string relative, string filename)
    {
        var parts = relative.Split('/');
        return parts.Length == 2 && parts[1] == filename;
    }
}
