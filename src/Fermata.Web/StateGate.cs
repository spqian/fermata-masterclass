namespace Fermata.Web;

internal interface IStateGate
{
    Task<IAsyncDisposable> EnterAsync(string key, CancellationToken ct);
}

internal interface IRevocableStateLease : IAsyncDisposable
{
    CancellationToken Lost { get; }
}

internal sealed class StateGate : IStateGate
{
    private readonly SemaphoreSlim[] stripes = NewStripes();
    // Submission can acquire a session lock while holding a library lock.
    private readonly SemaphoreSlim[] sessionStripes = NewStripes();
    private readonly SemaphoreSlim[] pipelineStripes = NewStripes();

    private static SemaphoreSlim[] NewStripes() =>
        Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1)).ToArray();

    public async Task<IAsyncDisposable> EnterAsync(string key, CancellationToken ct)
    {
        var pool = key.StartsWith("session:", StringComparison.OrdinalIgnoreCase) ? sessionStripes
            : key.StartsWith("pipeline:", StringComparison.OrdinalIgnoreCase) ? pipelineStripes : stripes;
        var gate = pool[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(key) % (uint)pool.Length];
        await gate.WaitAsync(ct);
        return new Lease(gate);
    }

    private sealed class Lease(SemaphoreSlim gate) : IAsyncDisposable
    {
        private SemaphoreSlim? held = gate;

        public ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref held, null)?.Release();
            return ValueTask.CompletedTask;
        }
    }
}
