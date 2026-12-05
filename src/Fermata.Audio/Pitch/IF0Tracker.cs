using Fermata.Audio.Dsp;

namespace Fermata.Audio.Pitch;

public readonly record struct F0Frame(double TimeSec, double FrequencyHz, double Confidence, bool Voiced);

public interface IF0Tracker
{
    IReadOnlyList<F0Frame> Track(AudioSignal signal, CancellationToken ct = default);
}
