namespace Fermata.Audio.Transcription;

public sealed class TranscriberSelector(BasicPitchTranscriber basicPitch, PianoTranscriber piano)
{
    private readonly IReadOnlyDictionary<bool, INoteTranscriber> strategies =
        new Dictionary<bool, INoteTranscriber> { [false] = basicPitch, [true] = piano };

    public INoteTranscriber Select(string instrumentProfile) => strategies[InstrumentProfiles.IsKeyboard(instrumentProfile)];
}
