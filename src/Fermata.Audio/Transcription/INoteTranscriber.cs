using Fermata.Audio.Dsp;
using Fermata.Core.Models;

namespace Fermata.Audio.Transcription;

public interface INoteTranscriber
{
    IReadOnlyList<TranscribedNote> Transcribe(AudioSignal signal, CancellationToken ct = default);
}
