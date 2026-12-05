using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Stores;
using Fermata.Web.Auth;

namespace Fermata.Web.Pipeline;

internal sealed class PipelineBackgroundService(PipelineJobQueue queue, IServiceScopeFactory scopes, SessionStore sessions,
    SseHub hub, ILogger<PipelineBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in queue.ReadAllAsync(stoppingToken))
            await ProcessAsync(job, stoppingToken);
    }

    private async Task ProcessAsync(PipelineJob job, CancellationToken ct)
    {
        try
        {
            var session = await sessions.LoadAsync(job.Session, ct);
            if (session?.State != JobState.Uploaded)
                return;
            await using var scope = scopes.CreateAsyncScope();
            await DispatchAsync(job, session, scope.ServiceProvider, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await FailAsync(job, JobState.Cancelled, "Processing was interrupted. You can try again.", CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Pipeline {SessionId} stopped ({ExceptionType}): {Message}", job.Session.SessionId, ex.GetType().Name, ex.Message);
            await FailAsync(job, JobState.Failed, ex is WebError web ? web.Message : "Processing failed. Check your media and try again.",
                CancellationToken.None);
        }
        finally { hub.Complete(job.Session); }
    }

    private static Task DispatchAsync(PipelineJob job, SessionManifest session, IServiceProvider services, CancellationToken ct) =>
        job switch
        {
            LessonJob => services.GetRequiredService<LessonPipelineOrchestrator>().RunAsync(session, ct),
            DrillJob => services.GetRequiredService<DrillPipeline>().RunAsync(session, ct),
            _ => throw new InvalidOperationException("Unknown pipeline job.")
        };

    private async Task FailAsync(PipelineJob job, JobState state, string message, CancellationToken ct)
    {
        var status = state == JobState.Cancelled ? StageStatus.Cancelled : StageStatus.Failed;
        var error = new PipelineError { Stage = "ready", Message = message };
        try
        {
            var session = await sessions.LoadAsync(job.Session, ct);
            if (session is not null)
                await sessions.SaveAsync(session with { State = state, Errors = [.. session.Errors, error],
                    Metadata = new Dictionary<string, System.Text.Json.JsonElement>(session.Metadata) { ["ready_state"] = WebHttp.Json(status) } }, ct);
        }
        catch (Exception ex)
        {
            logger.LogError("Could not persist failure for {SessionId} ({ExceptionType})", job.Session.SessionId, ex.GetType().Name);
        }
        hub.Publish(job.Session, new() { SessionId = job.Session.SessionId, Stage = "ready", Status = status, Error = error });
    }
}

internal sealed class DrillPipeline(IObjectStorage storage, SessionStore sessions, SseHub hub, IFfmpegRunner ffmpeg,
    IDrillMetricsAnalyzer metrics, IDrillEvaluator evaluator, IGeminiKeyResolver keys, ModelPreference model)
{
    public async Task RunAsync(SessionManifest drill, CancellationToken ct)
    {
        var user = drill.Session.UserId;
        await model.LoadAsync(user, ct);
        var key = await keys.ReserveLessonAsync(user, ct) ?? throw new WebError(402, "A Gemini key or sponsorship is required.");
        using var work = new LessonWork(drill, null, key, storage, sessions, hub);
        await work.NotifyAsync("drill", StageStatus.Running, ct, JobState.Analyzing);
        await work.StageSourceAsync(ct);
        var wav = work.PathFor(LessonArtifacts.Audio16);
        await ffmpeg.ExtractAudioAsync(work.PathFor(LessonArtifacts.Source), wav, 16000, ct);
        await work.StoreFileAsync(LessonArtifacts.Audio16, ct);
        await work.StoreAsync(LessonArtifacts.DrillMetrics, await metrics.AnalyzeAsync(wav, ct), ct);
        await evaluator.EvaluateDrillAsync(work.Session, null, drill.Text("parent_comment_id"), key, ct);
        await work.RegisterAsync(LessonArtifacts.DrillFeedback, ct);
        await work.NotifyAsync("drill", StageStatus.Completed, ct);
        await work.NotifyAsync("ready", StageStatus.Completed, ct, JobState.Ready);
    }
}

internal static class PipelineRegistration
{
    public static void AddLessonPipeline(this IServiceCollection services)
    {
        services.AddSingleton<PipelineJobQueue>().AddSingleton<SseHub>().AddSingleton<PipelineSubmission>();
        services.AddHostedService<PipelineBackgroundService>();
        services.AddScoped<LessonPipelineOrchestrator>().AddScoped<DrillPipeline>();
        services.AddScoped<ILessonPipelineStage, MediaIngestStage>();
        services.AddScoped<ILessonPipelineStage, ScorePrepStage>();
        services.AddScoped<ILessonPipelineStage, AudioTruthStage>();
        services.AddScoped<ILessonPipelineStage, IntonationStage>();
        services.AddScoped<ILessonPipelineStage, RhythmStage>();
        services.AddScoped<ILessonPipelineStage, VoicingStage>();
        services.AddScoped<ILessonPipelineStage, ScoreMapStage>();
        services.AddScoped<ILessonPipelineStage, TeacherStage>();
        services.AddScoped<ILessonPipelineStage, ReadyStage>();
    }
}
