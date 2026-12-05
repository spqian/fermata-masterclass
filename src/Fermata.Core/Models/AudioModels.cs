namespace Fermata.Core.Models;

public sealed record TranscribedNote
{
    public required int PitchMidi { get; init; }
    public required double StartSec { get; init; }
    public required double EndSec { get; init; }
    public double Amplitude { get; init; }
    public IReadOnlyList<double> PitchBends { get; init; } = [];
}

public sealed record AlignedNote
{
    public string? NoteId { get; init; }
    public int StateIdx { get; init; }
    public int? Measure { get; init; }
    public double? BeatInBar { get; init; }
    public int? StaffIndex { get; init; }
    public int? ScoreMidiPitch { get; init; }
    public double? ScoreTimeSec { get; init; }
    public required double PerformedTimeSec { get; init; }
    public required double DwellSec { get; init; }
    public double? TimingOffsetMs { get; init; }
    public double? ExpectedPerfDuration { get; init; }
    public double Amplitude { get; init; }
    public string? Confidence { get; init; }
    public bool Matched { get; init; }
    public bool MatchedToWildcard { get; init; }
    public IReadOnlyList<int> PitchesMidi { get; init; } = [];
    public IReadOnlyList<string> Names { get; init; } = [];
}

public sealed record AlignmentResult
{
    public required IReadOnlyList<AlignedNote> Notes { get; init; }
    public int? FirstMeasure { get; init; }
    public int? LastMeasure { get; init; }
    public double? TempoRatio { get; init; }
    public IReadOnlyList<MeasureTimestamp> MeasureTimestamps { get; init; } = [];
}

public enum IntonationMethod { Swiftf0, PhaseHarmonic }

public sealed record IntonationEvent
{
    public string? NoteId { get; init; }
    public int? Measure { get; init; }
    public double? BeatInBar { get; init; }
    public required int PitchMidi { get; init; }
    public required double StartSec { get; init; }
    public double? EndSec { get; init; }
    public double? EstimatedHz { get; init; }
    public double? CentsVs12Tet { get; init; }
    public double? CentsVsJust { get; init; }
    public double? CentsVsPythagorean { get; init; }
    public double? VibratoCenterCents { get; init; }
    public double? VibratoRateHz { get; init; }
    public double? VibratoWidthCents { get; init; }
    public string? BestTemperament { get; init; }
    public required IntonationMethod Method { get; init; }
    public double? Confidence { get; init; }
}

public sealed record PitchClassSummary
{
    public int Count { get; init; }
    public double? MedianCents { get; init; }
    public double? MeanCents { get; init; }
    public double? StdDevCents { get; init; }
}

public sealed record IntonationResult
{
    public int SchemaVersion { get; init; } = 1;
    public required double EstimatedA4Hz { get; init; }
    public required double GlobalOffsetCents { get; init; }
    public IReadOnlyList<IntonationEvent> Events { get; init; } = [];
    public IReadOnlyDictionary<string, PitchClassSummary> SummaryByPitchClass { get; init; } =
        new Dictionary<string, PitchClassSummary>();
}

public sealed record RhythmBarMetric
{
    public required int Measure { get; init; }
    public double? TempoBpm { get; init; }
    public double? RubatoPercent { get; init; }
    public IReadOnlyList<double> OffPulseOffsetsMs { get; init; } = [];
    public bool Hesitation { get; init; }
}

public sealed record RhythmResult
{
    public int SchemaVersion { get; init; } = 1;
    public double? MedianTempoBpm { get; init; }
    public IReadOnlyList<RhythmBarMetric> PerBar { get; init; } = [];
}

public sealed record ChordVoicingMetric
{
    public int? Measure { get; init; }
    public required double StartSec { get; init; }
    public IReadOnlyList<int> PitchesMidi { get; init; } = [];
    public double? TopVoiceProjectionDb { get; init; }
    public double? AttackSpreadMs { get; init; }
    public double? PedalResidueDb { get; init; }
}

public sealed record VoicingResult
{
    public int SchemaVersion { get; init; } = 1;
    public IReadOnlyList<ChordVoicingMetric> Chords { get; init; } = [];
}

public sealed record DrillMetricsResult
{
    public int SchemaVersion { get; init; } = 1;
    public double DurationSec { get; init; }
    public int NoteCount { get; init; }
    public double? MeanIoiSec { get; init; }
    public double? MedianIoiSec { get; init; }
    public double? IoiStdDevSec { get; init; }
    public double? TempoBpm { get; init; }
    public IReadOnlyDictionary<int, int> PitchHistogram { get; init; } = new Dictionary<int, int>();
}
