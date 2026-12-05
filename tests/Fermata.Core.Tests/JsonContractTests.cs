using System.Text.Json;
using Fermata.Core.Models;
using Fermata.Core.Serialization;

namespace Fermata.Core.Tests;

public sealed class JsonContractTests
{
    [Fact]
    public void Masterclass_manifest_round_trips_v2_shape()
    {
        var (manifest, json) = RoundTrip<MasterclassManifest>("""
            {"MASTERCLASS":{"tenant_id":"t","user_id":"u","masterclass_id":"m"},
             "piece_name":"Prelude","metadata":{"customFlag":true},"movement":null}
            """);

        Assert.Equal("m", manifest.Masterclass.MasterclassId);
        Assert.Equal("Prelude", json.GetProperty("piece_name").GetString());
        Assert.True(json.GetProperty("metadata").GetProperty("customFlag").GetBoolean());
        Assert.False(json.TryGetProperty("movement", out _));
    }

    [Fact]
    public void Session_manifest_round_trips_enum_names_and_usage()
    {
        var (manifest, json) = RoundTrip<SessionManifest>("""
            {"session":{"tenant_id":"t","user_id":"u","session_id":"s"},"kind":"drill",
             "state":"generating_evidence","has_score":false,
             "llm_usage":[{"provider":"gemini","model":"test","input_tokens":null,
                           "tool_calls":[{"tool":"read_score","args":{"measure":4},"turn":1,"duration_sec":0.2}]}],
             "errors":[{"stage":"score_prep","error":"No score","at":"2026-01-01T00:00:00Z"}]}
            """);

        Assert.Equal(SessionKind.Drill, manifest.Kind);
        Assert.Equal(JobState.GeneratingEvidence, manifest.State);
        Assert.Equal("drill", json.GetProperty("kind").GetString());
        Assert.Equal("generating_evidence", json.GetProperty("state").GetString());
        Assert.Equal("gemini", json.GetProperty("llm_usage")[0].GetProperty("provider").GetString());
        Assert.Equal("read_score", Assert.Single(Assert.Single(manifest.LlmUsage).ToolCalls!).Name);
        Assert.Equal("No score", Assert.Single(manifest.Errors).Message);
    }

    [Fact]
    public void Verified_score_round_trips_notation_and_provenance()
    {
        var (score, json) = RoundTrip<VerifiedScore>("""
            {"key_signature":{"fifths":-2,"mode":"major"},
             "notes":[{"note_id":"m4_b2.50_Bb4","measure":4,"beat_in_bar":2.5,"names":["Bb4"],
                       "pitch_midi":[70],"ornaments":["trill-mark"],"ties":["start"],
                       "articulations":["accent"],"provenance":"vlm_corrected","omr_reading":{"name":"B4"}}]}
            """);

        Assert.Equal(-2, score.KeySignature?.Fifths);
        var note = Assert.Single(score.Notes);
        Assert.Equal("trill-mark", Assert.Single(note.Ornaments));
        Assert.Equal("start", Assert.Single(note.Ties));
        Assert.Equal("accent", Assert.Single(note.Articulations));
        Assert.Equal(2.5, json.GetProperty("notes")[0].GetProperty("beat_in_bar").GetDouble());
        Assert.Equal("B4", json.GetProperty("notes")[0].GetProperty("omr_reading").GetProperty("name").GetString());
    }

    [Fact]
    public void Intonation_round_trips_tuning_vibrato_and_method()
    {
        var (result, json) = RoundTrip<IntonationResult>("""
            {"estimated_a4_hz":441.8,"global_offset_cents":7,"summary_by_pitch_class":{"F#":{"count":1}},
             "events":[{"pitch_midi":66,"start_sec":2.25,"vibrato_width_cents":24,"method":"phase_harmonic"}]}
            """);

        Assert.Equal(441.8, json.GetProperty("estimated_a4_hz").GetDouble());
        Assert.Equal(1, result.SummaryByPitchClass["F#"].Count);
        Assert.Equal(24, Assert.Single(result.Events).VibratoWidthCents);
        Assert.Equal("phase_harmonic", json.GetProperty("events")[0].GetProperty("method").GetString());
    }

