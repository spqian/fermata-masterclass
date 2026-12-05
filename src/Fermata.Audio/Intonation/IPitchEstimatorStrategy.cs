using Fermata.Audio.Dsp;
using Fermata.Core.Models;

namespace Fermata.Audio.Intonation;

public sealed record PitchEstimate(int Midi, double FrequencyHz, double Confidence,
    double? VibratoRateHz = null, double? VibratoWidthCents = null);

public interface IPitchEstimatorStrategy
{
    IntonationMethod Method { get; }
    IReadOnlyList<PitchEstimate> Estimate(AudioSignal body, IReadOnlyList<int> pitches, double a4, CancellationToken ct);
}
