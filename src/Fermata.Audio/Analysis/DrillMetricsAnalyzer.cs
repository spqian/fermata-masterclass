using Fermata.Audio.Dsp;
using Fermata.Audio.Transcription;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;

namespace Fermata.Audio.Analysis;

public sealed class DrillMetricsAnalyzer(TranscriberSelector selector) : IDrillMetricsAnalyzer
{
    public async Task<DrillMetricsResult> AnalyzeAsync(string wav16kPath, CancellationToken ct)
    {
        var signal = await WavReader.ReadAsync(wav16kPath, ct).ConfigureAwait(false);
        return Analyze(signal, ct);
    }

    public DrillMetricsResult Analyze(AudioSignal signal, CancellationToken ct = default)
    {
        var notes = selector.Select("").Transcribe(signal, ct);
        var onsets = new List<double>();
        foreach (var note in notes.OrderBy(n => n.StartSec))
            if (onsets.Count == 0 || note.StartSec - onsets[^1] > 0.035) onsets.Add(note.StartSec);
        var intervals = onsets.Zip(onsets.Skip(1), (a, b) => b - a).ToArray();
        double? mean = intervals.Length > 0 ? intervals.Average() : null;
        double? median = intervals.Length > 0 ? SpectralMath.Quantile(intervals, 0.5) : null;
        return new()
        {
            DurationSec = signal.DurationSec, NoteCount = notes.Count, MeanIoiSec = mean, MedianIoiSec = median,
            IoiStdDevSec = mean.HasValue ? Math.Sqrt(intervals.Average(i => Math.Pow(i - mean.Value, 2))) : null,
            TempoBpm = 60 / median, PitchHistogram = notes.GroupBy(n => n.PitchMidi).ToDictionary(g => g.Key, g => g.Count())
        };
    }
}
