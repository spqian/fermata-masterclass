using System.Text.Json;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Microsoft.Extensions.Options;

namespace Fermata.Score;

public sealed class GeminiVisionScoreReader(IObjectStorage storage, IGeminiClient gemini, IOptions<ScoreOptions> options)
{
    private static readonly JsonElement Schema = JsonSerializer.Deserialize<JsonElement>("""
        {"type":"OBJECT","required":["is_music_page","key_fifths","beats_per_bar","systems"],"properties":{
          "is_music_page":{"type":"BOOLEAN"},
          "key_fifths":{"type":"INTEGER","minimum":-7,"maximum":7},
          "beats_per_bar":{"type":"NUMBER"},
          "systems":{"type":"ARRAY","items":{"type":"OBJECT","required":["bbox","bars"],"properties":{
            "bbox":{"type":"OBJECT","required":["x","y","w","h"],"properties":{
              "x":{"type":"NUMBER"},"y":{"type":"NUMBER"},"w":{"type":"NUMBER"},"h":{"type":"NUMBER"}
            }},
            "bars":{"type":"ARRAY","items":{"type":"OBJECT","required":["x_start","x_end","notes"],"properties":{
              "x_start":{"type":"NUMBER"},"x_end":{"type":"NUMBER"},
              "notes":{"type":"ARRAY","items":{"type":"OBJECT","required":["beat","pitch_midi","duration_beats"],"properties":{
                "beat":{"type":"NUMBER"},"pitch_midi":{"type":"ARRAY","items":{"type":"INTEGER","minimum":21,"maximum":108}},
                "duration_beats":{"type":"NUMBER"}
              }}}
            }}}
          }}}
        }}
        """);

    public async Task<(ScorePrepResult Prep, VerifiedScore Score)> ReadAsync(MasterclassManifest mc, ScorePrepResult prep,
        string apiKey, CancellationToken ct)
    {
        using var limit = new SemaphoreSlim(3);
        var readings = await Task.WhenAll(prep.PageKeys.Select(key => ReadPageAsync(key, apiKey, limit, ct)));

        var notes = new List<VerifiedNote>();
        var measure = 1;
        var layouts = new List<IReadOnlyList<ScoreSystem>>();
        ScoreKeySignature? keySignature = null;
        foreach (var (reply, _) in readings)
        {
            var systems = new List<ScoreSystem>();
            layouts.Add(systems);
            if (reply is not { IsMusicPage: true, Systems: { } candidates })
                continue;

            var pageKey = new ScoreKeySignature(Math.Clamp(reply.KeyFifths, -7, 7));
            foreach (var candidate in candidates)
            {
                if (candidate is not { Bars: { Length: > 0 } bars } || Normalize(candidate.Bbox) is not { } box)
                    continue;

                systems.Add(BuildSystem(layouts.Count, systems.Count + 1, measure, box, bars));
                keySignature ??= pageKey;
                foreach (var bar in bars)
                    notes.AddRange(ReadNotes(bar, measure++, pageKey));
            }
        }

        if (measure > 1)
        {
            var pages = ScoreLayout.FromVisual(layouts);
            prep = prep with { Pages = pages, PageCount = pages.Count, FirstMusicPage = pages.First(p => p.Systems.Count > 0).Page };
        }

        var score = new VerifiedScore
        {
            MasterclassId = mc.Masterclass.MasterclassId, KeySignature = keySignature, Notes = notes,
            LlmUsage = readings.Select(r => r.Usage).OfType<LlmUsageRecord>()
                .Select(u => u with { Stage = PipelineStageName.ScoreVerifier }).ToArray()
        };
        await storage.WriteJsonAsync(ScoreArtifacts.Key(mc, ScoreArtifacts.Prep), prep, ct);
        await storage.WriteJsonAsync(ScoreArtifacts.Key(mc, ScoreArtifacts.Verified), score, ct);
        return (prep, score);
    }

