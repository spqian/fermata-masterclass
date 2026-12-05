using Fermata.Audio.Dsp;
using Fermata.Audio.Onnx;
using Fermata.Core.Models;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Fermata.Audio.Transcription;

internal sealed record ActivationFrame(float[] Frame, float[]? Onset, float[]? Offset, float[]? Velocity, float[]? Bends);
internal sealed record ModelLayout(int Samples, int Hop, int Crop, string[] Note, string[] Onset,
    string[] Offset, string[] Velocity, string[] Contour);

internal static class ActivationTranscriber
{
    public static readonly ModelLayout BasicPitch = new(43844, 256, 15, ["StatefulPartitionedCall:1", "note"],
        ["StatefulPartitionedCall:2", "onset"], [], [], ["StatefulPartitionedCall:0", "contour"]);
    public static readonly ModelLayout Piano = new(160000, 160, 250, ["frame_output", "frame"],
        ["reg_onset_output", "onset"], ["reg_offset_output", "offset"], ["velocity_output", "velocity"], []);

    public static IReadOnlyList<TranscribedNote> Run(InferenceSession session, AudioSignal signal, ModelLayout layout,
        AudioOptions settings, CancellationToken ct)
    {
        var frames = new List<ActivationFrame>();
        int maxFrames = (signal.Samples.Length + layout.Hop - 1) / layout.Hop;
        var input = session.InputMetadata.Single();
        int sampleAxis = input.Value.Dimensions.Length == 3 && input.Value.Dimensions[^1] == 1
            ? 1 : input.Value.Dimensions.Length - 1;
        int size = input.Value.Dimensions[sampleAxis] > 0 ? input.Value.Dimensions[sampleAxis] : layout.Samples;
        int[] shape = input.Value.Dimensions.Select((d, i) => i == sampleAxis ? size : Math.Max(1, d)).ToArray();
        int crop = Math.Min(layout.Crop, size / layout.Hop / 4);
        while (frames.Count < maxFrames)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = new float[size];
            int start = (frames.Count - crop) * layout.Hop;
            int left = Math.Max(0, start);
            Array.Copy(signal.Samples, left, chunk, left - start, Math.Min(size + start, signal.Samples.Length) - left);
            var tensor = NamedOnnxValue.CreateFromTensor(input.Key, new DenseTensor<float>(chunk, shape));
            using var output = OnnxInference.Run(session, [tensor], ct);
            int before = frames.Count;
            frames.AddRange(ReadFrames(output, layout, crop).Take(maxFrames - before));
            if (frames.Count == before) throw new InvalidDataException("ONNX output is shorter than its overlap.");
        }
        return Decode(frames, (double)layout.Hop / signal.SampleRate, 0, signal.DurationSec, settings, ct);
    }

    private static IEnumerable<ActivationFrame> ReadFrames(IDisposableReadOnlyCollection<DisposableNamedOnnxValue> result,
        ModelLayout layout, int crop)
    {
        var note = Find(result, layout.Note) ?? throw new InvalidDataException("ONNX note activation output is missing.");
        var onset = Find(result, layout.Onset);
        var offset = Find(result, layout.Offset);
        var velocity = Find(result, layout.Velocity);
        var contour = Find(result, layout.Contour);
        int length = checked((int)(note.Length / note.Dimensions[^1]));
        for (int i = crop; i < length - crop; i++)
            yield return new(Row(note, i)!, Row(onset, i), Row(offset, i), Row(velocity, i), Bends(Row(contour, i)));
    }

    private static Tensor<float>? Find(IEnumerable<DisposableNamedOnnxValue> result, string[] aliases) =>
        result.FirstOrDefault(t => aliases.Contains(t.Name, StringComparer.OrdinalIgnoreCase))?.AsTensor<float>();

    private static float[]? Row(Tensor<float>? matrix, int frame) => matrix?.Rank switch
    {
        2 => Enumerable.Range(0, matrix.Dimensions[^1]).Select(i => matrix[frame, i]).ToArray(),
        3 => Enumerable.Range(0, matrix.Dimensions[^1]).Select(i => matrix[0, frame, i]).ToArray(),
        null => null,
        _ => throw new InvalidDataException("Expected ONNX activations with axes [batch, frames, pitches].")
    };

    // Keep an independent contour for each active pitch, including overlapping bends (multiple_pitch_bends).
    private static float[]? Bends(float[]? contour) => contour is null ? null : Enumerable.Range(0, 88).Select(p =>
    {
        int center = p * 3;
        int peak = Enumerable.Range(Math.Max(0, center - 2), Math.Min(contour.Length - 1, center + 2) - Math.Max(0, center - 2) + 1)
            .MaxBy(i => contour[i] * Math.Exp(-Math.Pow((i - center) / 2d, 2)));
        return (peak - center) / 3f;
    }).ToArray();

    public static TranscribedNote[] Decode(IReadOnlyList<ActivationFrame> frames, double dt, double origin,
        double duration, AudioOptions settings, CancellationToken ct) =>
        Enumerable.Range(0, 88).SelectMany(pitch => DecodePitch(frames, pitch, dt, origin, duration, settings, ct))
            .OrderBy(n => n.StartSec).ThenBy(n => n.PitchMidi).ToArray();

    private static IEnumerable<TranscribedNote> DecodePitch(IReadOnlyList<ActivationFrame> frames, int pitch, double dt,
        double origin, double duration, AudioOptions settings, CancellationToken ct)
    {
        int start = -1;
        var strength = new List<double>();
        var bends = new List<double>();
        for (int i = 0; i <= frames.Count; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            var frame = i < frames.Count ? frames[i] : null;
            bool onset = IsPeak(frames, i, pitch, f => f.Onset, settings.OnsetThreshold);
            bool offset = IsPeak(frames, i, pitch, f => f.Offset, settings.OnsetThreshold);
            bool active = frame?.Frame[pitch] >= settings.FrameThreshold || onset;
            TranscribedNote? completed = null;
            if (start >= 0 && (!active || offset || onset && (i - start) * dt >= settings.MinimumNoteSeconds))
            {
                completed = Finish(pitch, origin + (start - 0.5) * dt, origin + (i - 0.5) * dt, duration,
                    settings.MinimumNoteSeconds, strength, bends);
                start = -1;
                strength.Clear();
                bends.Clear();
            }
            if (completed is not null) yield return completed;
            if (!active || offset && !onset || frame is null) continue;
            if (start < 0) start = i;
            strength.Add(frame.Velocity?[pitch] ?? frame.Frame[pitch]);
            if (frame.Bends is not null) bends.Add(frame.Bends[pitch]);
        }
    }

    private static TranscribedNote? Finish(int pitch, double start, double end, double duration, double minimum,
        List<double> strength, List<double> bends)
    {
        double from = Math.Max(0, start);
        double to = Math.Min(duration, end);
        return to - from < minimum ? null : new() { PitchMidi = pitch + 21, StartSec = from, EndSec = to,
            Amplitude = strength.Average(), PitchBends = bends.ToArray() };
    }

    private static bool IsPeak(IReadOnlyList<ActivationFrame> frames, int i, int pitch,
        Func<ActivationFrame, float[]?> values, double threshold)
    {
        if (i == frames.Count || values(frames[i]) is not { } signal || signal[pitch] < threshold) return false;
        float left = i == 0 ? 0 : values(frames[i - 1])?[pitch] ?? 0;
        float right = i + 1 == frames.Count ? 0 : values(frames[i + 1])?[pitch] ?? 0;
        return signal[pitch] > left && signal[pitch] >= right;
    }
}
