using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Stores;
using Fermata.Web.Auth;
using Fermata.Web.Pipeline;

namespace Fermata.Web.Endpoints;

internal static class LessonEndpoints
{
    public static void MapLessons(this WebApplication app)
    {
        app.MapGet("/sessions/{id}", GetSessionAsync);
        var group = app.MapGroup("/lessons/{id}");
        group.MapGet("/player", (IWebHostEnvironment env) => WebHttp.Page(env, "player"));
        group.MapGet("/manifest", ManifestAsync);
        group.MapDelete("", DeleteAsync);
        group.MapGet("/comments", CommentsAsync);
        group.MapGet("/video", VideoAsync);
        group.MapGet("/score-page/{page:int:min(1)}", ScorePageAsync);
        MapArtifact(group, "/score-prep", ReferenceScore.Prep);
        MapArtifact(group, "/score-map", LessonArtifacts.ScoreMap);
        MapArtifact(group, "/intonation", LessonArtifacts.Intonation);
        MapArtifact(group, "/tool-calls", LessonArtifacts.ToolCalls);
        group.MapPost("/rerun", RerunAsync);
    }

    internal static async Task<SessionManifest> RequireAsync(SessionStore store, TenantContext tenant, string id, SessionKind kind,
        CancellationToken ct) => WebHttp.Found(await store.LoadAsync(tenant, id, ct) is { } s && s.Kind == kind ? s : null);

    internal static Task<MasterclassManifest?> PieceAsync(MasterclassStore pieces, TenantContext tenant, SessionManifest lesson,
        CancellationToken ct) => lesson.MasterclassId is { } id ? pieces.LoadAsync(tenant, id, ct) : Task.FromResult<MasterclassManifest?>(null);

    private static async Task<IResult> GetSessionAsync(string id, HttpContext http, SessionStore sessions, CancellationToken ct) =>
        Results.Ok(WebHttp.Found(await sessions.LoadAsync(http.Tenant(), id, ct)));

    private static async Task<IResult> ManifestAsync(string id, HttpContext http, SessionStore sessions, MasterclassStore pieces,
        CancellationToken ct)
    {
        var tenant = http.Tenant();
        var session = await RequireAsync(sessions, tenant, id, SessionKind.Lesson, ct);
        return Results.Ok(new { session, masterclass = await PieceAsync(pieces, tenant, session, ct) });
    }

    private static async Task<IResult> DeleteAsync(string id, HttpContext http, SessionStore sessions, MasterclassStore pieces,
        IStateGate gate, ProgressTracker progress, CancellationToken ct)
    {
        var tenant = http.Tenant();
        await using var lease = await gate.EnterAsync(UploadForms.Library(tenant), ct);
        var session = await RequireAsync(sessions, tenant, id, SessionKind.Lesson, ct);
        var drills = (await sessions.ListAsync(tenant, ct)).Where(s => s.Kind == SessionKind.Drill
            && s.Text("parent_session_id") == session.Session.SessionId).ToArray();
        if (await progress.IsBusyAsync([session, .. drills], ct))
            throw new WebError(409, "Wait for processing to finish before deleting this lesson.");
        var deleted = await sessions.DeleteAsync(session.Session, ct);
        foreach (var drill in drills)
            deleted += await sessions.DeleteAsync(drill.Session, ct);
        if (await PieceAsync(pieces, tenant, session, ct) is { } piece)
            await pieces.SaveAsync(piece with { Lessons = piece.Lessons.Where(s => s != session.Session.SessionId).ToArray() }, ct);
        return Results.Ok(new { session_id = session.Session.SessionId, objects_deleted = deleted });
    }

    internal static async Task<TeacherLessonOutput?> ReadCommentsAsync(SessionManifest session, IObjectStorage storage,
        CancellationToken ct) =>
        session.Artifacts.GetValueOrDefault(LessonArtifacts.Comments) is { } key && await storage.ExistsAsync(key, ct)
            ? await storage.ReadJsonAsync<TeacherLessonOutput>(key, ct) : null;

    private static async Task<IResult> CommentsAsync(string id, HttpContext http, SessionStore sessions, IObjectStorage storage,
        CancellationToken ct)
    {
        var session = await RequireAsync(sessions, http.Tenant(), id, SessionKind.Lesson, ct);
        return Results.Ok(await ReadCommentsAsync(session, storage, ct) ?? new TeacherLessonOutput { Summary = "", Lesson = new() });
    }

    private static async Task<IResult> VideoAsync(string id, HttpContext http, SessionStore sessions, IObjectStorage storage,
        CancellationToken ct)
    {
        var lesson = await RequireAsync(sessions, http.Tenant(), id, SessionKind.Lesson, ct);
        return await WebHttp.FileAsync(storage, lesson.Artifacts.GetValueOrDefault(LessonArtifacts.Preview), "video/mp4", ct);
    }

    private static async Task<IResult> ScorePageAsync(string id, int page, HttpContext http, SessionStore sessions, MasterclassStore pieces,
        IObjectStorage storage, CancellationToken ct)
    {
        var tenant = http.Tenant();
        var lesson = await RequireAsync(sessions, tenant, id, SessionKind.Lesson, ct);
        var piece = lesson.HasScore ? await PieceAsync(pieces, tenant, lesson, ct) : null;
        return await WebHttp.FileAsync(storage, piece is null ? null : ReferenceScore.Key(piece, ReferenceScore.Page(page)), "image/png", ct);
    }

    private static void MapArtifact(RouteGroupBuilder group, string route, string artifact) =>
        group.MapGet(route, async (string id, HttpContext http, SessionStore sessions, IObjectStorage storage, CancellationToken ct) =>
        {
            var lesson = await RequireAsync(sessions, http.Tenant(), id, SessionKind.Lesson, ct);
            return await WebHttp.JsonFileAsync(storage, lesson.Artifacts.GetValueOrDefault(artifact), ct);
        });

    private static async Task<IResult> RerunAsync(string id, HttpContext http, SessionStore sessions, PipelineSubmission pipeline,
        IStateGate gate, IGeminiKeyResolver keys, CancellationToken ct)
    {
        var tenant = http.Tenant();
        if (await keys.ResolveAsync(tenant.UserId, ct) is null)
            throw new WebError(402, "A Gemini key or sponsorship is required.");
        var lesson = await RequireAsync(sessions, tenant, id, SessionKind.Lesson, ct);
        await using var lease = await gate.EnterAsync(UploadForms.Library(tenant), ct);
        var metadata = lesson.Metadata.Where(a => !a.Key.EndsWith("_state", StringComparison.Ordinal)).ToDictionary();
        var query = http.Request.Query;
        LessonMeasureRange.Update(metadata,
            query.TryGetValue(LessonMeasureRange.First, out var first) ? first.ToString() : null,
            query.TryGetValue(LessonMeasureRange.Last, out var last) ? last.ToString() : null);
        var next = lesson with
        {
            Metadata = metadata,
            Artifacts = lesson.Artifacts.Where(a => a.Key == LessonArtifacts.Source).ToDictionary(), Errors = [], LlmUsage = []
        };
        await pipeline.EnqueueAsync(next, lesson, ct);
        return Results.Accepted($"/sessions/{lesson.Session.SessionId}", TakeEndpoints.TakeResponse(next));
    }
}
