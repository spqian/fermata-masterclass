using System.Text.Json;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Serialization;

namespace Fermata.Web.Pipeline;

internal sealed class MediaIngestStage(IFfmpegRunner ffmpeg) : ILessonPipelineStage
{
    public string Name => PipelineStageName.MediaIngest;
    public int Order => 1;
    public JobState? RunningState => JobState.Ingesting;

    public async Task RunAsync(LessonWork work, CancellationToken ct)
    {
        await work.StageSourceAsync(ct);
        var input = work.PathFor(LessonArtifacts.Source);
        await ffmpeg.TranscodePreviewVideoAsync(input, work.PathFor(LessonArtifacts.Preview), ct);
        await work.StoreFileAsync(LessonArtifacts.Preview, ct);
        if (!work.Grounded)
            return;
        await Task.WhenAll(ExtractAsync(work, LessonArtifacts.Audio16, 16000, ct),
            ExtractAsync(work, LessonArtifacts.Audio22, 22050, ct));
    }

    private async Task ExtractAsync(LessonWork work, string path, int rate, CancellationToken ct)
    {
        await ffmpeg.ExtractAudioAsync(work.PathFor(LessonArtifacts.Source), work.PathFor(path), rate, ct);
        await work.StoreFileAsync(path, ct);
    }
}

internal sealed class ScorePrepStage(IScorePrepService prep, IServiceProvider services, IObjectStorage storage) : ILessonPipelineStage
{
    private const int VerificationVersion = 2;

    public string Name => PipelineStageName.ScorePrep;
    public int Order => 1;
    public JobState? RunningState => JobState.Ingesting;
    public bool RequiresScore => true;

    public async Task RunAsync(LessonWork work, CancellationToken ct)
    {
        var piece = work.Masterclass ?? throw new InvalidDataException("A grounded lesson needs a score.");
        var prepKey = ReferenceScore.Key(piece, ReferenceScore.Prep);
        var scoreKey = ReferenceScore.Key(piece, ReferenceScore.Verified);
        var marker = ReferenceScore.Key(piece, "reference/verification_complete.json");
        var prepared = await ReadAsync<ScorePrepResult>(prepKey, ct);
        var verified = await ReadAsync<VerifiedScore>(scoreKey, ct);
        var cached = prepared is not null && verified is not null;
        work.Prep = cached ? prepared! : await prep.PrepareScoreAsync(piece, ct);
        if (cached && await IsVerifiedAsync(marker, verified!, work.Prep, ct))
            work.Score = await ReuseAsync(work, verified!, ct);
        else
        {
            work.Score = await VerifyAsync(work, piece, marker, ct);
            work.Prep = await ReadAsync<ScorePrepResult>(prepKey, ct) ?? work.Prep;
        }
        await work.StoreAsync(ReferenceScore.Prep, work.Prep, ct);
        await work.StoreAsync(ReferenceScore.Verified, work.Score, ct);
    }

    private async Task<bool> IsVerifiedAsync(string marker, VerifiedScore score, ScorePrepResult prepared, CancellationToken ct)
    {
        var state = await ReadAsync<JsonElement>(marker, ct);
        // Legacy completion markers did not verify page images when symbolic notes were absent.
        return state.ValueKind == JsonValueKind.True
            ? score.Notes.Count > 0 || prepared.PageKeys.Count == 0
            : state.ValueKind == JsonValueKind.Number && state.TryGetInt32(out var version) && version == VerificationVersion;
    }

    private static async Task<VerifiedScore> ReuseAsync(LessonWork work, VerifiedScore verified, CancellationToken ct)
    {
        await work.NotifyAsync(PipelineStageName.ScoreVerifier, StageStatus.Skipped, ct);
        return verified;
    }

    private async Task<VerifiedScore> VerifyAsync(LessonWork work, MasterclassManifest piece, string marker, CancellationToken ct)
    {
        const string stage = PipelineStageName.ScoreVerifier;
        await work.NotifyAsync(stage, StageStatus.Running, ct);
        try
        {
            var verifier = services.GetRequiredService<IScoreVerifier>();
            var verified = await verifier.VerifyScoreAsync(piece, work.Prep!, work.ApiKey, ct);
            await work.AddUsageAsync(verified.LlmUsage, ct);
            await storage.WriteJsonAsync(marker, VerificationVersion, ct);
            await work.NotifyAsync(stage, StageStatus.Completed, ct);
            return verified;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            await work.NotifyAsync(stage, StageStatus.Failed, ct);
            throw;
        }
    }

