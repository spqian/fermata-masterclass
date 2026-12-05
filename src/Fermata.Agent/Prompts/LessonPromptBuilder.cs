using Fermata.Agent.Services;
using Fermata.Agent.Tools;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;

namespace Fermata.Agent.Prompts;

public sealed class LessonPromptBuilder(IObjectStorage storage, MediaArtifacts media, EvidenceDigestBuilder digest,
    PriorTakeContinuityBuilder continuity)
{
    internal const string LessonFormat = """
        Return exactly one JSON object with summary, lesson and comments; no prose outside the object. Use snake_case.
        Include repertoire if known, played_measures (integer list), measure_timestamps (measure, start, end in seconds)
        only when mapped, and progress_notes (string, "" if no comparable earlier take).
        lesson: artistic_summary, what_works (strings), areas_to_develop (focus, priority as "high"/"medium"/"low", exercise),
        this_week_practice (strings), next_take (one concrete goal).
        comments: objects with unique stable id, category, summary, text, start/end (seconds from the beginning),
        optional measure/beat, provenance (strings naming evidence), and references (measure, beat, note_id when verified).
        Omit uncertain anchors. Balance successes and actionable changes; never invent visual, numerical, or notation evidence.
        """;

    internal async Task<BuiltLessonPrompt> BuildAsync(AgentToolContext context, string model, CancellationToken ct,
        Action<string>? onProgress = null)
    {
        ILessonPromptStrategy strategy = context.Grounded
            ? new GroundedLessonPrompt(storage, digest)
            : new QuickTakePrompt();
        var videoKey = context.VideoKey ?? throw new InvalidDataException("This lesson has no video recording.");
        var prior = await continuity.BuildAsync(context.Session, context.Masterclass, ct);
        var source = await strategy.BuildAsync(context, ct);
        onProgress?.Invoke("Uploading performance media…");
        var video = await media.UploadAsync(videoKey, "video/mp4", context.ApiKey, ct);
        var briefing = $"""
            ## Recording briefing
            Repertoire: {context.Session.Repertoire ?? context.Masterclass?.PieceName ?? "unspecified"}
            Movement: {context.Session.Movement ?? context.Masterclass?.Movement ?? "unspecified"}
            Student notes: {context.Session.Notes ?? "(none)"}
            {prior}
            """;
        var request = new GeminiRequest
        {
            Model = model, SystemInstruction = $"{context.Profile.BuildInstruction(context.Grounded)}\n{source.Instruction}\n{LessonFormat}",
            Turns = [new("user", [new() { Text = briefing }, .. source.Evidence, new() { Text = "Performance video:" }, video])]
        };
        return new(request, video, briefing, source.Evidence.FirstOrDefault()?.Text);
    }

    internal async Task<GeminiRequest> BuildReviewAsync(AgentToolContext context, BuiltLessonPrompt draftPrompt,
        string draftJson, IReadOnlyList<ToolCallAudit> toolCalls, string reviewModel, CancellationToken ct)
    {
        var audio = context.AudioKey is { } audioKey
            ? await media.UploadAsync(audioKey, "audio/wav", context.ApiKey, ct)
            : draftPrompt.MediaPart;
        var modeNote = context.Grounded
            ? "Grounded review: preserve verified bar/beat/note anchors; do not invent new score or measurement claims not in the evidence or tool audit."
            : "Quick Take review: keep score anchors absent and played_measures/measure_timestamps empty; do not invent bar numbers or cent measurements.";
        var toolSummary = toolCalls.Count == 0 ? "Tools used in draft: none."
            : $"Tools used in draft: {string.Join(", ", toolCalls.Select(call => $"{call.Name}({call.Arguments})"))}.";
        var parts = new List<GeminiPart> { new() { Text = draftPrompt.Briefing } };
        if (!string.IsNullOrWhiteSpace(draftPrompt.EvidenceText))
            parts.Add(new() { Text = draftPrompt.EvidenceText });
        parts.AddRange([
            new() { Text = toolSummary },
            new() { Text = $"## Draft lesson to review\n{draftJson}" },
            new() { Text = "Performance audio for honest critical listening:" },
            audio
        ]);
        return new()
        {
            Model = reviewModel,
            SystemInstruction = $"""
                {context.Profile.BuildInstruction(context.Grounded)}
                You are performing a single-pass final masterclass review of a draft lesson. Listen carefully to the performance audio,
                verify that the musical diagnosis and priorities honestly match what you hear, sharpen artistic insight and practice exercises,
                and remove any weak, redundant, or unsupported claims. Ensure the entire response reads in natural conservatory teacher voice,
                translating technical measurements into musical terms and stripping any mention of internal tools, checks, or limits. {modeNote}
                {LessonFormat}
                """,
            Turns = [new("user", parts)]
        };
    }
}

internal sealed record BuiltLessonPrompt(GeminiRequest Request, GeminiPart MediaPart, string Briefing, string? EvidenceText);

internal sealed record LessonPrompt(string Instruction, IReadOnlyList<GeminiPart> Evidence);

internal interface ILessonPromptStrategy
{
    Task<LessonPrompt> BuildAsync(AgentToolContext context, CancellationToken ct);
}

internal sealed class QuickTakePrompt : ILessonPromptStrategy
{
    public Task<LessonPrompt> BuildAsync(AgentToolContext context, CancellationToken ct) => Task.FromResult(new LessonPrompt("""
        Quick Take (video-only): coach naturally by ear and eye, letting the student know gently that you are listening without the score in front of you.
        Judge audible and visible performance at approximate video times only.
        Do not identify written notes, bar numbers or score markings; leave score anchors absent and played_measures and measure_timestamps empty.
        Do not claim exact offsets, frequencies, cents, tempo or measured loudness. Prior feedback is context, not evidence about this recording.
        """, []));
}

internal sealed class GroundedLessonPrompt(IObjectStorage storage, EvidenceDigestBuilder digest) : ILessonPromptStrategy
{
    public async Task<LessonPrompt> BuildAsync(AgentToolContext context, CancellationToken ct)
    {
        var text = digest.Build(context.Intonation, context.Rhythm, context.Voicing, context.VerifiedScore, context.ScoreMap);
        var parts = new List<GeminiPart> { new() { Text = text } };
        var page = await FirstPageAsync(context, ct);
        if (page is not null)
            parts.AddRange([new() { Text = "Score overview for orientation only. Use read_score for specific notation." }, page]);
        return new("Grounded Score+Video: compare what was performed with the uploaded score only where the notation "
            + "and alignment support it. If score evidence is missing, describe the performance without asserting written facts.", parts);
    }

    private async Task<GeminiPart?> FirstPageAsync(AgentToolContext context, CancellationToken ct)
    {
        if (context.Masterclass is not { } masterclass || context.ScorePrep is not { PageKeys.Count: > 0 } prep)
            return null;
        var pageNumber = context.ScoreMap?.Bars.FirstOrDefault(bar => bar.Page.HasValue)?.Page ?? prep.FirstMusicPage ?? 1;
        var index = Math.Clamp(pageNumber - 1, 0, prep.PageKeys.Count - 1);
        var path = prep.PageKeys[index];
        var key = path.StartsWith(StorageKeys.MasterclassPrefix(masterclass.Masterclass), StringComparison.Ordinal)
            ? path : StorageKeys.MasterclassArtifact(masterclass.Masterclass, path);
        return await storage.ExistsAsync(key, ct)
            ? new() { InlineData = new("image/png", await storage.ReadBytesAsync(key, ct)) } : null;
    }
}
