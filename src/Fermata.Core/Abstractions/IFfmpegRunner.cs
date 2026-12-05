namespace Fermata.Core.Abstractions;

public interface IFfmpegRunner
{
    Task ExtractAudioAsync(string sourcePath, string wavPath, int sampleRate, CancellationToken ct);
    Task TranscodePreviewVideoAsync(string sourcePath, string outputPath, CancellationToken ct);
    Task ExtractVideoClipAsync(string sourcePath, string outputPath, double startSec, double endSec, CancellationToken ct);
    Task<IReadOnlyList<string>> ExtractFramesAsync(string sourcePath, string outputDirectory, double everySeconds, CancellationToken ct);
    Task<double> ProbeDurationSecAsync(string sourcePath, CancellationToken ct);
}
