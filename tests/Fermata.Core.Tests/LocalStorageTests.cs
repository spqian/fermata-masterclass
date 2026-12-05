using Fermata.Core.Storage;

namespace Fermata.Core.Tests;

public sealed class LocalStorageTests : IDisposable
{
    private readonly StorageWorkspace workspace = new();

    [Fact]
    public async Task Writes_lists_and_deletes_bytes_using_exact_prefixes()
    {
        await workspace.Storage.WriteBytesAsync("take/a.bin", new byte[] { 1, 2 }, TestContextToken);
        await workspace.Storage.WriteBytesAsync("take/b.bin", new byte[] { 3 }, TestContextToken);
        await workspace.Storage.WriteBytesAsync("takeaway/a.bin", new byte[] { 4 }, TestContextToken);
        await workspace.Storage.WriteBytesAsync("take/a.bin", new byte[] { 5 }, TestContextToken);

        Assert.Equal(new byte[] { 5 }, await workspace.Storage.ReadBytesAsync("take/a.bin", TestContextToken));
        Assert.Equal(["take/a.bin", "take/b.bin"], await workspace.Storage.ListKeysAsync("take/", TestContextToken));
        Assert.Equal(["take/a.bin"], await workspace.Storage.ListKeysAsync("take/a", TestContextToken));
        await workspace.Storage.DeleteAsync("take/a.bin", TestContextToken);
        await workspace.Storage.DeleteAsync("take/a.bin", TestContextToken);
        Assert.False(await workspace.Storage.ExistsAsync("take/a.bin", TestContextToken));
        await Assert.ThrowsAsync<FileNotFoundException>(() => workspace.Storage.ReadBytesAsync("unknown/a.bin", TestContextToken));
    }

    [Fact]
    public async Task Streams_and_file_helpers_do_not_take_ownership_of_caller_streams()
    {
        var destination = Path.Combine(workspace.DirectoryPath, "download", "take.wav");
        using var source = new MemoryStream(new byte[] { 9, 8, 7 });
        source.Position = 1;
        await workspace.Storage.WriteStreamAsync("input/take.wav", source, TestContextToken);
        Assert.True(source.CanRead);
        await workspace.Storage.ReadToFileAsync("input/take.wav", destination, TestContextToken);
        await workspace.Storage.WriteFromFileAsync("output/take.wav", destination, TestContextToken);
        Assert.Equal(new byte[] { 8, 7 }, await workspace.Storage.ReadBytesAsync("output/take.wav", TestContextToken));
    }

    [Theory]
    [InlineData("../outside.json")]
    [InlineData("path/../../outside")]
    [InlineData("path\\..\\outside")]
    [InlineData("/rooted")]
    [InlineData("C:/absolute")]
    [InlineData("drive/stream:private")]
    [InlineData("folder/NUL.txt")]
    public async Task Rejects_unsafe_storage_keys(string key)
    {
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await workspace.Storage.WriteBytesAsync(key, new byte[] { 1 }, TestContextToken));
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await workspace.Storage.OpenReadAsync(key, TestContextToken));
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await workspace.Storage.ListKeysAsync(key, TestContextToken));
    }

    [Fact]
    public async Task Overwrite_retries_until_a_Windows_reader_releases_the_file()
    {
        if (!OperatingSystem.IsWindows())
            return;

        const string key = "session.json";
        await workspace.Storage.WriteBytesAsync(key, new byte[] { 1 }, TestContextToken);
        using var replacement = new MemoryStream();
        Task replace;
        using (File.OpenRead(Path.Combine(workspace.DirectoryPath, "objects", key)))
        {
            replace = workspace.Storage.WriteStreamAsync(key, replacement, TestContextToken);
            Assert.False(replace.IsCompleted);
        }

        await replace;
        Assert.Empty(await workspace.Storage.ReadBytesAsync(key, TestContextToken));
    }

    [Fact]
    public async Task Canceled_overwrite_preserves_the_original()
    {
        const string key = "take/a.bin";
        await workspace.Storage.WriteBytesAsync(key, new byte[] { 1 }, TestContextToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await workspace.Storage.WriteBytesAsync(key, new byte[] { 2 }, new CancellationToken(canceled: true)));
        Assert.Equal(new byte[] { 1 }, await workspace.Storage.ReadBytesAsync(key, TestContextToken));
    }

    public void Dispose() => workspace.Dispose();

    private static CancellationToken TestContextToken => CancellationToken.None;
}

internal sealed class StorageWorkspace : IDisposable
{
    internal string DirectoryPath { get; } = Path.Combine(AppContext.BaseDirectory, $"storage-tests-{Guid.NewGuid():N}");
    internal LocalObjectStorage Storage => new(Path.Combine(DirectoryPath, "objects"));

    public void Dispose()
    {
        if (Directory.Exists(DirectoryPath))
            Directory.Delete(DirectoryPath, recursive: true);
    }
}
