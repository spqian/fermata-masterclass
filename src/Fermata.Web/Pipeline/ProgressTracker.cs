using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;

namespace Fermata.Web.Pipeline;

internal sealed record PipelineProgress(string? RunId, DateTimeOffset HeartbeatUtc, bool Completed,
    long EventCount, IReadOnlyList<PipelineEvent> Events);

internal sealed class ProgressTracker
{
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Freshness = TimeSpan.FromSeconds(45);
    private const int ReplayLimit = 64;
    private readonly IObjectStorage storage;
    private readonly SseHub hub;
    private readonly IPipelineJobQueue queue;
    private readonly TimeProvider time;
    private readonly ILogger<ProgressTracker> logger;

    public ProgressTracker(IObjectStorage storage, SseHub hub, IPipelineJobQueue queue, TimeProvider time,
        ILogger<ProgressTracker> logger)
    {
        this.storage = storage;
        this.hub = hub;
        this.queue = queue;
        this.time = time;
        this.logger = logger;
    }

    internal static string Key(SessionRef session) => StorageKeys.SessionArtifact(session, "progress.json");

    public async Task<PipelineProgress?> ReadAsync(SessionManifest session, CancellationToken ct)
    {
        try
        {
            var snapshot = await storage.ReadJsonAsync<PipelineProgress>(Key(session.Session), ct);
            return snapshot?.RunId == session.Text(PipelineJob.RunIdKey) ? snapshot : null;
        }
        catch (FileNotFoundException) { return null; }
    }

    public async Task<bool> IsLiveAsync(SessionManifest session, CancellationToken ct) =>
        hub.IsActive(session.Session) || (!PipelineJob.IsTerminal(session.State) && await HasHeartbeatAsync(session, ct));

    private async Task<bool> HasHeartbeatAsync(SessionManifest session, CancellationToken ct) =>
        await ReadAsync(session, ct) is { Completed: false } progress && time.GetUtcNow() - progress.HeartbeatUtc < Freshness;

    public async Task<bool> IsBusyAsync(IEnumerable<SessionManifest> sessions, CancellationToken ct)
    {
        foreach (var session in sessions)
            if (hub.IsActive(session.Session)
                || (queue.IsDurable && !PipelineJob.IsTerminal(session.State) && session.Text(PipelineJob.RunIdKey) is not null)
                || await HasHeartbeatAsync(session, ct))
                return true;
        return false;
    }

    public async Task<Run> StartAsync(SessionManifest session, CancellationToken ct)
    {
        var snapshot = await ReadAsync(session, ct) ?? new(session.Text(PipelineJob.RunIdKey), time.GetUtcNow(), false, 0, []);
        var run = new Run(this, session.Session, snapshot);
        try
        {
            await run.StartAsync(ct);
            return run;
        }
        catch
        {
            await run.DisposeAsync();
            throw;
        }
    }

    internal sealed class Run(ProgressTracker owner, SessionRef session, PipelineProgress snapshot) : IAsyncDisposable
    {
        private readonly CancellationTokenSource stop = new();
        private readonly SemaphoreSlim writes = new(1);
        private Task heartbeat = Task.CompletedTask;

        internal async Task StartAsync(CancellationToken ct)
        {
            await WriteAsync(null, ct);
            heartbeat = HeartbeatAsync();
        }

        public void PublishLocal(PipelineEvent item) => owner.hub.Publish(session, item);

        public async Task PublishAsync(PipelineEvent item, CancellationToken ct)
        {
            await WriteAsync(item, ct);
            PublishLocal(item);
        }

        private async Task WriteAsync(PipelineEvent? item, CancellationToken ct)
        {
            await writes.WaitAsync(ct);
            try
            {
                if (snapshot.Completed)
                    return;
                var next = snapshot with { HeartbeatUtc = owner.time.GetUtcNow() };
                if (item is not null)
                    next = next with
                    {
                        EventCount = snapshot.EventCount + 1,
                        Events = [.. snapshot.Events.TakeLast(ReplayLimit - 1), item],
                        Completed = item.Stage == "ready" && item.Status is StageStatus.Completed or StageStatus.Failed or StageStatus.Cancelled
                    };
                await owner.storage.WriteJsonAsync(Key(session), next, ct);
                snapshot = next;
            }
            finally { writes.Release(); }
        }

        private async Task HeartbeatAsync()
        {
            using var timer = new PeriodicTimer(HeartbeatInterval, owner.time);
            try
            {
                while (await timer.WaitForNextTickAsync(stop.Token))
                {
                    try { await WriteAsync(null, stop.Token); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        owner.logger.LogWarning(ex, "Could not persist progress heartbeat for {SessionId}.", session.SessionId);
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }

        public async ValueTask DisposeAsync()
        {
            using (stop)
            using (writes)
            {
                await stop.CancelAsync();
                await heartbeat;
            }
        }
    }
}
