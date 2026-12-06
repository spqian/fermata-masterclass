using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Stores;
using Fermata.Web.Auth;
using Fermata.Web.Pipeline;

namespace Fermata.Web.Endpoints;

internal static class DrillEndpoints
{
    public static void MapDrills(this WebApplication app)
    {
        app.MapPost("/lessons/{id}/comments/{commentId}/practice-clip", UploadAsync);
        var group = app.MapGroup("/drills/{id}");
        group.MapGet("", GetAsync);
        group.MapGet("/status", StatusAsync);
        group.MapGet("/audio", AudioAsync);
        group.MapGet("/page", (IWebHostEnvironment env) => WebHttp.Page(env, "drill"));
        group.MapDelete("", DeleteAsync);
    }

    private static async Task<IResult> UploadAsync(string id, string commentId, HttpContext http, SessionStore sessions,
        IObjectStorage storage, PipelineSubmission pipeline, IStateGate gate, IGeminiKeyResolver keys, CancellationToken ct)
    {
        var tenant = http.Tenant();
        if (await keys.ResolveAsync(tenant.UserId, ct) is null)
            throw new WebError(402, "A Gemini key or sponsorship is required.");
        var form = await UploadForms.ReadAsync(http.Request, ct);
        var file = UploadForms.File(form, "file", "audio", "video");
        await using var lease = await gate.EnterAsync(UploadForms.Library(tenant), ct);
        var lesson = await LessonEndpoints.RequireAsync(sessions, tenant, id, SessionKind.Lesson, ct);
        var comments = await LessonEndpoints.ReadCommentsAsync(lesson, storage, ct);
        var comment = WebHttp.Found(comments?.Comments.FirstOrDefault(c => c.Id == commentId));
        var drill = NewDrill(lesson, comment, UploadForms.Field(form, "notes", 4000));
        try
        {
            drill = await pipeline.UploadAsync(drill, file, ct);
            await pipeline.EnqueueAsync(drill, null, ct);
        }
        catch
        {
            await sessions.DeleteAsync(drill.Session, CancellationToken.None);
            throw;
        }
        var drillId = drill.Session.SessionId;
        return Results.Accepted($"/drills/{drillId}", new
        {
            session_id = drillId, drill_session_id = drillId, page_url = $"/drills/{drillId}/page",
            events_url = $"/api/sessions/{drillId}/events", status_url = $"/drills/{drillId}/status"
        });
    }

    private static SessionManifest NewDrill(SessionManifest lesson, TeacherComment comment, string? notes) => new()
    {
        Session = new(lesson.Session.TenantId, lesson.Session.UserId, Guid.NewGuid().ToString("N")), Kind = SessionKind.Drill,
        MasterclassId = lesson.MasterclassId, Repertoire = lesson.Repertoire, InstrumentProfile = lesson.InstrumentProfile, Notes = notes,
        Metadata = new Dictionary<string, JsonElement>
        {
            ["parent_session_id"] = WebHttp.Json(lesson.Session.SessionId), ["parent_comment_id"] = WebHttp.Json(comment.Id),
            ["parent_conversation_id"] = WebHttp.Json(DrillThread(comment.Id)),
            ["drill_instruction"] = WebHttp.Json(comment.Text)
        }
    };

    private static string DrillThread(string commentId) =>
        $"cmt_{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(commentId)))}";

    private static async Task<IResult> GetAsync(string id, HttpContext http, SessionStore sessions, IObjectStorage storage,
        CancellationToken ct)
    {
        var drill = await LessonEndpoints.RequireAsync(sessions, http.Tenant(), id, SessionKind.Drill, ct);
        var key = drill.Artifacts.GetValueOrDefault(LessonArtifacts.DrillFeedback);
        var result = key is null ? default : await storage.ReadJsonAsync<JsonElement>(key, ct);
        return Results.Ok(new { session = drill, feedback = result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("feedback", out var text) ? text.GetString() : null });
    }

    private static async Task<IResult> StatusAsync(string id, HttpContext http, SessionStore sessions, CancellationToken ct)
    {
        var drill = await LessonEndpoints.RequireAsync(sessions, http.Tenant(), id, SessionKind.Drill, ct);
        return Results.Ok(new { session_id = drill.Session.SessionId, drill.State, drill.Errors });
    }

    private static async Task<IResult> AudioAsync(string id, HttpContext http, SessionStore sessions, IObjectStorage storage,
        CancellationToken ct)
    {
        var drill = await LessonEndpoints.RequireAsync(sessions, http.Tenant(), id, SessionKind.Drill, ct);
        return await WebHttp.FileAsync(storage, drill.Artifacts.GetValueOrDefault(LessonArtifacts.Audio16), "audio/wav", ct);
    }

    private static async Task<IResult> DeleteAsync(string id, HttpContext http, SessionStore sessions, ProgressTracker progress,
        IStateGate gate, CancellationToken ct)
    {
        var tenant = http.Tenant();
        await using var lease = await gate.EnterAsync(UploadForms.Library(tenant), ct);
        var drill = await LessonEndpoints.RequireAsync(sessions, tenant, id, SessionKind.Drill, ct);
        if (await progress.IsBusyAsync([drill], ct))
            throw new WebError(409, "Wait for the drill to finish processing.");
        await sessions.DeleteAsync(drill.Session, ct);
        return Results.NoContent();
    }
}
