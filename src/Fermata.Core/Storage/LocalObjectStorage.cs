namespace Fermata.Core.Storage;

public sealed class LocalObjectStorage(string baseDirectory) : ObjectStorage
{
    private static readonly EnumerationOptions ListingOptions = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false
    };

    private readonly string root = Path.GetFullPath(baseDirectory);

    public override Task<Stream> OpenReadAsync(string key, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var path = Resolve(ObjectKey.Validate(key));
        try
        {
            return Task.FromResult<Stream>(OpenFileForRead(path));
        }
        catch (DirectoryNotFoundException ex)
        {
            throw new FileNotFoundException($"Object '{key}' was not found.", key, ex);
        }
    }

    public override Task WriteStreamAsync(string key, Stream source, CancellationToken ct = default) =>
        WriteGeneratedAsync(key, source.CopyToAsync, ct);

    protected override Task WriteGeneratedAsync(string key, Func<Stream, CancellationToken, Task> write, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return StagedFile.WriteAsync(Resolve(ObjectKey.Validate(key)), write, ct);
    }

    public override Task<bool> ExistsAsync(string key, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(File.Exists(Resolve(ObjectKey.Validate(key))));
    }

    public override Task<IReadOnlyList<string>> ListKeysAsync(string prefix = "", CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var directory = Resolve(ObjectKey.DirectoryForPrefix(prefix));
        if (!Directory.Exists(directory))
            return Task.FromResult<IReadOnlyList<string>>([]);

        var keys = new List<string>();
        foreach (var file in Directory.EnumerateFiles(directory, "*", ListingOptions))
        {
            ct.ThrowIfCancellationRequested();
            var key = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
            if (key.StartsWith(prefix, StringComparison.Ordinal) && !IsStagingFile(file))
                keys.Add(key);
        }
        keys.Sort(StringComparer.Ordinal);
        return Task.FromResult<IReadOnlyList<string>>(keys);
    }

    public override Task DeleteAsync(string key, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var path = Resolve(ObjectKey.Validate(key));
        try { File.Delete(path); }
        catch (DirectoryNotFoundException) { }
        return Task.CompletedTask;
    }

    private string Resolve(string key)
    {
        RejectLink(root);
        return key.Length == 0 ? root : key.Split('/').Aggregate(root, AppendSegment);
    }

    private static string AppendSegment(string directory, string segment)
    {
        var path = Path.Combine(directory, segment);
        RejectLink(path);
        return path;
    }

    private static void RejectLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Storage paths cannot traverse symbolic links or reparse points.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private static bool IsStagingFile(string path) =>
        Path.GetFileName(path).StartsWith(ObjectKey.StagingPrefix, StringComparison.OrdinalIgnoreCase);
}
