using Fermata.Core.Models;
using Fermata.Core.Storage;

namespace Fermata.Web.Pipeline;

internal static class ReferenceScore
{
    public const string Prep = "reference/score_prep.json";
    public const string Verified = "reference/verified_score.json";
    public const string Pdf = "reference/score_pdf";
    public const string Photos = "reference/score_photos/";

    public static bool Attached(MasterclassManifest piece) =>
        piece.Artifacts.ContainsKey(Pdf) || piece.Artifacts.Keys.Any(key => key.StartsWith(Photos, StringComparison.Ordinal));

    public static string Key(MasterclassManifest piece, string name) =>
        piece.Artifacts.GetValueOrDefault(name) ?? StorageKeys.MasterclassArtifact(piece.Masterclass, name);

    public static string Page(int page) => FormattableString.Invariant($"reference/score_pages/page-{page:000}.png");
}
