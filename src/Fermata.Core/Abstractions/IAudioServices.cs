using Fermata.Core.Models;

namespace Fermata.Core.Abstractions;

public interface IAudioTruthService
{
    Task<(IReadOnlyList<TranscribedNote> Notes, AlignmentResult Alignment)> TranscribeAndAlignAsync(
        string wav16kPath, VerifiedScore score, string instrumentProfile, CancellationToken ct);
}

public interface IIntonationAnalyzer
{
    Task<IntonationResult> AnalyzeAsync(
        string wav22kPath, AlignmentResult alignment, VerifiedScore score, string instrumentProfile, CancellationToken ct);
}

public interface IRhythmAnalyzer
{
    RhythmResult Analyze(AlignmentResult alignment, VerifiedScore score, string instrumentProfile);
}

public interface IVoicingAnalyzer
{
    Task<VoicingResult> AnalyzeAsync(string wav22kPath, AlignmentResult alignment, VerifiedScore score, CancellationToken ct);
}

public interface IDrillMetricsAnalyzer
{
    Task<DrillMetricsResult> AnalyzeAsync(string wav16kPath, CancellationToken ct);
}
