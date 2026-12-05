using Fermata.Audio.Dsp;
using Fermata.Core.Models;

namespace Fermata.Audio.Intonation;

public sealed class PolyphonicHarmonicEstimator : IPitchEstimatorStrategy
{
    private const int Fft = 8192;
    private const int Hop = 128;
    private sealed record Peak(double Hz, double Power);
    public IntonationMethod Method => IntonationMethod.PhaseHarmonic;

    public IReadOnlyList<PitchEstimate> Estimate(AudioSignal body, IReadOnlyList<int> pitches, double a4, CancellationToken ct)
    {
        int size = Math.Min(4096, body.Samples.Length - Hop);
        if (size < 256) return [];
        var frames = SpectralMath.Stft(body, size, Hop, Fft, ct).ToArray();
        var peaks = frames.Zip(frames.Skip(1), (a, b) => Peaks(a, b, body.SampleRate)).ToArray();
        var estimates = new List<PitchEstimate>();
        foreach (int pitch in pitches.Distinct().Order())
        {
            ct.ThrowIfCancellationRequested();
            double target = SpectralMath.MidiToHz(pitch, a4);
            var harmonics = Enumerable.Range(1, 4)
                .Select(h => EstimateHarmonic(peaks, target, h, estimates, body.SampleRate / (double)size))
                .OfType<Peak>().ToArray();
            if (harmonics.Length == 0) continue;
            double total = harmonics.Sum(h => h.Power);
            estimates.Add(new(pitch, harmonics.Sum(h => h.Hz * h.Power) / total, Math.Min(1, 0.5 + 0.125 * harmonics.Length)));
        }
        return estimates;
    }

    private static Peak[] Peaks(SpectralFrame previous, SpectralFrame current, int rate)
    {
        double[] power = current.Bins.Select(c => c.Magnitude * c.Magnitude).ToArray();
        double floor = power.Max() * 1e-5;
        return Enumerable.Range(1, power.Length - 2)
            .Where(k => power[k] > floor && power[k] > power[k - 1] && power[k] >= power[k + 1])
            .Select(k => new Peak(SpectralMath.InstantaneousFrequency(previous.Bins[k], current.Bins[k], k, Fft, Hop, rate), power[k]))
            .Where(p => p.Hz > 0).ToArray();
    }

    private static Peak? EstimateHarmonic(Peak[][] frames, double target, int harmonic, List<PitchEstimate> lower, double resolution)
    {
        double expected = target * harmonic;
        var candidates = frames.Select(frame => frame.Where(p => Math.Abs(SpectralMath.Cents(p.Hz, expected)) < 65)
                .Select(p => new Peak(p.Hz / harmonic, ResidualPower(p, lower, resolution) / harmonic))
                .Where(p => p.Power > 0).MaxBy(p => p.Power))
            .OfType<Peak>().ToArray();
        if (candidates.Length < (frames.Length + 1) / 2 || candidates.Length == 0) return null;
        return new(SpectralMath.Quantile(candidates.Select(p => p.Hz), 0.5), candidates.Average(p => p.Power));
    }

    private static double ResidualPower(Peak peak, List<PitchEstimate> lower, double resolution)
    {
        // A phase-coincident lower partial is not independent pitch evidence for this note.
        var overtonePower = lower.Where(p => peak.Hz / p.FrequencyHz >= 1.5)
            .Where(p => Math.Abs(peak.Hz - Math.Round(peak.Hz / p.FrequencyHz) * p.FrequencyHz) < Math.Min(0.8, 0.1 * resolution))
            .Select(_ => peak.Power).DefaultIfEmpty().Max();
        return peak.Power - overtonePower;
    }
}
