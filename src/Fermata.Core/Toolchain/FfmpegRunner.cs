using System.Diagnostics;
using System.Globalization;
using Fermata.Core.Abstractions;

namespace Fermata.Core.Toolchain;

public sealed class FfmpegRunner(
    string ffmpegPath = "ffmpeg", string ffprobePath = "ffprobe", TimeSpan? timeout = null) : IFfmpegRunner
{
    private readonly TimeSpan processTimeout = ValidateTimeout(timeout ?? TimeSpan.FromMinutes(30));

    public Task ExtractAudioAsync(string sourcePath, string wavPath, int sampleRate, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        return RunFfmpegAsync(sourcePath,
            ["-vn", "-ac", "1", "-ar", Format(sampleRate), "-c:a", "pcm_s16le", "-f", "wav", OutputPath(wavPath, ct)], ct);
    }

    public Task TranscodePreviewVideoAsync(string sourcePath, string outputPath, CancellationToken ct) =>
        RunFfmpegAsync(sourcePath, ["-vf", "scale=-2:480", "-c:v", "libx264", "-pix_fmt", "yuv420p",
            "-preset", "fast", "-c:a", "aac", "-movflags", "+faststart", OutputPath(outputPath, ct)], ct);

    public Task ExtractVideoClipAsync(string sourcePath, string outputPath, double startSec, double endSec, CancellationToken ct)
    {
        ValidateSeconds(startSec, nameof(startSec), allowZero: true);
        ValidateSeconds(endSec, nameof(endSec));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(endSec, startSec);
        return RunFfmpegAsync(sourcePath, ["-ss", Format(startSec), "-t", Format(endSec - startSec),
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-movflags", "+faststart", OutputPath(outputPath, ct)], ct);
    }

    public async Task<IReadOnlyList<string>> ExtractFramesAsync(string sourcePath, string outputDirectory,
        double everySeconds, CancellationToken ct)
    {
        ValidateSeconds(everySeconds, nameof(everySeconds));
        var prefix = $"frame_{Guid.NewGuid():N}_";
        var pattern = OutputPath(Path.Combine(outputDirectory, $"{prefix}%08d.jpg"), ct);
        try
        {
            await RunFfmpegAsync(sourcePath, ["-vf", $"fps=1/{Format(everySeconds)}", "-q:v", "3", pattern], ct)
                .ConfigureAwait(false);
            return FindFrames(pattern, prefix).Order(StringComparer.Ordinal).ToArray();
        }
        catch
        {
            foreach (var frame in FindFrames(pattern, prefix))
                File.Delete(frame);
            throw;
        }
    }

    public async Task<double> ProbeDurationSecAsync(string sourcePath, CancellationToken ct)
    {
        var output = await RunAsync(ffprobePath, ["-v", "error", "-show_entries", "format=duration",
            "-of", "default=noprint_wrappers=1:nokey=1", Path.GetFullPath(sourcePath)], ct).ConfigureAwait(false);
        return double.TryParse(output, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
            double.IsFinite(seconds) && seconds >= 0
            ? seconds : throw new InvalidDataException("ffprobe did not report a valid duration.");
    }

    private Task RunFfmpegAsync(string sourcePath, IReadOnlyList<string> arguments, CancellationToken ct) =>
        RunAsync(ffmpegPath, ["-nostdin", "-hide_banner", "-loglevel", "error", "-y", "-i", Path.GetFullPath(sourcePath), .. arguments], ct);

    private async Task<string> RunAsync(string executable, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var deadline = new CancellationTokenSource(processTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        using var process = Process.Start(BuildStartInfo(executable, arguments))
            ?? throw new InvalidOperationException($"Could not start '{executable}'.");
        var stdout = process.StandardOutput.ReadToEndAsync(linked.Token);
        var stderr = process.StandardError.ReadToEndAsync(linked.Token);
        try
        {
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(linked.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException($"'{executable}' exceeded the timeout of {processTimeout}.");
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"'{executable}' exited with code {process.ExitCode}: {await stderr.ConfigureAwait(false)}");
        return await stdout.ConfigureAwait(false);
    }

    private static ProcessStartInfo BuildStartInfo(string executable, IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        return info;
    }

    private static void Kill(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
    }

    private static string OutputPath(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        return fullPath;
    }

    private static IEnumerable<string> FindFrames(string pattern, string prefix) =>
        Directory.EnumerateFiles(Path.GetDirectoryName(pattern)!, $"{prefix}*.jpg");

    private static string Format<T>(T value) where T : IFormattable => value.ToString(null, CultureInfo.InvariantCulture);

    private static void ValidateSeconds(double seconds, string name, bool allowZero = false)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || (!allowZero && seconds == 0))
            throw new ArgumentOutOfRangeException(name);
    }

    private static TimeSpan ValidateTimeout(TimeSpan value) =>
        value > TimeSpan.Zero && value.TotalMilliseconds <= uint.MaxValue - 1
            ? value : throw new ArgumentOutOfRangeException(nameof(value), "Timeout must be finite and positive.");
}
