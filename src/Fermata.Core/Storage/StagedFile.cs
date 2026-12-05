namespace Fermata.Core.Storage;

internal static class StagedFile
{
    internal static async Task WriteAsync(string path, Func<Stream, CancellationToken, Task> write, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(path) ?? throw new ArgumentException("Expected a file path.", nameof(path));
        Directory.CreateDirectory(directory);
        var staging = Path.Combine(directory, $"{ObjectKey.StagingPrefix}{Guid.NewGuid():N}");
        var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            await using (output.ConfigureAwait(false))
                await write(output, ct).ConfigureAwait(false);
            const int maxAttempts = 6;
            for (var attempt = 1; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    File.Move(staging, path, overwrite: true);
                    break;
                }
                catch (Exception ex) when (OperatingSystem.IsWindows() && attempt < maxAttempts &&
                    ex is IOException or UnauthorizedAccessException)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(15 * attempt), ct).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            File.Delete(staging);
        }
    }
}
