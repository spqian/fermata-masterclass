using Fermata.Audio.Dsp;
using Fermata.Audio.Onnx;
using Fermata.Core.Models;
using Microsoft.Extensions.Options;

namespace Fermata.Audio.Transcription;

public sealed class BasicPitchTranscriber(OnnxModelRegistry models, IOptions<AudioOptions> options) : INoteTranscriber
{
    private static readonly int[] Overtones = [12, 19, 24, 28, 31, 34, 36];

    public IReadOnlyList<TranscribedNote> Transcribe(AudioSignal signal, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var session = models.Get("basic_pitch.onnx");
        var notes = session is null ? Peaks(signal.Resample(options.Value.TranscriptionSampleRate), options.Value, ct)
            : ActivationTranscriber.Run(session, signal.Resample(22050), ActivationTranscriber.BasicPitch, options.Value, ct);
        return SuppressSpurs(notes);
    }

    private static IReadOnlyList<TranscribedNote> Peaks(AudioSignal signal, AudioOptions settings, CancellationToken ct)
    {
        const int window = 2048, fft = 8192, hop = 160;
        if (signal.Samples.Length == 0) return [];
        var padded = new float[signal.Samples.Length + window + hop];
        signal.Samples.CopyTo(padded, window / 2);
        double step = (double)hop / signal.SampleRate;
        var frames = SpectralMath.Stft(new AudioSignal(padded, signal.SampleRate), window, hop, fft, ct)
            .Select(f => PeakFrame(f, signal.SampleRate, fft, window, settings)).ToArray();
        var peakSettings = new AudioOptions
        {
            FrameThreshold = settings.SilenceRms, OnsetThreshold = double.PositiveInfinity,
            MinimumNoteSeconds = settings.MinimumNoteSeconds
        };
        return ActivationTranscriber.Decode(frames, step, 0, signal.DurationSec, peakSettings, ct);
    }

    private static ActivationFrame PeakFrame(SpectralFrame frame, int rate, int fft, int window, AudioOptions settings)
    {
        double[] magnitude = frame.Bins.Select(c => c.Magnitude * 4 / window).ToArray();
        var values = new float[88];
        var bends = new float[88];
        double threshold = Math.Max(settings.SilenceRms, magnitude.Max() * 0.075);
        for (int k = 1; k < magnitude.Length - 1; k++)
        {
            if (magnitude[k] < threshold || magnitude[k] < magnitude[k - 1] || magnitude[k] <= magnitude[k + 1]) continue;
            double midi = SpectralMath.HzToMidi(SpectralMath.PeakBin(magnitude, k) * rate / fft);
            int pitch = (int)Math.Round(midi) - 21;
            if (pitch < 0 || pitch >= values.Length || magnitude[k] <= values[pitch]) continue;
            values[pitch] = (float)magnitude[k];
            bends[pitch] = (float)(midi - (pitch + 21));
        }
        return new(values, null, null, null, bends);
    }

    private static TranscribedNote[] SuppressSpurs(IReadOnlyList<TranscribedNote> notes)
    {
        var ordered = notes.OrderBy(n => n.PitchMidi).ToLookup(n => n.PitchMidi);
        var accepted = new Dictionary<int, TranscribedNote[]>();
        foreach (var pitch in ordered)
            accepted[pitch.Key] = pitch.Where(n => !Overtones.Select(offset => n.PitchMidi - offset)
                .SelectMany(p => accepted.GetValueOrDefault(p) ?? [])
                .Any(lower => IsSpur(n, lower))).ToArray();
        return accepted.Values.SelectMany(n => n).OrderBy(n => n.StartSec).ThenBy(n => n.PitchMidi).ToArray();
    }

    private static bool IsSpur(TranscribedNote note, TranscribedNote lower) =>
        note.Amplitude < 0.55 * lower.Amplitude && Math.Abs(note.StartSec - lower.StartSec) < 0.055
        && lower.EndSec >= note.EndSec - 0.04;
}
