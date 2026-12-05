using Fermata.Core.Models;

namespace Fermata.Core.Stores;

public sealed class ArtifactCatalog(SessionManifest session, MasterclassManifest? masterclass = null)
{
    private const string MasterclassPrefix = "masterclass/";

    private static readonly IReadOnlyDictionary<string, string[]> Paths = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["audio_wav"] = ["artifacts/audio.wav"],
        ["audio_16k"] = ["artifacts/audio_16k.wav"],
        ["audio_22k"] = ["artifacts/audio_22k.wav"],
        ["video_preview"] = ["artifacts/video_480p.mp4"],
        ["aligned_notes"] = ["analysis/audio_truth_matched_notes.json", "analysis/audio_truth_notes.json", "analysis/hmm_aligned_notes.json"],
        ["musicxml"] = ["masterclass/reference/musicxml.musicxml", "masterclass/reference/musicxml.mxl", "masterclass/reference/musicxml"],
        ["score_prep"] = ["reference/score_prep.json", "masterclass/reference/score_prep.json"],
        ["verified_score"] = ["masterclass/reference/verified_score.json", "reference/verified_score.json"],
        ["score_map"] = ["score/score_map.json"],
        ["evidence_packet"] = ["analysis/evidence_packet.md", "evidence_packet.md"],
        ["analysis_json"] = ["analysis/analysis.json"],
        ["analysis_md"] = ["analysis/analysis.md"],
        ["audio_truth_matched"] = ["analysis/audio_truth_matched_notes.json"],
        ["audio_truth_raw"] = ["analysis/audio_truth_notes.json"],
        ["polyphonic_intonation"] = ["analysis/polyphonic_intonation.json"],
        ["polyphonic_rhythm"] = ["analysis/polyphonic_rhythm.json"],
        ["piano_voicing"] = ["analysis/piano_voicing.json"],
        ["rich_onsets"] = ["analysis/rich_onsets.json"],
        ["lesson_comments"] = ["lesson/comments_enriched.json"]
    };

    public string? Resolve(string name) =>
        Paths.TryGetValue(name, out var candidates)
            ? candidates.Select(Find).FirstOrDefault(key => !string.IsNullOrEmpty(key))
            : throw new KeyNotFoundException($"Unknown artifact name '{name}'.");

    public string Require(string name) => Resolve(name) ??
        throw new KeyNotFoundException($"Session '{session.Session.SessionId}' is missing required artifact '{name}'.");

    private string? Find(string candidate)
    {
        if (session.Artifacts.TryGetValue(candidate, out var key) && !string.IsNullOrEmpty(key))
            return key;
        return candidate.StartsWith(MasterclassPrefix, StringComparison.Ordinal)
            ? masterclass?.Artifacts.GetValueOrDefault(candidate[MasterclassPrefix.Length..])
            : null;
    }
}
