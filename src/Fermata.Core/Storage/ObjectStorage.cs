using System.Text.Json;
using Fermata.Core.Abstractions;
using Fermata.Core.Serialization;

namespace Fermata.Core.Storage;

public abstract class ObjectStorage : IObjectStorage
{
    public async Task<byte[]> ReadBytesAsync(string key, CancellationToken ct = default)
    {
        await using var source = await OpenReadAsync(key, ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        await source.CopyToAsync(buffer, ct).ConfigureAwait(false);
        return buffer.ToArray();
    }

    public Task WriteBytesAsync(string key, ReadOnlyMemory<byte> data, CancellationToken ct = default) =>
        WriteGeneratedAsync(key, (stream, token) => stream.WriteAsync(data, token).AsTask(), ct);

    public virtual async Task<T?> ReadJsonAsync<T>(string key, CancellationToken ct = default)
    {
        await using var source = await OpenReadAsync(key, ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<T>(source, FermataJson.Options, ct).ConfigureAwait(false);
    }

    public virtual Task WriteJsonAsync<T>(string key, T value, CancellationToken ct = default) =>
        WriteGeneratedAsync(key, (stream, token) => JsonSerializer.SerializeAsync(stream, value, FermataJson.Options, token), ct);

    public async Task ReadToFileAsync(string key, string destinationPath, CancellationToken ct = default)
    {
        await using var source = await OpenReadAsync(key, ct).ConfigureAwait(false);
        await StagedFile.WriteAsync(Path.GetFullPath(destinationPath), source.CopyToAsync, ct).ConfigureAwait(false);
    }

    public async Task WriteFromFileAsync(string key, string sourcePath, CancellationToken ct = default)
    {
        await using var source = OpenFileForRead(sourcePath);
        await WriteStreamAsync(key, source, ct).ConfigureAwait(false);
    }

    protected virtual async Task WriteGeneratedAsync(string key, Func<Stream, CancellationToken, Task> write, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await write(buffer, ct).ConfigureAwait(false);
        buffer.Position = 0;
        await WriteStreamAsync(key, buffer, ct).ConfigureAwait(false);
    }

    protected static FileStream OpenFileForRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

    public abstract Task<Stream> OpenReadAsync(string key, CancellationToken ct = default);
    public abstract Task WriteStreamAsync(string key, Stream source, CancellationToken ct = default);
    public abstract Task<bool> ExistsAsync(string key, CancellationToken ct = default);
    public abstract Task<IReadOnlyList<string>> ListKeysAsync(string prefix = "", CancellationToken ct = default);
    public abstract Task DeleteAsync(string key, CancellationToken ct = default);
}
