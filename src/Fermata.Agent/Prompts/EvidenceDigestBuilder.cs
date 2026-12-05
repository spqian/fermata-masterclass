using System.Globalization;
using System.Text;
using Fermata.Core.Models;

namespace Fermata.Agent.Prompts;

public sealed class EvidenceDigestBuilder
{
    public string Build(IntonationResult? intonation, RhythmResult? rhythm, VoicingResult? voicing,
        VerifiedScore? score, ScoreMap? map = null)
    {
        var result = new StringBuilder("## Evidence digest (leads to investigate; not teaching comments)\n");
        AddIntonation(result, intonation);
        AddRhythm(result, rhythm);
        AddVoicing(result, voicing);
        AddInventory(result, score, map);
        return result.ToString();
    }

    private static void AddIntonation(StringBuilder result, IntonationResult? data)
    {
        if (data is null)
            return;
        result.AppendLine(FormattableString.Invariant(
            $"### Pitch: estimated A4 {data.EstimatedA4Hz:0.0} Hz; global offset {data.GlobalOffsetCents:+0.0;-0.0;0.0} cents"));
        result.AppendLine("Prefer the vibrato-centered estimate; temperament comparisons are alternatives, not universal targets.");
        foreach (var note in data.Events.Where(note => Math.Abs(Center(note)) >= 15)
            .OrderByDescending(note => Math.Abs(Center(note))).Take(8))
            result.AppendLine(FormattableString.Invariant(
                $"- m.{note.Measure} at {note.StartSec:0.00}s, MIDI {note.PitchMidi} ({note.NoteId}): center/12-TET {Center(note):+0.0;-0.0} cents; 12-TET {Format(note.CentsVs12Tet)}, just {Format(note.CentsVsJust)}, Pythagorean {Format(note.CentsVsPythagorean)}; best {note.BestTemperament ?? "unknown"}; method {note.Method}."));
    }

    private static double Center(IntonationEvent note) => note.VibratoCenterCents ?? note.CentsVs12Tet ?? 0;
    private static string Format(double? value) => value?.ToString("0.0", CultureInfo.InvariantCulture) ?? "unavailable";

    private static void AddRhythm(StringBuilder result, RhythmResult? data)
    {
        if (data is null)
            return;
        result.AppendLine($"### Rhythm: median {Format(data.MedianTempoBpm)} BPM");
        foreach (var bar in data.PerBar.Where(bar => bar.Hesitation || Math.Abs(bar.RubatoPercent ?? 0) >= 10 ||
            bar.OffPulseOffsetsMs.Any(offset => Math.Abs(offset) >= 60)).Take(8))
            result.AppendLine($"- m.{bar.Measure}: {Format(bar.TempoBpm)} BPM; rubato {Format(bar.RubatoPercent)}%; hesitation {bar.Hesitation}; offsets (ms): {string.Join(", ", bar.OffPulseOffsetsMs.Take(6).Select(value => Format(value)))}.");
    }

    private static void AddVoicing(StringBuilder result, VoicingResult? data)
    {
        if (data is null)
            return;
        result.AppendLine("### Voicing: selected chords with weak projection, spread or pedal residue");
        foreach (var chord in data.Chords.Where(chord => chord.TopVoiceProjectionDb < 0 ||
            chord.AttackSpreadMs >= 45 || chord.PedalResidueDb >= -20).Take(8))
            result.AppendLine(FormattableString.Invariant(
                $"- m.{chord.Measure} at {chord.StartSec:0.00}s: top voice {Format(chord.TopVoiceProjectionDb)} dB, spread {Format(chord.AttackSpreadMs)} ms, pedal residue {Format(chord.PedalResidueDb)} dB."));
    }

    private static void AddInventory(StringBuilder result, VerifiedScore? score, ScoreMap? map)
    {
        result.AppendLine("### Candidate score inventory (verify with read_score)");
        if (score is null)
            result.AppendLine("- No verified inventory available.");
        var played = map?.PlayedMeasures.ToHashSet() ?? [];
        var bars = (score?.Notes ?? []).Where(note => played.Count == 0 || played.Contains(note.Measure))
            .OrderBy(note => note.Measure).ThenBy(note => note.BeatInBar).GroupBy(note => note.Measure).ToArray();
        foreach (var bar in bars.Take(16))
            result.AppendLine($"- m.{bar.Key}: {string.Join("; ", bar.Take(5).Select(Note))}{(bar.Skip(5).Any() ? "; …" : "")}");
        if (bars.Length > 16)
            result.AppendLine("- Additional bars omitted; use inspect_bar and read_score.");
    }

    private static string Note(VerifiedNote note) => FormattableString.Invariant(
        $"b{note.BeatInBar:0.##} {string.Join("+", note.Names.Count == 0 ? note.PitchMidi.Select(pitch => pitch.ToString(CultureInfo.InvariantCulture)) : note.Names)} {string.Join("/", note.Ornaments)} [{note.Provenance}; confidence {Format(note.Confidence)}; {note.NoteId}]");
}
