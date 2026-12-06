using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Fermata.Core.Models;

namespace Fermata.Web.Pipeline;

internal abstract record PipelineJob(SessionRef Session)
{
    public string RunId { get; init; } = Guid.NewGuid().ToString("N");

    public const string RunIdKey = "pipeline_run_id";
    public static string SessionGateKey(SessionRef session) => $"session:{KeySuffix(session)}";
    public static string ExecutionGateKey(SessionRef session) => $"pipeline:{KeySuffix(session)}";
    public static bool IsTerminal(JobState state) => state is JobState.Ready or JobState.Failed or JobState.Cancelled;

    private static string KeySuffix(SessionRef session) => $"{session.TenantId}:{session.UserId}:{session.SessionId}";
}

internal sealed record LessonJob(SessionRef Session) : PipelineJob(Session);
internal sealed record DrillJob(SessionRef Session) : PipelineJob(Session);

internal interface IPipelineJobQueue
{
    bool IsDurable { get; }
    Task<bool> TryEnqueueAsync(PipelineJob job, CancellationToken ct);
    IAsyncEnumerable<PipelineJobLease> ReadAllAsync(CancellationToken ct);
}

internal abstract class PipelineJobLease(PipelineJob job) : IAsyncDisposable
{
    public PipelineJob Job { get; } = job;
    public virtual CancellationToken Lost => CancellationToken.None;
    public abstract Task CompleteAsync(CancellationToken ct);
    public abstract Task AbandonAsync(CancellationToken ct);
    public abstract ValueTask DisposeAsync();
}

internal sealed class ChannelPipelineJobQueue : IPipelineJobQueue
{
    private const int Capacity = 32;
    private readonly Channel<PipelineJob> channel = Channel.CreateBounded<PipelineJob>(
        new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.Wait });
    private readonly SemaphoreSlim slots = new(Capacity);

    public bool IsDurable => false;

    public Task<bool> TryEnqueueAsync(PipelineJob job, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!slots.Wait(0))
            return Task.FromResult(false);
        Write(job);
        return Task.FromResult(true);
    }

    public async IAsyncEnumerable<PipelineJobLease> ReadAllAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var job in channel.Reader.ReadAllAsync(ct))
            yield return new Lease(this, job);
    }

    private void Write(PipelineJob job)
    {
        if (!channel.Writer.TryWrite(job))
            throw new InvalidOperationException("A reserved pipeline queue slot was unavailable.");
    }

    private sealed class Lease(ChannelPipelineJobQueue queue, PipelineJob job) : PipelineJobLease(job)
    {
        private int settled;

        public override Task CompleteAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref settled, 1) == 0)
                queue.slots.Release();
            return Task.CompletedTask;
        }

        public override Task AbandonAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref settled, 1) == 0)
                queue.Write(Job);
            return Task.CompletedTask;
        }

        public override ValueTask DisposeAsync() => new(AbandonAsync(CancellationToken.None));
    }
}
