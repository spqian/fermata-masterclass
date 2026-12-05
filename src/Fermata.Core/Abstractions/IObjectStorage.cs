namespace Fermata.Core.Abstractions;

public interface IObjectStorage
{
    Task<byte[]> ReadBytesAsync(string key, CancellationToken ct = default);
    Task WriteBytesAsync(string key, ReadOnlyMemory<byte> data, CancellationToken ct = default);
    Task<T?> ReadJsonAsync<T>(string key, CancellationToken ct = default);
    Task WriteJsonAsync<T>(string key, T value, CancellationToken ct = default);

    // The caller owns returned streams and any stream supplied for writing.
    Task<Stream> OpenReadAsync(string key, CancellationToken ct = default);
    Task WriteStreamAsync(string key, Stream source, CancellationToken ct = default);
    Task ReadToFileAsync(string key, string destinationPath, CancellationToken ct = default);
    Task WriteFromFileAsync(string key, string sourcePath, CancellationToken ct = default);

    Task<bool> ExistsAsync(string key, CancellationToken ct = default);
    Task<IReadOnlyList<string>> ListKeysAsync(string prefix = "", CancellationToken ct = default);
    Task DeleteAsync(string key, CancellationToken ct = default);
}
