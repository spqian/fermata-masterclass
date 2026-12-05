using System.Numerics;
using Fermata.Core.Models;
using MathNet.Numerics.IntegralTransforms;

namespace Fermata.Audio.Dsp;

public sealed record SpectralFrame(double TimeSec, Complex[] Bins);

public static class SpectralMath
{
    private static readonly double[] JustMajor = [1, 16d / 15, 9d / 8, 6d / 5, 5d / 4, 4d / 3, 45d / 32, 3d / 2, 8d / 5, 5d / 3, 9d / 5, 15d / 8];
    private static readonly double[] Pythagorean = [1, 256d / 243, 9d / 8, 32d / 27, 81d / 64, 4d / 3, 729d / 512, 3d / 2, 128d / 81, 27d / 16, 16d / 9, 243d / 128];
    private static readonly string[] PitchNames = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    public static double MidiToHz(double midi, double a4 = 440) => a4 * Math.Pow(2, (midi - 69) / 12);
    public static double HzToMidi(double hz, double a4 = 440) => 69 + 12 * Math.Log2(hz / a4);
    public static double Cents(double hz, double referenceHz) => 1200 * Math.Log2(hz / referenceHz);
    public static int PitchClass(int midi) => (midi % 12 + 12) % 12;
    public static string PitchClassName(int midi) => PitchNames[PitchClass(midi)];
    public static int Tonic(ScoreKeySignature? key) =>
        PitchClass(7 * (key?.Fifths ?? 0) + (string.Equals(key?.Mode, "minor", StringComparison.OrdinalIgnoreCase) ? 9 : 0));

    public static double TemperamentOffset(int midi, ScoreKeySignature? key, string temperament)
    {
        int degree = PitchClass(midi - Tonic(key));
        return temperament switch
        {
            "12_tet" => 0,
            "just" => 1200 * Math.Log2(JustMajor[degree]) - 100 * degree,
            "pythagorean" => 1200 * Math.Log2(Pythagorean[degree]) - 100 * degree,
            _ => throw new ArgumentOutOfRangeException(nameof(temperament))
        };
    }

    public static double[] Hann(int size) =>
        Enumerable.Range(0, size).Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / size)).ToArray();

    public static IEnumerable<SpectralFrame> Stft(AudioSignal signal, int windowSize, int hop, int fftSize, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(hop);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowSize);
        ArgumentOutOfRangeException.ThrowIfLessThan(fftSize, windowSize);
        var window = Hann(windowSize);
        int last = Math.Max(0, signal.Samples.Length - windowSize);
        for (int offset = 0; offset <= last && offset < signal.Samples.Length; offset += hop)
        {
            ct.ThrowIfCancellationRequested();
            var bins = new Complex[fftSize];
            int count = Math.Min(windowSize, signal.Samples.Length - offset);
            for (int i = 0; i < count; i++) bins[i] = new(signal.Samples[offset + i] * window[i], 0);
            Fourier.Forward(bins, FourierOptions.Matlab);
            yield return new((offset + count / 2d) / signal.SampleRate, bins[..(fftSize / 2 + 1)]);
        }
    }

    public static double InstantaneousFrequency(Complex previous, Complex current, int bin, int fftSize, int hop, int rate)
    {
        double expected = 2 * Math.PI * bin * hop / fftSize;
        double residual = Math.IEEERemainder(current.Phase - previous.Phase - expected, 2 * Math.PI);
        return (expected + residual) * rate / (2 * Math.PI * hop);
    }

    public static double ParabolicOffset(double left, double center, double right)
    {
        double curvature = left - 2 * center + right;
        return Math.Abs(curvature) < 1e-20 ? 0 : Math.Clamp(0.5 * (left - right) / curvature, -1, 1);
    }

    internal static double PeakBin(double[] magnitudes, int i) => i + ParabolicOffset(
        Math.Log(Math.Max(1e-20, magnitudes[i - 1])), Math.Log(Math.Max(1e-20, magnitudes[i])),
        Math.Log(Math.Max(1e-20, magnitudes[i + 1])));

    internal static double Quantile(IEnumerable<double> values, double fraction) => QuantileSorted(values.Order().ToArray(), fraction);
    internal static double QuantileSorted(double[] sorted, double fraction)
    {
        if (sorted.Length == 0) return double.NaN;
        double index = (sorted.Length - 1) * fraction;
        int lo = (int)index;
        return sorted[lo] + (sorted[(int)Math.Ceiling(index)] - sorted[lo]) * (index - lo);
    }
}
