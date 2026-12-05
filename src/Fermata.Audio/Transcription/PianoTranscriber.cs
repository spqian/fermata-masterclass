using Fermata.Audio.Dsp;
using Fermata.Audio.Onnx;
using Fermata.Core.Models;
using Microsoft.Extensions.Options;

namespace Fermata.Audio.Transcription;

public sealed class PianoTranscriber(OnnxModelRegistry models, BasicPitchTranscriber fallback, IOptions<AudioOptions> options) : INoteTranscriber
{
    public IReadOnlyList<TranscribedNote> Transcribe(AudioSignal signal, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var session = models.Get("pti.onnx");
        return session is null ? fallback.Transcribe(signal, ct)
            : ActivationTranscriber.Run(session, signal.Resample(16000), ActivationTranscriber.Piano, options.Value, ct);
    }
}
