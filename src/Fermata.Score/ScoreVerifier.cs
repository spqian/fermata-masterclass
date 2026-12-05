using System.Globalization;
using System.Text.Json;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Serialization;
using Microsoft.Extensions.Options;

namespace Fermata.Score;

public sealed class ScoreVerifier(IObjectStorage storage, IScoreCropper cropper, IGeminiClient gemini,
    IOptions<ScoreOptions> options, GeminiVisionScoreReader visionReader) : IScoreVerifier
{
    private static readonly JsonElement Schema = JsonSerializer.Deserialize<JsonElement>("""
        {"type":"OBJECT","required":["notes"],"properties":{"notes":{"type":"ARRAY","items":{
          "type":"OBJECT","required":["note_id","confidence"],"properties":{
            "note_id":{"type":"STRING"},"confidence":{"type":"NUMBER"},
            "names":{"type":"ARRAY","items":{"type":"STRING"}},
            "pitch_midi":{"type":"ARRAY","items":{"type":"INTEGER"}},
            "ornaments":{"type":"ARRAY","items":{"type":"STRING"}}
          }}}}}
        """);

    public async Task<VerifiedScore> VerifyScoreAsync(MasterclassManifest mc, ScorePrepResult prep, string apiKey,
        CancellationToken ct)
    {
        var key = ScoreArtifacts.Key(mc, ScoreArtifacts.Verified);
        var score = await storage.ReadJsonAsync<VerifiedScore>(key, ct)
            ?? throw new InvalidDataException("Initial verified score is missing.");
        if (score.Notes.Count == 0 && prep.PageKeys.Count > 0)
            return (await visionReader.ReadAsync(mc, prep, apiKey, ct)).Score;

        var notes = score.Notes.ToArray();
        var byMeasure = notes.Select((note, i) => (note.Measure, Index: i)).ToLookup(n => n.Measure, n => n.Index);
        var usage = score.LlmUsage.ToList();
        foreach (var (page, system) in prep.Pages.SelectMany(p => p.Systems.Select(s => (p.Page, s))))
        {
            var indices = ScoreCropper.BarsFor(system).SelectMany(b => byMeasure[b.BarNumber])
                .Where(i => notes[i].Provenance == "audiveris").Distinct().ToArray();
            if (indices.Length == 0)
                continue;
            var record = await VerifySystemAsync(mc, prep, apiKey, page, system, notes, indices, ct);
            if (record is not null)
                usage.Add(record with { Stage = PipelineStageName.ScoreVerifier });
        }
        var result = score with { Notes = notes, LlmUsage = usage };
        await storage.WriteJsonAsync(key, result, ct);
        return result;
    }

    private async Task<LlmUsageRecord?> VerifySystemAsync(MasterclassManifest mc, ScorePrepResult prep, string apiKey,
        int page, ScoreSystem system, VerifiedNote[] notes, int[] indices, CancellationToken ct)
    {
        var index = system.SystemIndex ?? system.SystemOnPage;
        var image = await cropper.CropMeasureOrSystemAsync(mc, prep, null, page, index, ct);
        var candidates = indices.Select(i => notes[i]).ToArray();
        var (reply, usage) = await gemini.GenerateJsonAsync<VerificationReply>(Request(image, candidates), apiKey, ct);
        var corrections = (reply?.Notes ?? []).Where(n => !string.IsNullOrEmpty(n.NoteId))
            .GroupBy(n => n.NoteId!).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
        var unique = candidates.GroupBy(n => n.NoteId).Where(g => g.Count() == 1).Select(g => g.Key).ToHashSet();
        foreach (var i in indices)
            if (unique.Contains(notes[i].NoteId) && corrections.TryGetValue(notes[i].NoteId, out var correction))
                notes[i] = Merge(notes[i], correction);
        return usage;
    }

    private GeminiRequest Request(byte[] png, VerifiedNote[] notes) => new()
    {
        Model = options.Value.VerifierModel, ResponseSchema = Schema, Temperature = 0,
        SystemInstruction = """
            Verify the supplied MusicXML note candidates against this printed score system, including key-signature
            and in-measure accidentals. Preserve note_id exactly; never add or delete notes. Omit unreadable
            candidates. Return one entry per confidently read candidate, with confidence from 0 to 1.
            Omit unchanged properties. For pitch corrections include the complete matching names (e.g. Eb5)
            and MIDI arrays in the same order. For ornament corrections include the complete ornament list
            (trill, mordent, inverted-mordent, turn, grace), using [] when none are printed.
            """,
        Turns = [new GeminiTurn("user",
            [new GeminiPart { InlineData = new GeminiInlineData("image/png", png) },
             new GeminiPart { Text = JsonSerializer.Serialize(notes, FermataJson.Options) }])]
    };

    private static VerifiedNote Merge(VerifiedNote note, NoteCorrection correction)
    {
        if (correction.Confidence is not { } confidence || !double.IsFinite(confidence) || confidence is <= 0 or > 1)
            return note;
        var pitches = correction.PitchMidi ?? (correction.Names is { } text ? text.Select(ParseMidi).ToArray() : note.PitchMidi);
        if (pitches.Count != note.PitchMidi.Count || pitches.Any(p => p is < 0 or > 127))
            return note;
        var names = correction.Names ?? (correction.PitchMidi is not null
            ? pitches.Select(p => SpellPitch(p, note)).ToArray() : note.Names);
        if (correction.Names is not null && !names.Select(ParseMidi).SequenceEqual(pitches))
            return note;
        IReadOnlyList<string> ornaments = correction.Ornaments ?? note.Ornaments;
        var changed = !pitches.SequenceEqual(note.PitchMidi) || !names.SequenceEqual(note.Names) ||
            !ornaments.ToHashSet(StringComparer.Ordinal).SetEquals(note.Ornaments);
        return note with
        {
            Names = names, PitchMidi = pitches, Ornaments = ornaments, Confidence = confidence,
            Provenance = changed ? "vlm_corrected" : "vlm_verified",
            OmrReading = note.OmrReading ?? (changed ? JsonSerializer.SerializeToElement(note.PitchMidi) : null)
        };
    }

    private static string SpellPitch(int midi, VerifiedNote note)
    {
        var alreadySpelled = note.Names.FirstOrDefault(name => ParseMidi(name) == midi);
        return alreadySpelled ?? ScorePitchNames.FromMidi(midi, note.KeySignature);
    }

    private static int ParseMidi(string? pitch)
    {
        if (string.IsNullOrEmpty(pitch) || pitch[0] is < 'A' or > 'G')
            return -1;
        int[] steps = [9, 11, 0, 2, 4, 5, 7];
        var i = 1;
        var alter = 0;
        while (i < pitch.Length && pitch[i] is '#' or 'b' or '♯' or '♭')
            alter += pitch[i++] is '#' or '♯' ? 1 : -1;
        return int.TryParse(pitch.AsSpan(i), NumberStyles.Integer, CultureInfo.InvariantCulture, out var octave)
            && octave is >= -2 and <= 10 ? (octave + 1) * 12 + steps[pitch[0] - 'A'] + alter : -1;
    }

    private sealed record VerificationReply(NoteCorrection[]? Notes);
    private sealed record NoteCorrection(string? NoteId, double? Confidence, int[]? PitchMidi, string[]? Names,
        string[]? Ornaments);
}
