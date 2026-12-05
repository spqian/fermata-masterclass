using Fermata.Audio.Dsp;
using Fermata.Core.Models;

namespace Fermata.Audio.Alignment;

internal sealed record ScoreEvent(double Time, VerifiedNote[] Notes, int[] Pitches);

internal static class ScoreTimeline
{
    internal const double SecondsPerBeat = 0.5;

    public static ScoreEvent[] Build(VerifiedScore score)
    {
        var bars = score.Notes.GroupBy(n => n.Measure).OrderBy(g => g.Key).ToArray();
        if (bars.Length == 0) return [];
        double origin = bars.SelectMany(b => b).Min(n => n.BeatInBar) < 1 ? 0 : 1;
        var spans = bars.Select(b => Math.Ceiling(b.Max(n => n.BeatInBar - origin + (n.DurationBeats ?? 1)))).ToArray();
        double meter = Math.Max(1, SpectralMath.Quantile(spans.Take(Math.Max(1, spans.Length - 1)), 0.5));
        var events = new List<ScoreEvent>();
        double beat = 0;
        for (int i = 0; i < bars.Length; i++)
        {
            double barBeat = beat;
            events.AddRange(bars[i].GroupBy(n => n.BeatInBar).OrderBy(n => n.Key)
                .Select(g => new ScoreEvent((barBeat + g.Key - origin) * SecondsPerBeat,
                    g.ToArray(), g.SelectMany(n => n.PitchMidi).Distinct().Order().ToArray())));
            beat += Math.Max(meter, spans[i]) + (i + 1 < bars.Length ? Math.Max(0, bars[i + 1].Key - bars[i].Key - 1) * meter : 0);
        }
        return events.ToArray();
    }
}
