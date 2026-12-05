using Fermata.Core.Models;

namespace Fermata.Score;

internal static class ScorePitchNames
{
    private static readonly string[] Sharp = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];
    private static readonly string[] Flat = ["C", "Db", "D", "Eb", "E", "F", "Gb", "G", "Ab", "A", "Bb", "B"];

    public static string FromMidi(int midi, ScoreKeySignature? key) =>
        FormattableString.Invariant($"{(key is { Fifths: > 0 } ? Sharp : Flat)[midi % 12]}{midi / 12 - 1}");
}
