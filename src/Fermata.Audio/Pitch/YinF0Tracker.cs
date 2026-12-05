using Fermata.Audio.Dsp;
using Microsoft.Extensions.Options;

namespace Fermata.Audio.Pitch;

public sealed class YinF0Tracker(IOptions<AudioOptions> options) : IF0Tracker
{
    public IReadOnlyList<F0Frame> Track(AudioSignal signal, CancellationToken ct = default)
    {
        var frames = new List<F0Frame>();
        int rate = signal.SampleRate;
        int maxLag = rate / 45;
        int minLag = Math.Max(2, rate / 2100);
        int body = rate / 50;
        int hop = Math.Max(1, rate / 100);
        var curve = new double[maxLag + 2];
        var differences = new double[curve.Length];
        for (int center = body / 2; center + body / 2 < signal.Samples.Length; center += hop)
        {
            ct.ThrowIfCancellationRequested();
            int reachable = Math.Min(maxLag, Math.Min(center, signal.Samples.Length - center) * 2 - body - 2);
            frames.Add(Estimate(signal.Samples, center, body, rate, minLag, reachable, curve, differences));
        }
        return frames;
    }

    private F0Frame Estimate(float[] samples, int center, int body, int rate, int minLag, int maxLag, double[] curve, double[] differences)
    {
        double time = (double)center / rate;
        if (maxLag <= minLag || Energy(samples.AsSpan(center - body / 2, body)) < options.Value.SilenceRms)
            return new(time, 0, 0, false);
        FillCurve(samples, center, body, maxLag + 1, curve, differences);
        int lag = FirstDip(curve, minLag, maxLag, options.Value.YinThreshold);
        if (lag == 0) return new(time, 0, 0, false);
        double refined = lag + SpectralMath.ParabolicOffset(differences[lag - 1], differences[lag], differences[lag + 1]);
        double confidence = Math.Clamp(1 - curve[lag], 0, 1);
        return new(time, rate / refined, confidence, confidence >= options.Value.VoicingThreshold);
    }

    private static double Energy(ReadOnlySpan<float> samples)
    {
        double square = 0;
        foreach (float sample in samples) square += sample * sample;
        return Math.Sqrt(square / samples.Length);
    }

    private static void FillCurve(float[] samples, int center, int body, int maxLag, double[] curve, double[] differences)
    {
        double total = 0;
        curve[0] = 1;
        for (int lag = 1; lag <= maxLag; lag++)
        {
            int start = center - (body + lag) / 2;
            double difference = differences[lag] = Difference(samples, start, body, lag);
            total += difference;
            curve[lag] = total > 0 ? difference * lag / total : 1;
        }
    }

    private static double Difference(float[] samples, int start, int count, int lag)
    {
        double sum = 0;
        for (int i = start; i < start + count; i++)
        {
            double delta = samples[i] - samples[i + lag];
            sum += delta * delta;
        }
        return sum;
    }

    private static int FirstDip(double[] curve, int min, int max, double threshold)
    {
        for (int lag = min; lag <= max; lag++)
        {
            if (curve[lag] < threshold && curve[lag] <= curve[lag + 1]) return lag;
        }
        return 0;
    }
}
