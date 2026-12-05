using Fermata.Audio.Dsp;
using Fermata.Audio.Transcription;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Microsoft.Extensions.Options;

namespace Fermata.Audio.Alignment;

public sealed class AudioTruthService(TranscriberSelector selector, ScoreAligner aligner, IOptions<AudioOptions> options) : IAudioTruthService
{
    public async Task<(IReadOnlyList<TranscribedNote> Notes, AlignmentResult Alignment)> TranscribeAndAlignAsync(
        string wav16kPath, VerifiedScore score, string instrumentProfile, CancellationToken ct) =>
        TranscribeAndAlign(await WavReader.ReadAsync(wav16kPath, ct).ConfigureAwait(false), score, instrumentProfile, ct);

    public (IReadOnlyList<TranscribedNote> Notes, AlignmentResult Alignment) TranscribeAndAlign(
        AudioSignal signal, VerifiedScore score, string instrumentProfile, CancellationToken ct = default)
    {
        var notes = selector.Select(instrumentProfile).Transcribe(signal.TrimTrailingSilence(options.Value.SilenceRms, ct), ct);
        return (notes, aligner.Align(notes, score, ct));
    }
}
