using Fermata.Agent.Prompts;
using Fermata.Core.Models;

namespace Fermata.Agent.Tools;

public sealed record AgentToolContext(SessionManifest Session, InstrumentProfile Profile, string ApiKey)
{
    public bool Grounded { get; init; } = true;
    public MasterclassManifest? Masterclass { get; init; }
    public ScorePrepResult? ScorePrep { get; init; }
    public VerifiedScore? VerifiedScore { get; init; }
    public ScoreMap? ScoreMap { get; init; }
    public AlignmentResult? Alignment { get; init; }
    public IntonationResult? Intonation { get; init; }
    public RhythmResult? Rhythm { get; init; }
    public VoicingResult? Voicing { get; init; }
    public IReadOnlyList<double> Onsets { get; init; } = [];
    public string? AudioKey { get; init; }
    public string? VideoKey { get; init; }
}
