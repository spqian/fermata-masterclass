using System.Text.Json;
using Fermata.Agent.Prompts;
using Fermata.Agent.Services;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;

namespace Fermata.Agent.Tools;

public sealed class WatchClipTool(IObjectStorage storage, IFfmpegRunner ffmpeg, MediaArtifacts media) : IAgentTool
{
    public string Name => "watch_clip";
    public GeminiToolDeclaration Declaration { get; } = ToolData.Declare("watch_clip",
        "Watch a short close-up 480p video clip (no more than 10 seconds) to verify motion or visible technique.",
        ToolData.WindowSchema);
    public bool IsEnabledFor(InstrumentProfile profile) => true;
    public bool IsAvailable(AgentToolContext context) => context.VideoKey is not null;

    public async Task<IReadOnlyList<GeminiPart>> ExecuteAsync(AgentToolContext context, JsonElement args, CancellationToken ct)
    {
        if (ToolData.Window(args, 10) is not { } window || context.VideoKey is not { } video)
            return ToolData.Error("Supply a 0.1–10 second window in an available recording.");
        using var work = media.CreateWorkspace();
        var source = work.PathFor("source" + Path.GetExtension(video));
        var cut = work.PathFor("cut.mp4");
        await storage.ReadToFileAsync(video, source, ct);
        var duration = await ffmpeg.ProbeDurationSecAsync(source, ct);
        var end = Math.Min(window.End, duration);
        if (end - window.Start < .1)
            return ToolData.Error("The clip starts after the end of the recording.");
        await ffmpeg.ExtractVideoClipAsync(source, cut, window.Start, end, ct);
        var clip = await EnsurePreviewAsync(video, cut, work, ct);
        var part = await media.UploadLocalAsync(clip, "video/mp4", context.ApiKey, ct);
        return [ToolData.Json(new { startSec = window.Start, endSec = end, height = 480 }), part];
    }

    private async Task<string> EnsurePreviewAsync(string key, string clip, MediaWorkspace work, CancellationToken ct)
    {
        if (Path.GetFileName(key) == "video_480p.mp4")
            return clip;
        var preview = work.PathFor("clip.mp4");
        await ffmpeg.TranscodePreviewVideoAsync(clip, preview, ct);
        return preview;
    }
}
