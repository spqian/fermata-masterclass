using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Azure;
using Azure.Core.Pipeline;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;
using Azure.Storage.Queues.Models;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Stores;
using Fermata.Web.Pipeline;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Fermata.Web.Tests.FermataFactory;

namespace Fermata.Web.Tests;

public sealed class MultiReplicaCoordinationTests
{
    private static readonly SessionRef Session = new("musician", "musician", "take");

    [Fact]
    public async Task MemoryGateSerializesSameKeyAndReleasesOnDispose()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        IStateGate gate = new StateGate();
        Task<IAsyncDisposable> waiting;
        await using (await gate.EnterAsync("session:take", timeout.Token))
        {
            waiting = gate.EnterAsync("SESSION:TAKE", timeout.Token);
            Assert.False(waiting.IsCompleted);
            using var cancelled = new CancellationTokenSource();
            var losing = gate.EnterAsync("session:take", cancelled.Token);
            await cancelled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => losing);
        }
        await using var next = await waiting;
    }

    [Fact]
    public async Task BlobGateCreatesMissingLockRetriesContentionRenewsAndReleases()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var handler = new BlobLeaseHandler();
        using var http = new HttpClient(handler);
        var clock = new ManualPeriodicClock(TimeSpan.FromSeconds(15));
        var container = new BlobContainerClient(new Uri("https://example.blob.core.windows.net/locks"),
            new BlobClientOptions { Transport = new HttpClientTransport(http) });
        IStateGate gate = new BlobLeaseStateGate(container, clock, NullLogger<BlobLeaseStateGate>.Instance);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        await using (await gate.EnterAsync("profile:musician", request.Token))
        {
            Assert.Equal(3, handler.Acquisitions);
            Assert.Equal(1, handler.ContainersCreated);
            Assert.Equal(1, handler.BlobsCreated);
            await request.CancelAsync();
            clock.Tick();
            await handler.Renewed.Task.WaitAsync(timeout.Token);
            Assert.Equal(0, handler.Releases);
        }
        Assert.Equal(1, handler.Releases);
    }

    [Fact]
    public async Task ChannelQueueAbandonAndDisposeRedeliverUntilCompleted()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = timeout.Token;
        IPipelineJobQueue queue = new ChannelPipelineJobQueue();
        var job = new LessonJob(Session);
        var next = new DrillJob(Session);
        Assert.True(await queue.TryEnqueueAsync(job, ct));
        await using var reader = queue.ReadAllAsync(ct).GetAsyncEnumerator();

        await using (var first = await ReadAsync(reader))
        {
            Assert.Equal(job, first.Job);
            await first.AbandonAsync(ct);
        }
        await using (var second = await ReadAsync(reader))
            Assert.Equal(job, second.Job);
        await using (var third = await ReadAsync(reader))
        {
            Assert.Equal(job, third.Job);
            await third.CompleteAsync(ct);
        }
        Assert.True(await queue.TryEnqueueAsync(next, ct));
        await using var completed = await ReadAsync(reader);
        Assert.Equal(next, completed.Job);
        await completed.CompleteAsync(ct);
    }

    [Fact]
    public async Task AzureQueueRenewsAbandonsAndDeletesWithTheCurrentReceipt()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = timeout.Token;
        var client = new InProcessQueue();
        var clock = new ManualPeriodicClock(TimeSpan.FromSeconds(40));
        IPipelineJobQueue queue = new AzureStoragePipelineJobQueue(client, clock, NullLogger<AzureStoragePipelineJobQueue>.Instance);
        var job = new DrillJob(Session);
        Assert.True(await queue.TryEnqueueAsync(job, ct));
        using var body = JsonDocument.Parse(Assert.IsType<BinaryData>(client.Body).ToMemory());
        Assert.Equal("drill", body.RootElement.GetProperty("kind").GetString());
        Assert.Equal(Session.TenantId, body.RootElement.GetProperty("tenant_id").GetString());
        Assert.Equal(Session.UserId, body.RootElement.GetProperty("user_id").GetString());
        Assert.Equal(Session.SessionId, body.RootElement.GetProperty("session_id").GetString());

        await using var reader = queue.ReadAllAsync(ct).GetAsyncEnumerator();
        await using (var first = await ReadAsync(reader))
        {
            Assert.Equal(job, first.Job);
            clock.Tick();
            await client.Renewed.Task.WaitAsync(ct);
            await first.AbandonAsync(ct);
        }
        await using (var second = await ReadAsync(reader))
        {
            Assert.Equal(job, second.Job);
            await second.CompleteAsync(ct);
        }
        Assert.Null(client.Body);
        Assert.Equal(1, client.Created);
        Assert.Equal([120, 0], client.Updates);
        Assert.Equal(1, client.Deleted);
    }

    [Fact]
    public async Task ConcurrentSubmissionsWithSeparateHubsQueueOnlyOneRun()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = timeout.Token;
        await using var app = new FermataFactory();
        var storage = app.Services.GetRequiredService<IObjectStorage>();
        var sessions = app.Services.GetRequiredService<SessionStore>();
        var client = new InProcessQueue();
        var queue = new AzureStoragePipelineJobQueue(client, TimeProvider.System, NullLogger<AzureStoragePipelineJobQueue>.Instance);
        var gate = new StateGate();
        var first = new PipelineSubmission(queue, gate, new SseHub(), sessions, storage);
        var second = new PipelineSubmission(queue, gate, new SseHub(), sessions, storage);
        await sessions.SaveAsync(new() { Session = Session, State = JobState.Failed }, ct);
        var previous = Assert.IsType<SessionManifest>(await sessions.LoadAsync(Session, ct));
        var submissions = await Task.WhenAll(Record.ExceptionAsync(() => first.EnqueueAsync(previous, previous, ct)),
            Record.ExceptionAsync(() => second.EnqueueAsync(previous, previous, ct)));

        Assert.Single(submissions, error => error is null);
        Assert.Equal(409, Assert.IsType<WebError>(Assert.Single(submissions.OfType<Exception>())).Status);
        Assert.Equal(1, client.Sent);
        Assert.Equal(JobState.Uploaded, (await sessions.LoadAsync(Session, ct))?.State);
    }

    [Fact]
    public async Task ManifestProgressDoesNotOverwriteConcurrentVisibilityChange()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var app = new FermataFactory();
        using var client = await app.SignInAsync(Session.UserId, ct);
        await SetKeyAsync(client, "test-key", ct);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Audio.BeforeAlignment = async token =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(token);
        };

        var take = await UploadAsync(client, quick: false, ct);
        try
        {
            await started.Task.WaitAsync(ct);
            using var response = await client.PutAsJsonAsync($"/api/lessons/{take.Id}/visibility", new { visibility = "private" }, ct);
            response.EnsureSuccessStatusCode();
        }
        finally { release.TrySetResult(); }

        await EventsAsync(client, take, ct);
        var session = await app.Services.GetRequiredService<SessionStore>()
            .LoadAsync(new SessionRef(Session.TenantId, Session.UserId, take.Id), ct);
        Assert.Equal(JobState.Ready, session?.State);
        Assert.Equal(LessonVisibility.Private, session?.Sharing?.Visibility);
    }

    [Fact]
    public async Task LibraryUsesFreshHeartbeatWithoutLocalFeed()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = timeout.Token;
        await using var app = new FermataFactory();
        using var client = await app.SignInAsync(Session.UserId, ct);
        var storage = app.Services.GetRequiredService<IObjectStorage>();
        var store = app.Services.GetRequiredService<SessionStore>();
        foreach (var (id, age, state) in new[] { ("fresh", 5, JobState.Teaching), ("stale", 55, JobState.Teaching),
            ("ready", 5, JobState.Ready) })
        {
            var session = new SessionRef(Session.TenantId, Session.UserId, id);
            await store.SaveAsync(new() { Session = session, State = state }, ct);
            await storage.WriteJsonAsync(ProgressTracker.Key(session),
                new PipelineProgress(null, DateTimeOffset.UtcNow.AddSeconds(-age), false, 0, []), ct);
            Assert.False(app.Services.GetRequiredService<SseHub>().IsActive(session));
        }

        var library = await GetJsonAsync(client, "/api/lessons", ct);
        var live = library.GetProperty("items").EnumerateArray()
            .Where(item => item.GetProperty("is_live").GetBoolean()).Select(item => item.GetProperty("session_id").GetString());
        Assert.Equal("fresh", Assert.Single(live));
        Assert.Equal(1, library.GetProperty("active_count").GetInt32());
    }

    [Fact]
    public async Task EventsReplayAndPollProgressProducedOnAnotherReplica()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var app = new FermataFactory();
        using var client = await app.SignInAsync(Session.UserId, ct);
        var store = app.Services.GetRequiredService<SessionStore>();
        var workerHub = new SseHub();
        Assert.True(workerHub.Begin(Session));
        var worker = new ProgressTracker(app.Services.GetRequiredService<IObjectStorage>(), workerHub,
            new ChannelPipelineJobQueue(), TimeProvider.System, NullLogger<ProgressTracker>.Instance);
        var manifest = new SessionManifest { Session = Session, State = JobState.Analyzing };
        await store.SaveAsync(manifest, ct);
        await using var run = await worker.StartAsync(manifest, ct);
        await run.PublishAsync(Event("analyze", StageStatus.Running, "replayed"), ct);

        Assert.Null(app.Services.GetRequiredService<SseHub>().Subscribe(Session));
        using var response = await client.GetAsync($"/lessons/{Session.SessionId}/events", HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        Assert.Equal(": connected", await reader.ReadLineAsync(ct));
        Assert.Equal("", await reader.ReadLineAsync(ct));
        Assert.Equal("event: pipeline", await reader.ReadLineAsync(ct));
        Assert.Contains("\"message\":\"replayed\"", await reader.ReadLineAsync(ct));

        await run.PublishAsync(Event("analyze", StageStatus.Completed, "polled"), ct);
        await store.SaveAsync(manifest with { State = JobState.Ready }, ct);
        await run.PublishAsync(Event("ready", StageStatus.Completed, "durable terminal"), ct);
        var remaining = await reader.ReadToEndAsync(ct);
        Assert.DoesNotContain("replayed", remaining);
        Assert.Contains("\"message\":\"polled\"", remaining);
        Assert.Contains("\"message\":\"durable terminal\"", remaining);
        workerHub.Complete(Session);
    }

    private static PipelineEvent Event(string stage, StageStatus status, string message) =>
        new() { SessionId = Session.SessionId, Stage = stage, Status = status, Message = message };

    private static async Task<PipelineJobLease> ReadAsync(IAsyncEnumerator<PipelineJobLease> reader)
    {
        Assert.True(await reader.MoveNextAsync());
        return reader.Current;
    }

    private sealed class ManualPeriodicClock(TimeSpan interval) : TimeProvider
    {
        private Action? tick;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != interval || period != interval)
                return base.CreateTimer(callback, state, dueTime, period);
            tick = () => callback(state);
            return new ManualTimer(() => tick = null);
        }

        public void Tick() => Assert.IsType<Action>(tick)();

        private sealed class ManualTimer(Action dispose) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => dispose();
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class BlobLeaseHandler : HttpMessageHandler
    {
        public int Acquisitions { get; private set; }
        public int ContainersCreated { get; private set; }
        public int BlobsCreated { get; private set; }
        public int Releases { get; private set; }
        public TaskCompletionSource Renewed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private string? leaseId;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Put, request.Method);
            if (!request.Headers.TryGetValues("x-ms-lease-action", out var actions))
            {
                if (request.RequestUri!.Query == "?restype=container")
                    ContainersCreated++;
                else
                    BlobsCreated++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created));
            }

            var response = new HttpResponseMessage(HttpStatusCode.OK);
            switch (Assert.Single(actions))
            {
                case "acquire":
                    Assert.Equal("30", Assert.Single(request.Headers.GetValues("x-ms-lease-duration")));
                    Acquisitions++;
                    if (Acquisitions is 1 or 2)
                    {
                        var error = Acquisitions == 1 ? "BlobNotFound" : "LeaseAlreadyPresent";
                        response.StatusCode = Acquisitions == 1 ? HttpStatusCode.NotFound : HttpStatusCode.Conflict;
                        response.Headers.Add("x-ms-error-code", error);
                        response.Content = new StringContent($"<Error><Code>{error}</Code><Message>Test error</Message></Error>",
                            Encoding.UTF8, "application/xml");
                        break;
                    }
                    leaseId = Assert.Single(request.Headers.GetValues("x-ms-proposed-lease-id"));
                    response.StatusCode = HttpStatusCode.Created;
                    response.Headers.Add("x-ms-lease-id", leaseId);
                    break;
                case "renew":
                    Assert.Equal(leaseId, Assert.Single(request.Headers.GetValues("x-ms-lease-id")));
                    response.Headers.Add("x-ms-lease-id", leaseId);
                    Renewed.TrySetResult();
                    break;
                case "release":
                    Assert.Equal(leaseId, Assert.Single(request.Headers.GetValues("x-ms-lease-id")));
                    Releases++;
                    break;
                default: throw new InvalidOperationException("Unexpected blob lease action.");
            }
            return Task.FromResult(response);
        }
    }

    private sealed class InProcessQueue : QueueClient
    {
        public BinaryData? Body { get; private set; }
        public int Created { get; private set; }
        public int Sent { get; private set; }
        public int Deleted { get; private set; }
        public List<int> Updates { get; } = [];
        public TaskCompletionSource Renewed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int receipt;
        private bool visible;

        public override Task<Response> CreateIfNotExistsAsync(IDictionary<string, string> metadata, CancellationToken cancellationToken)
        {
            Created++;
            return Task.FromResult<Response>(null!);
        }

        public override Task<Response<SendReceipt>> SendMessageAsync(BinaryData message, TimeSpan? visibilityTimeout,
            TimeSpan? timeToLive, CancellationToken cancellationToken)
        {
            Assert.Equal(Timeout.InfiniteTimeSpan, timeToLive);
            Assert.Null(Body);
            Body = message;
            visible = true;
            Sent++;
            return Task.FromResult<Response<SendReceipt>>(null!);
        }

        public override Task<Response<QueueMessage>> ReceiveMessageAsync(TimeSpan? visibilityTimeout, CancellationToken cancellationToken)
        {
            Assert.Equal(TimeSpan.FromMinutes(2), visibilityTimeout);
            if (!visible || Body is null)
                return Task.FromResult(Response.FromValue<QueueMessage>(null!, null!));
            visible = false;
            var message = QueuesModelFactory.QueueMessage("message", (++receipt).ToString(), Body, 1, null, null, null);
            return Task.FromResult(Response.FromValue(message, null!));
        }

        public override Task<Response<UpdateReceipt>> UpdateMessageAsync(string messageId, string popReceipt, BinaryData message,
            TimeSpan visibilityTimeout, CancellationToken cancellationToken)
        {
            Assert.Equal("message", messageId);
            Assert.Equal(receipt.ToString(), popReceipt);
            Assert.Null(message);
            Updates.Add((int)visibilityTimeout.TotalSeconds);
            visible = visibilityTimeout == TimeSpan.Zero;
            if (!visible)
                Renewed.TrySetResult();
            return Task.FromResult(Response.FromValue(QueuesModelFactory.UpdateReceipt((++receipt).ToString(), default), null!));
        }

        public override Task<Response> DeleteMessageAsync(string messageId, string popReceipt, CancellationToken cancellationToken)
        {
            Assert.Equal("message", messageId);
            Assert.Equal(receipt.ToString(), popReceipt);
            Body = null;
            Deleted++;
            return Task.FromResult<Response>(null!);
        }
    }
}
