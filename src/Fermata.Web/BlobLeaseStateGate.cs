using System.Security.Cryptography;
using System.Text;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Specialized;

namespace Fermata.Web;

internal sealed class BlobLeaseStateGate(BlobContainerClient container, TimeProvider time,
    ILogger<BlobLeaseStateGate> logger) : IStateGate
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RenewInterval = TimeSpan.FromSeconds(15);

    public async Task<IAsyncDisposable> EnterAsync(string key, CancellationToken ct)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToUpperInvariant())));
        var blob = container.GetBlobClient($"{hash}.lock");
        var client = blob.GetBlobLeaseClient(Guid.NewGuid().ToString());
        var backoffMs = 100;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await client.AcquireAsync(LeaseDuration, cancellationToken: ct);
                return new Lease(client, time, logger);
            }
            catch (RequestFailedException ex) when (ex.Status == 404 && ex.ErrorCode is "BlobNotFound" or "ContainerNotFound")
            {
                await container.CreateIfNotExistsAsync(cancellationToken: ct);
                try
                {
                    await blob.UploadAsync(BinaryData.FromString(""), overwrite: false, cancellationToken: ct);
                }
                catch (RequestFailedException conflict) when (conflict.Status is 409 or 412 &&
                    conflict.ErrorCode is "BlobAlreadyExists" or "ConditionNotMet" or "LeaseIdMissing") { }
            }
            catch (RequestFailedException ex) when (ex.Status == 409 && ex.ErrorCode == "LeaseAlreadyPresent")
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(backoffMs / 2, backoffMs)), time, ct);
                backoffMs = Math.Min(backoffMs * 2, 1000);
            }
        }
    }

    private sealed class Lease : IRevocableStateLease
    {
        private readonly BlobLeaseClient client;
        private readonly CancellationTokenSource stop = new();
        private readonly CancellationTokenSource lost = new();
        private readonly Task renewal;
        private int disposed;

        public CancellationToken Lost => lost.Token;

        public Lease(BlobLeaseClient client, TimeProvider time, ILogger logger)
        {
            this.client = client;
            renewal = RenewAsync(time, logger);
        }

        private async Task RenewAsync(TimeProvider time, ILogger logger)
        {
            using var timer = new PeriodicTimer(RenewInterval, time);
            try
            {
                while (await timer.WaitForNextTickAsync(stop.Token))
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10), time);
                    using var renew = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, deadline.Token);
                    await client.RenewAsync(cancellationToken: renew.Token);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.LogError(ex, "Could not renew mutation lease for {LockBlob}.", client.Uri);
                await lost.CancelAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;
            using (stop)
            using (lost)
            {
                await stop.CancelAsync();
                try { await renewal; }
                finally { await client.ReleaseAsync(); }
            }
        }
    }
}
