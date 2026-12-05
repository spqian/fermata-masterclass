using System.IO.Compression;
using System.Xml.Linq;
using Microsoft.Extensions.Options;

namespace Fermata.Score;

public sealed class AudiverisRunner(ScoreProcessRunner runner, IOptions<ScoreOptions> options)
{
    public bool IsConfigured => FindApplication() is not null;

    public async Task<string> RecognizeAsync(string scorePath, string directory, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var app = FindApplication() ?? throw new FileNotFoundException("Set AUDIVERIS_HOME to an installation with audiveris.jar.");
        var javaHome = options.Value.JavaHome ?? Environment.GetEnvironmentVariable("JAVA_HOME");
        var java = OperatingSystem.IsWindows() ? "java.exe" : "java";
        var executable = string.IsNullOrWhiteSpace(javaHome) ? java : Path.GetFullPath(Path.Combine(javaHome, "bin", java));
        var output = Directory.CreateDirectory(Path.Combine(directory, "omr")).FullName;
        await runner.RunAsync(executable,
            ["-Djava.awt.headless=true", "-cp", Path.Combine(app, "*"), "Audiveris",
                "-batch", "-export", "-output", output, Path.GetFullPath(scorePath)], directory, ct);
        var archives = Directory.GetFiles(output, "*.mxl", SearchOption.AllDirectories);
        var archive = archives.SingleOrDefault() ?? throw new InvalidDataException("Audiveris produced no MXL score.");
        return await ExtractMusicXmlAsync(archive, ct);
    }

    public static async Task<string> ExtractMusicXmlAsync(string archivePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var archive = ZipFile.OpenRead(archivePath);
        var container = archive.GetEntry("META-INF/container.xml");
        var rootPath = container is null ? null : await ReadRootPathAsync(container, ct);
        var score = rootPath is not null ? archive.GetEntry(rootPath) : archive.Entries.FirstOrDefault(IsScoreEntry);
        using var reader = new StreamReader((score ?? throw new InvalidDataException("MXL has no score document.")).Open());
        return await reader.ReadToEndAsync(ct);
    }

    private static async Task<string?> ReadRootPathAsync(ZipArchiveEntry container, CancellationToken ct)
    {
        using var stream = container.Open();
        var xml = await XDocument.LoadAsync(stream, LoadOptions.None, ct);
        return xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile")?.Attribute("full-path")?.Value;
    }

    private static bool IsScoreEntry(ZipArchiveEntry entry) =>
        !entry.FullName.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase) &&
        Path.GetExtension(entry.Name).ToLowerInvariant() is ".xml" or ".musicxml";

    private string? FindApplication()
    {
        var home = options.Value.AudiverisHome ?? Environment.GetEnvironmentVariable("AUDIVERIS_HOME");
        if (string.IsNullOrWhiteSpace(home))
            return null;
        var application = new[] { home, Path.Combine(home, "app"), Path.Combine(home, "lib"), Path.Combine(home, "Audiveris", "app") }
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "audiveris.jar")));
        return application is null ? null : Path.GetFullPath(application);
    }
}
