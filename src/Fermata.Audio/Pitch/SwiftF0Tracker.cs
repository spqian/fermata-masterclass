using Fermata.Audio.Dsp;
using Fermata.Audio.Onnx;
using Microsoft.Extensions.Options;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Fermata.Audio.Pitch;

public sealed class SwiftF0Tracker(OnnxModelRegistry models, YinF0Tracker fallback, IOptions<AudioOptions> options) : IF0Tracker
{
    public IReadOnlyList<F0Frame> Track(AudioSignal signal, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var session = models.Get("swiftf0.onnx");
        if (session is null) return fallback.Track(signal, ct);
        var audio = signal.Resample(16000);
        if (audio.Samples.Length < 512) return fallback.Track(signal, ct);
        NamedOnnxValue[] inputs =
        [
            NamedOnnxValue.CreateFromTensor("audio", new DenseTensor<float>(audio.Samples, [1, audio.Samples.Length])),
            NamedOnnxValue.CreateFromTensor("fmin", new DenseTensor<float>(new[] { 46.875f }, [])),
            NamedOnnxValue.CreateFromTensor("fmax", new DenseTensor<float>(new[] { 2093.75f }, []))
        ];
        using var results = OnnxInference.Run(session, inputs, ct);
        ct.ThrowIfCancellationRequested();
        var pitch = results.First(x => x.Name == "pitch");
        var hz = session.OutputMetadata["pitch"].ElementType == typeof(double)
            ? pitch.AsEnumerable<double>().ToArray() : pitch.AsEnumerable<float>().Select(f => (double)f).ToArray();
        var confidence = results.First(x => x.Name == "confidence").AsEnumerable<float>().ToArray();
        return hz.Zip(confidence, (f, c) => (f, c)).Select((frame, i) =>
            new F0Frame(i * 0.016, frame.f, frame.c, frame.f > 0 && frame.c >= options.Value.VoicingThreshold)).ToArray();
    }
}