    [Fact]
    public void Teacher_output_round_trips_lesson_and_comment_references()
    {
        var (lesson, json) = RoundTrip<TeacherLessonOutput>("""
            {"summary":"Shape the phrase","lesson":{"areas_to_develop":[{"focus":"Pulse","priority":"high","exercise":"Clap"}]},
             "measure_timestamps":[{"measure":4,"start":1.75}],"progress_notes":"Steadier",
             "comments":[{"id":"g_001","category":"rhythm","summary":"Pulse","text":"Try clapping.",
                          "references":[{"measure":4,"system_index":1,"note_id":"m4_b2.50_Bb4"}]}]}
            """);

        Assert.Equal("Clap", Assert.Single(lesson.Lesson.AreasToDevelop).Exercise);
        Assert.Equal(1.75, json.GetProperty("measure_timestamps")[0].GetProperty("start").GetDouble());
        Assert.Equal("Steadier", json.GetProperty("progress_notes").GetString());
        Assert.Equal("m4_b2.50_Bb4", json.GetProperty("comments")[0].GetProperty("references")[0].GetProperty("note_id").GetString());
    }

    [Fact]
    public void Teacher_output_coerces_numeric_priority_and_comment_id_to_strings()
    {
        var (lesson, json) = RoundTrip<TeacherLessonOutput>("""
            {"summary":"Shape the phrase","lesson":{"areas_to_develop":[{"focus":"Pulse","priority":1,"exercise":"Clap"}]},
             "comments":[{"id":4,"category":"rhythm","severity":2,"summary":"Pulse","text":"Try clapping."}]}
            """);

        Assert.Equal("1", Assert.Single(lesson.Lesson.AreasToDevelop).Priority);
        var comment = Assert.Single(lesson.Comments);
        Assert.Equal("4", comment.Id);
        Assert.Equal("2", comment.Severity);
        Assert.Equal("1", json.GetProperty("lesson").GetProperty("areas_to_develop")[0].GetProperty("priority").GetString());
        Assert.Equal("4", json.GetProperty("comments")[0].GetProperty("id").GetString());
        Assert.Equal("2", json.GetProperty("comments")[0].GetProperty("severity").GetString());
    }

    [Theory]
    [InlineData("[]", "")]
    [InlineData("""["note 1", "note 2"]""", "note 1\nnote 2")]
    [InlineData("null", "")]
    [InlineData("\"text\"", "text")]
    public void Teacher_output_normalizes_progress_notes_to_a_string(string input, string expected)
    {
        var text = $$"""{"summary":"Shape the phrase","lesson":{},"progress_notes":{{input}}}""";
        var lesson = Assert.IsType<TeacherLessonOutput>(JsonSerializer.Deserialize<TeacherLessonOutput>(text, FermataJson.Options));
        var json = JsonSerializer.SerializeToElement(lesson, FermataJson.Options);

        Assert.Equal(expected, lesson.ProgressNotes);
        Assert.Equal(expected, json.GetProperty("progress_notes").GetString());
    }

    [Fact]
    public void Teacher_output_accepts_string_arrays_in_other_lesson_text_fields()
    {
        var (lesson, _) = RoundTrip<TeacherLessonOutput>("""
            {"summary":["Shape the phrase"],"enrichment_notes":["Listen to the ending"],
             "lesson":{"artistic_summary":["Build tension"],"next_take":["Aim toward the cadence"]}}
            """);

        Assert.Equal("Shape the phrase", lesson.Summary);
        Assert.Equal("Listen to the ending", lesson.EnrichmentNotes);
        Assert.Equal("Build tension", lesson.Lesson.ArtisticSummary);
        Assert.Equal("Aim toward the cadence", lesson.Lesson.NextTake);
    }

    [Fact]
    public void Score_map_preserves_scalar_single_notes_and_array_chords()
    {
        var (map, json) = RoundTrip<ScoreMap>("""
            {"notes":[{"note_id":"single","measure":1,"beat_in_bar":1,"pitch_midi":60},
                      {"note_id":"chord","measure":1,"beat_in_bar":2,"pitch_midi":[60,64,67]}]}
            """);

        Assert.Equal(60, Assert.Single(map.Notes[0].PitchMidi));
        Assert.Equal(67, map.Notes[1].PitchMidi[2]);
        Assert.Equal(JsonValueKind.Number, json.GetProperty("notes")[0].GetProperty("pitch_midi").ValueKind);
        Assert.Equal(JsonValueKind.Array, json.GetProperty("notes")[1].GetProperty("pitch_midi").ValueKind);
    }

    private static (T Value, JsonElement Json) RoundTrip<T>(string text) where T : class
    {
        var value = Assert.IsType<T>(JsonSerializer.Deserialize<T>(text, FermataJson.Options));
        var json = JsonSerializer.SerializeToElement(value, FermataJson.Options);
        return (Assert.IsType<T>(json.Deserialize<T>(FermataJson.Options)), json);
    }
}
