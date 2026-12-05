using Fermata.Audio.Alignment;
using Fermata.Audio.Dsp;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Microsoft.Extensions.Options;

namespace Fermata.Audio.Analysis;

public sealed class RhythmAnalyzer(IOptions<AudioOptions> options) : IRhythmAnalyzer
{
    private sealed record Onset(int Measure, double Beat, double Time, double? OffsetMs);
    private sealed record Interval(int Measure, double SecondsPerBeat);

    public RhythmResult Analyze(AlignmentResult alignment, VerifiedScore score, string instrumentProfile)
    {
        var beats = ScoreTimeline.Build(score).SelectMany(e => e.Notes.Select(n => (n.NoteId, Beat: e.Time / ScoreTimeline.SecondsPerBeat)))
            .ToLookup(n => n.NoteId, n => n.Beat);
        var onsets = alignment.Notes.Where(n => n.Matched && !n.MatchedToWildcard && n.Measure.HasValue)
            .Select(n => ToOnset(n, beats)).OfType<Onset>().GroupBy(n => (n.Measure, n.Beat))
            .Select(g => g.MinBy(n => n.Time)!).OrderBy(n => n.Beat).ToArray();
        var intervals = onsets.Zip(onsets.Skip(1), ToInterval).OfType<Interval>().ToArray();
        double pulse = SpectralMath.Quantile(intervals.Select(i => i.SecondsPerBeat), 0.5);
        double origin = SpectralMath.Quantile(onsets.Select(n => n.Time - n.Beat * pulse), 0.5);
        return new()
        {
            MedianTempoBpm = double.IsFinite(pulse) ? 60 / pulse : null,
            PerBar = onsets.GroupBy(n => n.Measure).Select(g =>
                Bar(g, intervals.Where(i => i.Measure == g.Key).Select(i => i.SecondsPerBeat).ToArray(), pulse, origin)).ToArray()
        };
    }

    private static Onset? ToOnset(AlignedNote n, ILookup<string, double> beats)
    {
        double? beat = beats[n.NoteId ?? ""].Select(b => (double?)b).FirstOrDefault() ?? n.ScoreTimeSec / ScoreTimeline.SecondsPerBeat;
        return beat.HasValue ? new(n.Measure!.Value, beat.Value, n.PerformedTimeSec, n.TimingOffsetMs) : null;
    }

    private static Interval? ToInterval(Onset a, Onset b)
    {
        double delta = b.Beat - a.Beat;
        return delta > 0 && b.Time > a.Time ? new(a.Measure, (b.Time - a.Time) / delta) : null;
    }

    private RhythmBarMetric Bar(IGrouping<int, Onset> notes, double[] intervals, double pulse, double origin)
    {
        double median = SpectralMath.Quantile(intervals, 0.5);
        return new()
        {
            Measure = notes.Key, TempoBpm = double.IsFinite(median) ? 60 / median : null,
            RubatoPercent = intervals.Length > 0 ? 100 * (60 / intervals.Min() - 60 / intervals.Max()) / (60 / median) : null,
            Hesitation = double.IsFinite(pulse) && intervals.Any(dt => dt > 1.5 * pulse && dt - pulse > 0.12),
            OffPulseOffsetsMs = notes.Select(n => n.OffsetMs ?? (n.Time - (n.Beat * pulse + origin)) * 1000)
                .Where(ms => Math.Abs(ms) > options.Value.OffPulseMilliseconds).ToArray()
        };
    }
}