    private async Task<T?> ReadAsync<T>(string key, CancellationToken ct) =>
        await storage.ExistsAsync(key, ct) ? await storage.ReadJsonAsync<T>(key, ct) : default;
}

internal sealed class AudioTruthStage(IAudioTruthService audio) : ILessonPipelineStage
{
    public string Name => PipelineStageName.AudioTruth;
    public int Order => 2;
    public JobState? RunningState => JobState.Aligning;
    public bool RequiresScore => true;

    public async Task RunAsync(LessonWork work, CancellationToken ct)
    {
        var score = LessonMeasureRange.Scope(work.Score!, work.Session.Metadata);
        var (notes, alignment) = await audio.TranscribeAndAlignAsync(work.PathFor(LessonArtifacts.Audio16),
            score, work.Instrument, ct);
        work.Alignment = alignment;
        await work.StoreAsync(LessonArtifacts.RawNotes, notes, ct);
        await work.StoreAsync(LessonArtifacts.Alignment, alignment, ct);
    }
}

internal sealed class IntonationStage(IIntonationAnalyzer analyzer) : ILessonPipelineStage
{
    public string Name => PipelineStageName.Intonation;
    public int Order => 3;
    public JobState? RunningState => JobState.Analyzing;
    public bool RequiresScore => true;

    public async Task RunAsync(LessonWork work, CancellationToken ct) =>
        await work.StoreAsync(LessonArtifacts.Intonation, await analyzer.AnalyzeAsync(
            work.PathFor(LessonArtifacts.Audio22), work.Alignment!, work.Score!, work.Instrument, ct), ct);
}

internal sealed class RhythmStage(IRhythmAnalyzer analyzer) : ILessonPipelineStage
{
    public string Name => PipelineStageName.Rhythm;
    public int Order => 3;
    public JobState? RunningState => JobState.Analyzing;
    public bool RequiresScore => true;

    public Task RunAsync(LessonWork work, CancellationToken ct) =>
        work.StoreAsync(LessonArtifacts.Rhythm, analyzer.Analyze(work.Alignment!, work.Score!, work.Instrument), ct);
}

internal sealed class VoicingStage(IVoicingAnalyzer analyzer) : ILessonPipelineStage
{
    public string Name => PipelineStageName.Voicing;
    public int Order => 3;
    public JobState? RunningState => JobState.Analyzing;
    public bool RequiresScore => true;

    public async Task RunAsync(LessonWork work, CancellationToken ct) =>
        await work.StoreAsync(LessonArtifacts.Voicing, await analyzer.AnalyzeAsync(
            work.PathFor(LessonArtifacts.Audio22), work.Alignment!, work.Score!, ct), ct);
}

internal sealed class ScoreMapStage(IScoreMapBuilder builder) : ILessonPipelineStage
{
    public string Name => PipelineStageName.ScoreMap;
    public int Order => 4;
    public JobState? RunningState => JobState.GeneratingEvidence;
    public bool RequiresScore => true;
    public Task RunAsync(LessonWork work, CancellationToken ct) =>
        work.StoreAsync(LessonArtifacts.ScoreMap, builder.Build(work.Prep!, work.Score!, work.Alignment!), ct);
}

internal sealed class TeacherStage(ITeacherService teacher) : ILessonPipelineStage
{
    public string Name => PipelineStageName.AgenticTeacher;
    public int Order => 5;
    public JobState? RunningState => JobState.Teaching;

    public async Task RunAsync(LessonWork work, CancellationToken ct)
    {
        var lesson = await teacher.TeachLessonAsync(work.Session, work.Masterclass, work.ApiKey, ct,
            message => work.ReportProgress(Name, message));
        await work.RegisterAsync(LessonArtifacts.Comments, ct);
        await work.RegisterAsync(LessonArtifacts.ToolCalls, ct);
        if (lesson.Metadata?.GetValueOrDefault("llm_usage") is { ValueKind: JsonValueKind.Array } usage)
            await work.AddUsageAsync(usage.Deserialize<LlmUsageRecord[]>(FermataJson.Options) ?? [], ct);
    }
}

internal sealed class ReadyStage : ILessonPipelineStage
{
    public string Name => "ready";
    public int Order => 6;
    public JobState? CompletedState => JobState.Ready;
    public Task RunAsync(LessonWork work, CancellationToken ct) => Task.CompletedTask;
}
