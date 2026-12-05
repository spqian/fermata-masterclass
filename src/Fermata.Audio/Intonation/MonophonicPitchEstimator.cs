using Fermata.Audio.Dsp;
using Fermata.Audio.Pitch;
using Fermata.Core.Models;

namespace Fermata.Audio.Intonation;

public sealed class MonophonicPitchEstimator(IF0Tracker tracker) : IPitchEstimatorStrategy
{
    public IntonationMethod Method => IntonationMethod.Swiftf0;

    public IReadOnlyList<PitchEstimate> Estimate(AudioSignal body, IReadOnlyList<int> pitches, double a4, CancellationToken ct)
    {
        int midi = pitches.Single();
        double target = SpectralMath.MidiToHz(midi, a4);
        var frames = tracker.Track(body, ct).Where(f => f.Voiced && f.FrequencyHz > 0)
            .Select(f => (f.TimeSec, Cents: SpectralMath.Cents(f.FrequencyHz, target), f.Confidence))
            .Where(f => Math.Abs(f.Cents) < 150).ToArray();
        if (frames.Length < 3) return [];
        double[] contour = frames.Select(f => f.Cents).ToArray();
        double center = SpectralMath.Quantile(contour, 0.5);
        double width = SpectralMath.Quantile(contour, 0.95) - SpectralMath.Quantile(contour, 0.05);
        var crossings = UpwardCrossings(frames, center);
        double? rate = VibratoRate(crossings, width);
        if (rate is not null)
            center = SpectralMath.Quantile(frames.Where(f => f.TimeSec >= crossings[0] && f.TimeSec < crossings[^1])
                .Select(f => f.Cents), 0.5);
        return [new(midi, target * Math.Pow(2, center / 1200), frames.Average(f => f.Confidence), rate, width)];
    }

    private static double[] UpwardCrossings((double TimeSec, double Cents, double Confidence)[] frames, double center) =>
        frames.Zip(frames.Skip(1)).Where(p => p.First.Cents < center && p.Second.Cents >= center)
            .Select(p => p.First.TimeSec + (p.Second.TimeSec - p.First.TimeSec)
                * (center - p.First.Cents) / (p.Second.Cents - p.First.Cents)).ToArray();

    private static double? VibratoRate(double[] crossings, double width)
    {
        if (width < 8 || crossings.Length < 3) return null;
        var periods = crossings.Zip(crossings.Skip(1), (a, b) => b - a).ToArray();
        double period = SpectralMath.Quantile(periods, 0.5);
        return period is >= 0.09 and <= 0.34 && periods.Count(p => Math.Abs(p - period) < period * 0.25) >= periods.Length * 0.75
            ? 1 / period : null;
    }
}
