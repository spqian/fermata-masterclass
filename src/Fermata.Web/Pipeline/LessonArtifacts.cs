namespace Fermata.Web.Pipeline;

internal static class LessonArtifacts
{
    public const string Source = "source/upload";
    public const string Preview = "artifacts/video_480p.mp4";
    public const string Audio16 = "artifacts/audio_16k.wav";
    public const string Audio22 = "artifacts/audio_22k.wav";
    public const string RawNotes = "analysis/audio_truth_notes.json";
    public const string Alignment = "analysis/audio_truth_matched_notes.json";
    public const string Intonation = "analysis/polyphonic_intonation.json";
    public const string Rhythm = "analysis/polyphonic_rhythm.json";
    public const string Voicing = "analysis/piano_voicing.json";
    public const string ScoreMap = "score/score_map.json";
    public const string Comments = "lesson/comments_enriched.json";
    public const string ToolCalls = "analysis/teach_tool_calls.json";
    public const string DrillMetrics = "analysis/drill_metrics.json";
    public const string DrillFeedback = "analysis/drill_feedback.json";
}
