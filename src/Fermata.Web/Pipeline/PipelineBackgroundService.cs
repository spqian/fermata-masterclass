using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Stores;
using Fermata.Web.Auth;

namespace Fermata.Web.Pipeline;

internal sealed class PipelineBackgroundService(IPipelineJobQueue queue, IServiceScopeFactory scopes, SessionStore sessions,
    IStateGate gate, SseHub hub, ProgressTracker progress, ILogger<PipelineBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var delivery in queue.ReadAllAsync(stoppingToken))
        {
            await using var lease = delivery;
            using var work = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, lease.Lost);
            try
            {
                await ProcessAsync(lease.Job, work.Token);
                await lease.CompleteAsync(CancellationToken.None);
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested)
            {
                try { await lease.AbandonAsync(CancellationToken.None); }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Could not abandon pipeline message for {SessionId}; it will expire.",
                        lease.Job.Session.SessionId);
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Could not finish pipeline delivery for {SessionId}.", lease.Job.Session.SessionId);
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
        }
    }

    private async Task ProcessAsync(PipelineJob job, CancellationToken ct)
    {
        // An ambiguous queue send can produce two messages for the same run.
        await using var execution = await gate.EnterAsync(PipelineJob.ExecutionGateKey(job.Session), ct);
        using var work = CancellationTokenSource.CreateLinkedTokenSource(ct, (execution as IRevocableStateLease)?.Lost ?? default);
        ct = work.Token;
        SessionManifest? session;
        await using (await gate.EnterAsync(PipelineJob.SessionGateKey(job.Session), ct))
            session = await sessions.LoadAsync(job.Session, ct);
        if (session is null || PipelineJob.IsTerminal(session.State) || session.Text(PipelineJob.RunIdKey) != job.RunId)
            return;

        hub.Begin(job.Session);
        try
        {
            await using var run = await progress.StartAsync(session, ct);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await DispatchAsync(job, session, run, scope.ServiceProvider, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                if (queue.IsDurable)
                    throw;
                await FailAsync(job, run, JobState.Cancelled, "Processing was interrupted. You can try again.");
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Pipeline {SessionId} stopped.", job.Session.SessionId);
                await FailAsync(job, run, JobState.Failed,
                    ex is WebError web ? web.Message : "Processing failed. Check your media and try again.");
            }
        }
        finally { hub.Complete(job.Session); }
    }

    private static Task DispatchAsync(PipelineJob job, SessionManifest session, ProgressTracker.Run run,
        IServiceProvider services, CancellationToken ct) =>
        job switch
        {
            LessonJob => services.GetRequiredService<LessonPipelineOrchestrator>().RunAsync(session, run, ct),
            DrillJob => services.GetRequiredService<DrillPipeline>().RunAsync(session, run, ct),
            _ => throw new InvalidOperationException("Unknown pipeline job.")
        };

    private async Task FailAsync(PipelineJob job, ProgressTracker.Run run, JobState state, string message)
    {
        var status = state == JobState.Cancelled ? StageStatus.Cancelled : StageStatus.Failed;
        var error = new PipelineError { Stage = "ready", Message = message };
        await using (await gate.EnterAsync(PipelineJob.SessionGateKey(job.Session), CancellationToken.None))
        {
            var session = await sessions.LoadAsync(job.Session);
            if (session is null || PipelineJob.IsTerminal(session.State))
                return;
            await sessions.SaveAsync(session with { State = state, Errors = [.. session.Errors, error],
                Metadata = new Dictionary<string, System.Text.Json.JsonElement>(session.Metadata) { ["ready_state"] = WebHttp.Json(status) } });
        }
        await run.PublishAsync(new() { SessionId = job.Session.SessionId, Stage = "ready", Status = status, Error = error },
            CancellationToken.None);
    }
}

internal sealed class DrillPipeline(IObjectStorage storage, SessionStore sessions, IStateGate gate, IFfmpegRunner ffmpeg,
    IDrillMetricsAnalyzer metrics, IDrillEvaluator evaluator, IGeminiKeyResolver keys, ModelPreference model)
{
    public async Task RunAsync(SessionManifest drill, ProgressTracker.Run run, CancellationToken ct)
    {
        var user = drill.Session.UserId;
        await model.LoadAsync(user, ct);
        var key = await keys.ReserveLessonAsync(user, ct) ?? throw new WebError(402, "A Gemini key or sponsorship is required.");
        using var work = new LessonWork(drill, null, key, storage, sessions, gate, run);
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
        services.AddSingleton<SseHub>().AddSingleton<PipelineSubmission>();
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
