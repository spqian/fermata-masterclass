using Microsoft.Extensions.Options;

namespace Fermata.Score;

public sealed class HomrRunner
{
    private readonly ScoreProcessRunner runner;
    private readonly IOptions<ScoreOptions> options;
    private readonly Func<string?> resolveExecutable;

    public HomrRunner(ScoreProcessRunner runner, IOptions<ScoreOptions> options)
        : this(runner, options, () => ResolveExecutable(options.Value.HomrPath)) { }

    internal HomrRunner(ScoreProcessRunner runner, IOptions<ScoreOptions> options, Func<string?> resolveExecutable)
    {
        this.runner = runner;
        this.options = options;
        this.resolveExecutable = resolveExecutable;
    }

    public bool IsConfigured => resolveExecutable() is not null;

    public async Task<string> RecognizePageAsync(string pagePngPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var executable = resolveExecutable() ?? throw new FileNotFoundException("Install homr or set HOMR_PATH.");
        var page = Path.GetFullPath(pagePngPath);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, options.Value.HomrTimeoutSeconds)));
        try
        {
            await runner.RunAsync(executable, ["--no-title", page], Path.GetDirectoryName(page)!, timeout.Token);
            return await File.ReadAllTextAsync(Path.ChangeExtension(page, ".musicxml"), timeout.Token);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"homr timed out recognizing {Path.GetFileName(page)}.", ex);
        }
    }

    private static string? ResolveExecutable(string? homrPath)
    {
        if (File.Exists(homrPath))
            return Path.GetFullPath(homrPath);
        var names = OperatingSystem.IsWindows() ? new[] { "homr.exe", "homr" } : ["homr", "homr.exe"];
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var name in names)
            {
                var path = Path.Combine(directory.Trim('"'), name);
                if (File.Exists(path))
                    return Path.GetFullPath(path);
            }
        }
        var home = Environment.GetEnvironmentVariable("USERPROFILE") ??
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var installed = Path.Combine(home, ".fermata-tools", "homr", "Scripts", "homr.exe");
        return home.Length > 0 && File.Exists(installed) ? installed : null;
    }
}
