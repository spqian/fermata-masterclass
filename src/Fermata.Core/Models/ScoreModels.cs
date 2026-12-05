using System.Text.Json;
using System.Text.Json.Serialization;
using Fermata.Core.Serialization;

namespace Fermata.Core.Models;

public sealed record BoundingBox(double X, double Y, double W, double H);

public sealed record ScoreBar
{
    public required int Measure { get; init; }
    public int? Page { get; init; }
    public int? System { get; init; }
    public int? SystemOnPage { get; init; }
    public int? MidiMeasure { get; init; }
    public string? Image { get; init; }
    public int? SystemIndex { get; init; }
    public double? XFracStart { get; init; }
    public double? XFracEnd { get; init; }
    public BoundingBox? Bbox { get; init; }
    public BoundingBox? SystemBbox { get; init; }
    public IReadOnlyList<double>? HighlightXFrac { get; init; }
    public double? StartSec { get; init; }
    public double? EndSec { get; init; }
}

public sealed record ScorePrepBar(int BarNumber, double XFracStart, double XFracEnd);

public sealed record ScoreSystem
{
    public int? Page { get; init; }
    public int? SystemIndex { get; init; }
    public int? System { get; init; }
    public int? SystemOnPage { get; init; }
    public string? Image { get; init; }
    public required int FirstMeasure { get; init; }
    public required int LastMeasure { get; init; }
    public BoundingBox? Bbox { get; init; }
    public IReadOnlyList<ScorePrepBar> Bars { get; init; } = [];
}

public sealed record ScorePage
{
    public required int Page { get; init; }
    public string? Kind { get; init; }
    public int? MovementId { get; init; }
    public int? FirstMeasure { get; init; }
    public int? LastMeasure { get; init; }
    public IReadOnlyList<ScoreSystem> Systems { get; init; } = [];
}

public sealed record ScorePrepResult
{
    public int SchemaVersion { get; init; } = 1;
    public int? FirstMusicPage { get; init; }
    public int PageCount { get; init; }
    public string? Instrument { get; init; }
    public string? MusicXmlKey { get; init; }
    public IReadOnlyList<ScorePage> Pages { get; init; } = [];
    public IReadOnlyList<string> PageKeys { get; init; } = [];
    public IReadOnlyList<JsonElement> Movements { get; init; } = [];
    public LlmUsageRecord? Usage { get; init; }
}

public sealed record ScoreKeySignature(int Fifths, string? Mode = null);

public sealed record VerifiedNote
{
    public required string NoteId { get; init; }
    public required int Measure { get; init; }
    public required double BeatInBar { get; init; }
    public required IReadOnlyList<int> PitchMidi { get; init; }
    public IReadOnlyList<string> Names { get; init; } = [];
    public double? DurationBeats { get; init; }
    public int? StaffIndex { get; init; }
    public string? Voice { get; init; }
    public IReadOnlyList<string> Ornaments { get; init; } = [];
    public IReadOnlyList<string> Ties { get; init; } = [];
    public IReadOnlyList<string> Articulations { get; init; } = [];
    public ScoreKeySignature? KeySignature { get; init; }
    public string Provenance { get; init; } = "audiveris";
    public double? ImgX { get; init; }
    public double? ImgY { get; init; }
    public double? Confidence { get; init; }
    public JsonElement? OmrReading { get; init; }
}

public sealed record VerifiedScore
{
    public int SchemaVersion { get; init; } = 1;
    public string? MasterclassId { get; init; }
    public ScoreKeySignature? KeySignature { get; init; }
    public required IReadOnlyList<VerifiedNote> Notes { get; init; }
    public IReadOnlyList<LlmUsageRecord> LlmUsage { get; init; } = [];
}

public sealed record ScoreMapNote
{
    public required string NoteId { get; init; }
    public required int Measure { get; init; }
    public required double BeatInBar { get; init; }
    [JsonConverter(typeof(ScoreMapPitchConverter))]
    public IReadOnlyList<int> PitchMidi { get; init; } = [];
    public IReadOnlyList<string> Names { get; init; } = [];
    public int? System { get; init; }
    public int? MidiMeasure { get; init; }
    public int? Page { get; init; }
    public int? SystemIndex { get; init; }
    public double? StartSec { get; init; }
    public double? EndSec { get; init; }
    public double? PerfTime { get; init; }
    public double? ScoreTime { get; init; }
    public double? XFrac { get; init; }
    public double? XFracEnd { get; init; }
}

public sealed record ScoreMap
{
    public int SchemaVersion { get; init; } = 1;
    public string? MasterclassId { get; init; }
    public int? FirstMeasure { get; init; }
    public int? LastMeasure { get; init; }
    public int? TotalMeasures { get; init; }
    public string? AlignmentSource { get; init; }
    public IReadOnlyList<int> PlayedMeasures { get; init; } = [];
    public IReadOnlyList<ScoreSystem> Systems { get; init; } = [];
    public IReadOnlyList<ScoreBar> Bars { get; init; } = [];
    public IReadOnlyList<ScoreMapNote> Notes { get; init; } = [];
    [JsonPropertyName("_meta")]
    public IReadOnlyDictionary<string, JsonElement>? Metadata { get; init; }
}