    private async Task<(VisionPageReply Value, LlmUsageRecord? Usage)> ReadPageAsync(string key, string apiKey,
        SemaphoreSlim limit, CancellationToken ct)
    {
        await limit.WaitAsync(ct);
        try
        {
            var png = await storage.ReadBytesAsync(key, ct);
            return await gemini.GenerateJsonAsync<VisionPageReply>(new GeminiRequest
            {
                Model = options.Value.VerifierModel, ResponseSchema = Schema, Temperature = 0,
                SystemInstruction = """
                    Transcribe this single printed score page. For a title or text-only page, set is_music_page
                    to false, key_fifths and beats_per_bar to 0, and systems to [].
                    Otherwise report the opening key signature as signed fifths (-7 to 7, e.g. -2 for Bb major
                    or G minor) and the opening bar length in quarter-note beats. Read systems top to bottom,
                    and bars left to right, including any partial bars. Each system bbox encloses all its staves.
                    Normalize x, y, w, h, x_start and x_end to 0..1 relative to the full page width or height,
                    with the origin at top left. Use the actual left and right bar boundaries.
                    Within each bar report notes in onset order: beat is 1-based (1 at the bar start), and
                    duration_beats uses the same quarter-note units. Apply the printed clef, key signature and
                    local accidentals when reading MIDI pitches 21..108. Use multiple MIDI integers for a chord
                    at the same beat. Count rests when locating beats but do not output them as notes.
                    """,
                Turns = [new GeminiTurn("user", [new GeminiPart { InlineData = new GeminiInlineData("image/png", png) }])]
            }, apiKey, ct);
        }
        finally { limit.Release(); }
    }

    private static BoundingBox? Normalize(VisionBox? box)
    {
        if (box is not { X: { } x, Y: { } y, W: { } w, H: { } h } ||
            !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(w) || !double.IsFinite(h))
            return null;

        var left = Fraction(x);
        var top = Fraction(y);
        var right = Fraction(x + w);
        var bottom = Fraction(y + h);
        return right > left && bottom > top ? new BoundingBox(left, top, right - left, bottom - top) : null;
    }

    private static ScoreSystem BuildSystem(int page, int index, int measure, BoundingBox box, VisionBar?[] bars)
    {
        var boundaries = bars.Select(bar => (Start: Fraction(bar?.XStart ?? double.NaN),
            End: Fraction(bar?.XEnd ?? double.NaN))).ToArray();
        if (boundaries.Any(b => !(b.End > b.Start)))
            boundaries = bars.Select((_, i) => (box.X + box.W * i / bars.Length,
                box.X + box.W * (i + 1) / bars.Length)).ToArray();

        return new ScoreSystem
        {
            Page = page, SystemIndex = index, SystemOnPage = index,
            FirstMeasure = measure, LastMeasure = measure + bars.Length - 1, Bbox = box,
            Bars = boundaries.Select((b, i) => new ScorePrepBar(measure + i, b.Start, b.End)).ToArray()
        };
    }

    private static IEnumerable<VerifiedNote> ReadNotes(VisionBar? bar, int measure, ScoreKeySignature key)
    {
        var index = 0;
        foreach (var note in bar?.Notes ?? [])
        {
            if (note?.Beat is not { } beat || !double.IsFinite(beat) || beat < 1)
                continue;
            var pitches = (note.PitchMidi ?? []).Where(p => p is >= 21 and <= 108).Distinct().ToArray();
            if (pitches.Length == 0)
                continue;

            yield return new VerifiedNote
            {
                NoteId = FormattableString.Invariant($"v-m{measure}-n{++index}"),
                Measure = measure, BeatInBar = beat, PitchMidi = pitches,
                Names = pitches.Select(p => ScorePitchNames.FromMidi(p, key)).ToArray(),
                DurationBeats = note.DurationBeats is > 0 and < double.PositiveInfinity ? note.DurationBeats : null,
                KeySignature = key, Provenance = "gemini_vision", Confidence = .85
            };
        }
    }

    private static double Fraction(double value) => Math.Clamp(value, 0, 1);

    private sealed record VisionPageReply(bool IsMusicPage, int KeyFifths, double BeatsPerBar, VisionSystem?[]? Systems);
    private sealed record VisionSystem(VisionBox? Bbox, VisionBar?[]? Bars);
    private sealed record VisionBox(double? X, double? Y, double? W, double? H);
    private sealed record VisionBar(double? XStart, double? XEnd, VisionNote?[]? Notes);
    private sealed record VisionNote(double? Beat, int[]? PitchMidi, double? DurationBeats);
}
