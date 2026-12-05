using System.Text.Json;
using Fermata.Agent.Gemini;
using Fermata.Agent.Prompts;
using Fermata.Agent.Tools;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Serialization;
using Fermata.Core.Storage;
using Microsoft.Extensions.Options;

namespace Fermata.Agent.Services;

public sealed class LessonTeacherService(IObjectStorage storage, IGeminiClient gemini, LessonContextLoader loader,
    LessonPromptBuilder prompts, AgentToolRegistry tools, IOptions<GeminiOptions> options) : ITeacherService
{
    public async Task<TeacherLessonOutput> TeachLessonAsync(SessionManifest session, MasterclassManifest? mc,
        string apiKey, CancellationToken ct, Action<string>? onProgress = null)
    {
        var context = await loader.LoadAsync(session, mc, apiKey, ct);
        var built = await prompts.BuildAsync(context, options.Value.TeacherModel, ct, onProgress);
        var result = await gemini.GenerateWithToolsAsync(built.Request, tools.DeclarationsFor(context),
            (call, token) => tools.ExecuteAsync(context, call, token), options.Value.TeacherToolLimit, apiKey, ct,
            onProgress is null ? null : (turn, names) => onProgress(DraftProgress(turn, names)));
        var raw = GeminiHttpClient.ResponseText(result.Response);
        await PersistAsync(session.Session, "llm/raw_teacher_response.json",
            new { text = raw, result.Response.FinishReason, usage = result.Usage }, ct);
        await PersistAsync(session.Session, "analysis/teach_tool_calls.json", result.ToolCalls, ct);
        var (lesson, usage) = await FinalizeLessonAsync(context, built, raw, result, apiKey, ct, onProgress);
        onProgress?.Invoke("Finalizing lesson notes…");
        var enriched = Enrich(context, lesson, usage);
        await PersistAsync(session.Session, "lesson/comments_enriched.json", enriched, ct);
        return enriched;
    }

    private async Task<(TeacherLessonOutput Lesson, IReadOnlyList<LlmUsageRecord> Usage)> FinalizeLessonAsync(
        AgentToolContext context, BuiltLessonPrompt built, string raw, GeminiToolLoopResult draft, string apiKey,
        CancellationToken ct, Action<string>? onProgress)
    {
        var usage = draft.Usage.ToList();
        var reviewModel = options.Value.TeacherReviewModel;
        if (string.IsNullOrWhiteSpace(reviewModel)
            || string.Equals(reviewModel, options.Value.TeacherModel, StringComparison.OrdinalIgnoreCase))
            return (DeserializeDraft(raw), usage);
        onProgress?.Invoke("Final audio review…");
        var reviewRequest = await prompts.BuildReviewAsync(context, built, raw, draft.ToolCalls, reviewModel, ct);
        var (reviewed, reviewUsage) = await gemini.GenerateJsonAsync<TeacherLessonOutput>(reviewRequest, apiKey, ct);
        if (reviewUsage is not null)
            usage.Add(reviewUsage);
        await PersistAsync(context.Session.Session, "llm/raw_teacher_review_response.json",
            new { model = reviewModel, lesson = reviewed, usage = reviewUsage }, ct);
        return (reviewed, usage);
    }

    private static string DraftProgress(int turn, IReadOnlyList<string> names) => names.Count == 0
        ? $"Listening & drafting notes · turn {turn}"
        : $"Checking {string.Join(" & ", names.Select(FriendlyToolName).Distinct())} · turn {turn}";

    private static string FriendlyToolName(string name) => name switch
    {
        "read_score" => "score",
        "inspect_bar" => "rhythm",
        "inspect_note" => "intonation",
        "inspect_chord" => "voicing",
        "measure_dynamics" => "dynamics",
        "measure_trill" => "trill",
        "watch_clip" => "performance clip",
        _ => "lesson evidence"
    };

    private static TeacherLessonOutput DeserializeDraft(string raw) =>
        JsonBlockExtractor.Extract(raw).Deserialize<TeacherLessonOutput>(FermataJson.Options)
        ?? throw new JsonException("Gemini did not return a lesson.");

    private Task PersistAsync<T>(SessionRef reference, string path, T value, CancellationToken ct) =>
        storage.WriteJsonAsync(StorageKeys.SessionArtifact(reference, path), value, ct);

    private static TeacherLessonOutput Enrich(AgentToolContext context, TeacherLessonOutput lesson,
        IReadOnlyList<LlmUsageRecord> usage)
    {
        var trustedTimes = context.Grounded
            ? context.ScoreMap?.Bars.Where(bar => bar.StartSec is not null)
                .Select(bar => new MeasureTimestamp(bar.Measure, bar.StartSec!.Value, bar.EndSec)).ToArray()
                ?? context.Alignment?.MeasureTimestamps ?? []
            : [];
        var byMeasure = trustedTimes.ToLookup(bar => bar.Measure);
        var comments = lesson.Comments.Select(comment => EnrichComment(comment, context.Grounded, byMeasure)).ToArray();
        var metadata = new Dictionary<string, JsonElement>(lesson.Metadata ?? new Dictionary<string, JsonElement>())
        {
            ["mode"] = JsonSerializer.SerializeToElement(context.Grounded ? "grounded" : "quick_take"),
            ["llm_usage"] = JsonSerializer.SerializeToElement(usage, FermataJson.Options)
        };
        return lesson with
        {
            PlayedMeasures = context.Grounded ? context.ScoreMap?.PlayedMeasures ?? lesson.PlayedMeasures : [],
            MeasureTimestamps = trustedTimes, Comments = comments, Metadata = metadata
        };
    }

    private static TeacherComment EnrichComment(TeacherComment comment, bool grounded, ILookup<int, MeasureTimestamp> timestamps)
    {
        if (!grounded)
            return comment with { Measure = null, Beat = null, References = [], EvidenceRef = null };
        var time = comment.Measure is { } measure ? timestamps[measure].FirstOrDefault() : null;
        return comment with { Start = comment.Start ?? time?.Start, End = comment.End ?? time?.End };
    }
}
