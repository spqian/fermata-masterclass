using System.Threading.Channels;
using Fermata.Core.Models;

namespace Fermata.Web.Pipeline;

internal abstract record PipelineJob(SessionRef Session);
internal sealed record LessonJob(SessionRef Session) : PipelineJob(Session);
internal sealed record DrillJob(SessionRef Session) : PipelineJob(Session);

internal sealed class PipelineJobQueue
{
    private readonly Channel<PipelineJob> channel = Channel.CreateBounded<PipelineJob>(
        new BoundedChannelOptions(32) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    public bool TryEnqueue(PipelineJob job) => channel.Writer.TryWrite(job);

    public IAsyncEnumerable<PipelineJob> ReadAllAsync(CancellationToken ct) => channel.Reader.ReadAllAsync(ct);
}
