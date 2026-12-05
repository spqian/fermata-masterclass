using Fermata.Core.Models;
using Fermata.Core.Storage;

namespace Fermata.Score;

internal static class ScoreArtifacts
{
    public const string Prep = "reference/score_prep.json";
    public const string Verified = "reference/verified_score.json";
    public const string MusicXml = "reference/musicxml.musicxml";
    public const string Pdf = "reference/score_pdf";
    public const string Photos = "reference/score_photos/";

    public static string Key(MasterclassManifest mc, string artifact) =>
        mc.Artifacts.GetValueOrDefault(artifact) ?? StorageKeys.MasterclassArtifact(mc.Masterclass, artifact);

    public static string Page(int page) => FormattableString.Invariant($"reference/score_pages/page-{page:000}.png");
    public static string PageMusicXml(int page) => FormattableString.Invariant($"reference/score_pages/page-{page:000}.musicxml");
}
