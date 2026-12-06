using System.Runtime.CompilerServices;
using System.Text.Json;
using Azure;
using Azure.Storage.Queues;
using Azure.Storage.Queues.Models;
using Fermata.Core.Models;
using Fermata.Core.Serialization;

namespace Fermata.Web.Pipeline;

internal sealed class AzureStoragePipelineJobQueue(QueueClient queue, TimeProvider time,
    ILogger<AzureStoragePipelineJobQueue> logger) : IPipelineJobQueue
{
    private static readonly TimeSpan Visibility = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RenewInterval = TimeSpan.FromSeconds(40);
    private readonly SemaphoreSlim initialization = new(1);
    private volatile bool initialized;

    public bool IsDurable => true;

    public async Task<bool> TryEnqueueAsync(PipelineJob job, CancellationToken ct)
    {
        await EnsureCreatedAsync(ct);
        var kind = job switch
        {
            LessonJob => "lesson",
            DrillJob => "drill",
            _ => throw new InvalidOperationException("Unknown pipeline job.")
        };
        var envelope = new Envelope(kind, job.Session.TenantId, job.Session.UserId, job.Session.SessionId, job.RunId);
        await queue.SendMessageAsync(BinaryData.FromObjectAsJson(envelope, FermataJson.Options),
            timeToLive: Timeout.InfiniteTimeSpan, cancellationToken: ct);
        return true;
    }

    public async IAsyncEnumerable<PipelineJobLease> ReadAllAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var delayMs = 250;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var message = await ReceiveAsync(ct);
            if (message is null)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(delayMs / 2, delayMs)), time, ct);
                delayMs = Math.Min(delayMs * 2, 2000);
                continue;
            }
            delayMs = 250;
            PipelineJob job;
            try
            {
                job = message.Body.ToObjectFromJson<Envelope>(FermataJson.Options)?.ToJob()
                    ?? throw new JsonException("Missing pipeline job.");
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                logger.LogError(ex, "Discarding malformed pipeline queue message {MessageId}.", message.MessageId);
                await queue.DeleteMessageAsync(message.MessageId, message.PopReceipt, ct);
                continue;
            }
            yield return new Lease(queue, message, job, time, logger);
        }
    }

    private async Task<QueueMessage?> ReceiveAsync(CancellationToken ct)
    {
        try
        {
            await EnsureCreatedAsync(ct);
            return (await queue.ReceiveMessageAsync(Visibility, ct))?.Value;
        }
        catch (RequestFailedException ex) when (ex.Status == 0 || ex.Status is 408 or 429 || ex.Status >= 500)
        {
            logger.LogWarning(ex, "Could not poll Azure pipeline queue; retrying.");
            return null;
        }
    }

    private async Task EnsureCreatedAsync(CancellationToken ct)
    {
        if (initialized)
            return;
        await initialization.WaitAsync(ct);
        try
        {
            if (!initialized)
            {
                await queue.CreateIfNotExistsAsync(cancellationToken: ct);
                initialized = true;
            }
        }
        finally { initialization.Release(); }
    }

    private sealed record Envelope(string Kind, string TenantId, string UserId, string SessionId, string RunId)
    {
        public PipelineJob ToJob()
        {
            if (!Guid.TryParseExact(RunId, "N", out _))
                throw new JsonException("Invalid pipeline run ID.");
            var session = new SessionRef(TenantId, UserId, SessionId);
            return Kind switch
            {
                "lesson" => new LessonJob(session) { RunId = RunId },
                "drill" => new DrillJob(session) { RunId = RunId },
                _ => throw new JsonException("Unknown pipeline job kind.")
            };
        }
    }

    private sealed class Lease : PipelineJobLease
    {
        private readonly QueueClient queue;
        private readonly string messageId;
        private readonly CancellationTokenSource stop = new();
        private readonly CancellationTokenSource lost = new();
        private readonly Task renewal;
        private string receipt;
        private int settled;

        public Lease(QueueClient queue, QueueMessage message, PipelineJob job, TimeProvider time, ILogger logger) : base(job)
        {
            this.queue = queue;
            messageId = message.MessageId;
            receipt = message.PopReceipt;
            renewal = RenewAsync(time, logger);
        }

        public override CancellationToken Lost => lost.Token;

        private async Task RenewAsync(TimeProvider time, ILogger logger)
        {
            using var timer = new PeriodicTimer(RenewInterval, time);
            try
            {
                while (await timer.WaitForNextTickAsync(stop.Token))
                {
                    using var deadline = new CancellationTokenSource(RenewInterval, time);
                    var result = await queue.UpdateMessageAsync(messageId, receipt, message: (BinaryData?)null,
                        visibilityTimeout: Visibility, cancellationToken: deadline.Token);
                    receipt = result.Value.PopReceipt;
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Lost visibility renewal for pipeline message {MessageId}.", messageId);
                await lost.CancelAsync();
            }
        }

        public override async Task CompleteAsync(CancellationToken ct)
        {
            await StopRenewalAsync();
            Lost.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref settled, 1) == 0)
                await queue.DeleteMessageAsync(messageId, receipt, ct);
        }

        public override async Task AbandonAsync(CancellationToken ct)
        {
            await StopRenewalAsync();
            if (!Lost.IsCancellationRequested && Interlocked.Exchange(ref settled, 1) == 0)
                await queue.UpdateMessageAsync(messageId, receipt, message: (BinaryData?)null,
                    visibilityTimeout: TimeSpan.Zero, cancellationToken: ct);
        }

        private async Task StopRenewalAsync()
        {
            await stop.CancelAsync();
            await renewal;
        }

        public override async ValueTask DisposeAsync()
        {
            using (stop)
            using (lost)
                await StopRenewalAsync();
        }
    }
}
