using System.Text.Json;
using Azure;
using Azure.Identity;
using Azure.Storage.Files.DataLake;
using Azure.Storage.Files.DataLake.Models;
using Fermata.Core.Serialization;

namespace Fermata.Core.Storage;

public sealed class AdlsObjectStorage(DataLakeFileSystemClient fileSystem) : ObjectStorage
{
    public AdlsObjectStorage(DataLakeServiceClient service, string fileSystemName)
        : this(service.GetFileSystemClient(fileSystemName)) { }

    public AdlsObjectStorage(Uri serviceUri, string fileSystemName)
        : this(new DataLakeServiceClient(serviceUri, new DefaultAzureCredential()), fileSystemName) { }

    public override async Task<T?> ReadJsonAsync<T>(string key, CancellationToken ct = default) where T : default
    {
        try
        {
            var result = await FileClient(key).ReadStreamingAsync(ct).ConfigureAwait(false);
            await using var content = result.Value.Content;
            return await JsonSerializer.DeserializeAsync<T>(content, FermataJson.Options, ct).ConfigureAwait(false);
        }
        catch (RequestFailedException ex) when (IsMissingPath(ex))
        {
            throw new FileNotFoundException($"Object '{key}' was not found.", key, ex);
        }
    }

    public override async Task WriteJsonAsync<T>(string key, T value, CancellationToken ct = default)
    {
        ObjectKey.Validate(key);
        using var buffer = new MemoryStream();
        await JsonSerializer.SerializeAsync(buffer, value, FermataJson.Options, ct).ConfigureAwait(false);
        buffer.Position = 0;
        await EnsureParentDirectoriesAsync(key, ct).ConfigureAwait(false);
        var staging = fileSystem.GetFileClient($"{key[..(key.LastIndexOf('/') + 1)]}{ObjectKey.StagingPrefix}{Guid.NewGuid():N}");
        try
        {
            // Upload creates an empty path before flushing; readers should only see complete JSON.
            await staging.UploadAsync(buffer, overwrite: false, cancellationToken: ct).ConfigureAwait(false);
            await staging.RenameAsync(key, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try { await staging.DeleteIfExistsAsync(cancellationToken: CancellationToken.None).ConfigureAwait(false); }
            catch (Exception cleanup)
            {
                throw new AggregateException("Could not write or clean up the staged ADLS document.", ex, cleanup);
            }
            throw;
        }
    }

    public override async Task<Stream> OpenReadAsync(string key, CancellationToken ct = default)
    {
        try
        {
            return await FileClient(key).OpenReadAsync(cancellationToken: ct).ConfigureAwait(false);
        }
        catch (RequestFailedException ex) when (IsMissingPath(ex))
        {
            throw new FileNotFoundException($"Object '{key}' was not found.", key, ex);
        }
    }

    public override async Task WriteStreamAsync(string key, Stream source, CancellationToken ct = default)
    {
        var client = FileClient(key);
        await EnsureParentDirectoriesAsync(key, ct).ConfigureAwait(false);
        await client.UploadAsync(source, overwrite: true, cancellationToken: ct).ConfigureAwait(false);
    }

    public override async Task<bool> ExistsAsync(string key, CancellationToken ct = default) =>
        (await FileClient(key).ExistsAsync(ct).ConfigureAwait(false)).Value;

    public override async Task<IReadOnlyList<string>> ListKeysAsync(string prefix = "", CancellationToken ct = default)
    {
        var directory = ObjectKey.DirectoryForPrefix(prefix);
        var keys = new List<string>();
        try
        {
            var options = new DataLakeGetPathsOptions { Path = directory.Length == 0 ? null : directory, Recursive = true };
            var paths = fileSystem.GetPathsAsync(options, ct);
            await foreach (var path in paths.ConfigureAwait(false))
            {
                if (path.IsDirectory != true && path.Name.StartsWith(prefix, StringComparison.Ordinal) &&
                    !path.Name.AsSpan(path.Name.LastIndexOf('/') + 1).StartsWith(ObjectKey.StagingPrefix, StringComparison.OrdinalIgnoreCase))
                    keys.Add(path.Name);
            }
        }
        catch (RequestFailedException ex) when (directory.Length != 0 && IsMissingPath(ex)) { }
        keys.Sort(StringComparer.Ordinal);
        return keys;
    }

    public override async Task DeleteAsync(string key, CancellationToken ct = default) =>
        _ = await FileClient(key).DeleteIfExistsAsync(cancellationToken: ct).ConfigureAwait(false);

    private DataLakeFileClient FileClient(string key) => fileSystem.GetFileClient(ObjectKey.Validate(key));

    private async Task EnsureParentDirectoriesAsync(string key, CancellationToken ct)
    {
        for (var index = key.IndexOf('/'); index >= 0; index = key.IndexOf('/', index + 1))
            await fileSystem.GetDirectoryClient(key[..index]).CreateIfNotExistsAsync(cancellationToken: ct).ConfigureAwait(false);
    }

    private static bool IsMissingPath(RequestFailedException ex) =>
        ex.Status == 404 && ex.ErrorCode is "PathNotFound" or "BlobNotFound";
}
