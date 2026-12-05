using Microsoft.Extensions.Options;
using Microsoft.ML.OnnxRuntime;

namespace Fermata.Audio.Onnx;

public sealed class OnnxModelRegistry(IOptions<AudioOptions> options) : IDisposable
{
    private readonly Dictionary<string, InferenceSession> sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly object gate = new();
    private bool disposed;

    public InferenceSession? Get(string fileName)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (sessions.TryGetValue(fileName, out var cached)) return cached;
            string path = Path.Combine(options.Value.ModelsDirectory, fileName);
            if (!File.Exists(path)) return null;
            return sessions[fileName] = new InferenceSession(path);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            foreach (var session in sessions.Values) session.Dispose();
            sessions.Clear();
        }
    }
}
