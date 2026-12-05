using Fermata.Core.Models;

namespace Fermata.Core.Abstractions;

public interface IScorePrepService
{
    Task<ScorePrepResult> PrepareScoreAsync(MasterclassManifest mc, CancellationToken ct);
}

public interface IScoreVerifier
{
    Task<VerifiedScore> VerifyScoreAsync(MasterclassManifest mc, ScorePrepResult prep, string apiKey, CancellationToken ct);
}

public interface IScoreCropper
{
    Task<byte[]> CropMeasureOrSystemAsync(MasterclassManifest mc, ScorePrepResult prep,
        int? measure, int? page, int? systemIndex, CancellationToken ct);
}

public interface IScoreMapBuilder
{
    ScoreMap Build(ScorePrepResult prep, VerifiedScore score, AlignmentResult alignment);
}
