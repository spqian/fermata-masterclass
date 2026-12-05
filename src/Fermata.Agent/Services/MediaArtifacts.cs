using Fermata.Agent.Gemini;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Microsoft.Extensions.Options;

namespace Fermata.Agent.Services;

public sealed class MediaArtifacts(IObjectStorage storage, IGeminiClient gemini, IOptions<GeminiOptions> options)
{
    internal async Task<string?> FindVideoAsync(SessionManifest session, CancellationToken ct)
    {
        var artifacts = new ArtifactReader(storage, session);
        return await artifacts.FindAsync("artifacts/video_480p.mp4", ct, "video_preview")
            ?? await artifacts.FindAsync("artifacts/video.mp4", ct)
            ?? await artifacts.FindAsync("input/source_video", ct)
            ?? (session.SourceFilename is { Length: > 0 } source
                ? await artifacts.FindAsync($"input/{Path.GetFileName(source)}", ct) ??
                  await artifacts.FindAsync($"original/{Path.GetFileName(source)}", ct) : null);
    }

    internal async Task<string?> FindAudioAsync(SessionManifest session, CancellationToken ct)
    {
        var artifacts = new ArtifactReader(storage, session);
        return await artifacts.FindAsync("artifacts/audio_16k.wav", ct, "audio_16k")
            ?? await artifacts.FindAsync("artifacts/audio.wav", ct, "audio_wav")
            ?? await artifacts.FindAsync("artifacts/audio_22k.wav", ct, "audio_22k");
    }

    internal async Task<GeminiPart> UploadAsync(string key, string mime, string apiKey, CancellationToken ct)
    {
        using var work = CreateWorkspace();
        var path = work.PathFor("source" + Path.GetExtension(key));
        await storage.ReadToFileAsync(key, path, ct);
        return await UploadLocalAsync(path, mime, apiKey, ct);
    }

    internal async Task<GeminiPart> UploadLocalAsync(string path, string mime, string apiKey, CancellationToken ct)
    {
        var file = await gemini.UploadFileAsync(path, mime, apiKey, ct);
        return new GeminiPart { FileData = new(file.MimeType, file.Uri) };
    }

    internal MediaWorkspace CreateWorkspace() => new(options.Value.WorkingDirectory);
}

internal sealed class MediaWorkspace(string root) : IDisposable
{
    private readonly string directory = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;

    internal string PathFor(string file) => Path.Combine(directory, file);

    public void Dispose() => Directory.Delete(directory, recursive: true);
}
