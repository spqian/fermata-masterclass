using System.Text.Json;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Serialization;
using Fermata.Core.Stores;
using Fermata.Web.Auth;
using Fermata.Web.Pipeline;

namespace Fermata.Web.Endpoints;

internal static class TakeEndpoints
{
    public static void MapTakes(this WebApplication app)
    {
        app.MapPost("/api/takes", UploadAsync);
        app.MapGet("/api/sessions/{id}/events", EventsAsync);
        app.MapGet("/lessons/{id}/events", EventsAsync);
        var group = app.MapGroup("/masterclasses");
        group.MapGet("", ListAsync);
        group.MapGet("/{id}", PieceAsync);
        group.MapDelete("/{id}", DeleteAsync);
        group.MapGet("/{id}/lessons", LessonsAsync);
        group.MapGet("/{id}/score-prep", ScorePrepAsync);
        group.MapGet("/{id}/score-page/{page:int:min(1)}", ScorePageAsync);
    }

    private static async Task<IResult> UploadAsync(HttpContext http, TakeUpload upload, IGeminiKeyResolver keys, CancellationToken ct)
    {
        var tenant = http.Tenant();
        if (await keys.ResolveAsync(tenant.UserId, ct) is null)
            throw new WebError(402, "Add a Gemini key or redeem a sponsorship in Settings.");
        var session = await upload.SubmitAsync(tenant, await UploadForms.ReadAsync(http.Request, ct), ct);
        return Results.Accepted($"/sessions/{session.Session.SessionId}", TakeResponse(session));
    }

    internal static object TakeResponse(SessionManifest session) => new
    {
        masterclass_id = session.MasterclassId, session_id = session.Session.SessionId,
        events_url = $"/api/sessions/{session.Session.SessionId}/events", player_url = $"/lessons/{session.Session.SessionId}/player"
    };

    private static async Task EventsAsync(string id, HttpContext http, SessionStore sessions, SseHub hub,
        ProgressTracker progress, TimeProvider time, CancellationToken ct)
    {
        var tenant = http.Tenant();
        var session = WebHttp.Found(await sessions.LoadAsync(tenant, id, ct));
        using var subscription = hub.Subscribe(session.Session);
        WebHttp.StartSse(http.Response);
        if (subscription is null)
        {
            await StreamDurableAsync(http.Response, session, sessions, progress, time, ct);
            return;
        }
        await http.Response.WriteAsync(": connected\n\n", ct);
        await foreach (var item in subscription.ReadAllAsync(ct))
            await WebHttp.SendSseAsync(http.Response, "pipeline", item, ct);
    }

    private static async Task StreamDurableAsync(HttpResponse response, SessionManifest initial, SessionStore sessions,
        ProgressTracker progress, TimeProvider time, CancellationToken ct)
    {
        await response.WriteAsync(": connected\n\n", ct);
        await response.Body.FlushAsync(ct);
        var session = initial;
        var runId = session.Text(PipelineJob.RunIdKey);
        var keepalive = time.GetUtcNow();
        long sent = 0;
        var terminalSeen = false;
        while (true)
        {
            var snapshot = await progress.ReadAsync(session, ct);
            if (snapshot is not null)
            {
                var first = snapshot.EventCount - snapshot.Events.Count;
                foreach (var item in snapshot.Events.Skip((int)Math.Clamp(sent - first, 0, snapshot.Events.Count)))
                    await WebHttp.SendSseAsync(response, "pipeline", item, ct);
                sent = Math.Max(sent, snapshot.EventCount);
                if (snapshot.Completed)
                    return;
            }
            if (PipelineJob.IsTerminal(session.State))
            {
                if (terminalSeen || snapshot is null)
                {
                    await ReplayAsync(response, session, sent == 0, ct);
                    return;
                }
                // The manifest can become terminal one poll before the durable terminal event.
                terminalSeen = true;
            }
            if (time.GetUtcNow() - keepalive >= TimeSpan.FromSeconds(15))
            {
                await response.WriteAsync(": heartbeat\n\n", ct);
                await response.Body.FlushAsync(ct);
                keepalive = time.GetUtcNow();
            }
            await Task.Delay(TimeSpan.FromSeconds(1), time, ct);
            var latest = await sessions.LoadAsync(session.Session, ct);
            if (latest is null)
                return;
            session = latest;
            if (session.Text(PipelineJob.RunIdKey) != runId)
            {
                runId = session.Text(PipelineJob.RunIdKey);
                sent = 0;
                terminalSeen = false;
            }
        }
    }

    private static async Task ReplayAsync(HttpResponse response, SessionManifest session, bool includeStages, CancellationToken ct)
    {
        var id = session.Session.SessionId;
        if (includeStages)
            foreach (var (key, value) in session.Metadata.Where(pair => pair.Key.EndsWith("_state", StringComparison.Ordinal) && pair.Key != "ready_state"))
                await WebHttp.SendSseAsync(response, "pipeline", new PipelineEvent
                {
                    SessionId = id, Stage = key[..^6], Status = value.Deserialize<StageStatus>(FermataJson.Options)
                }, ct);
        var status = session.State switch
        {
            JobState.Ready => StageStatus.Completed, JobState.Failed => StageStatus.Failed,
            JobState.Cancelled => StageStatus.Cancelled, _ => StageStatus.Failed
        };
        await WebHttp.SendSseAsync(response, "pipeline", new PipelineEvent
        {
            SessionId = id, Stage = "ready", Status = status, Error = session.Errors.LastOrDefault(),
            Message = status == StageStatus.Failed ? "Processing is no longer active. Run the lesson again." : null
        }, ct);
    }

    private static async Task<IResult> ListAsync(HttpContext http, MasterclassStore pieces, CancellationToken ct) =>
        Results.Ok(await pieces.ListAsync(http.Tenant(), ct));

    private static async Task<IResult> PieceAsync(string id, HttpContext http, MasterclassStore pieces, CancellationToken ct) =>
        Results.Ok(WebHttp.Found(await pieces.LoadAsync(http.Tenant(), id, ct)));

    private static async Task<IResult> LessonsAsync(string id, HttpContext http, MasterclassStore pieces, SessionStore sessions,
        CancellationToken ct)
    {
        var tenant = http.Tenant();
        var piece = WebHttp.Found(await pieces.LoadAsync(tenant, id, ct));
        var entries = await sessions.ListAsync(tenant, ct);
        return Results.Ok(entries.Where(s => s.Kind == SessionKind.Lesson && s.MasterclassId == piece.Masterclass.MasterclassId));
    }

    private static async Task<IResult> DeleteAsync(string id, HttpContext http, MasterclassStore pieces, SessionStore sessions,
        ProgressTracker progress, IStateGate gate, CancellationToken ct)
    {
        var tenant = http.Tenant();
        await using var lease = await gate.EnterAsync(UploadForms.Library(tenant), ct);
        var piece = WebHttp.Found(await pieces.LoadAsync(tenant, id, ct));
        var children = (await sessions.ListAsync(tenant, ct)).Where(s => s.MasterclassId == piece.Masterclass.MasterclassId).ToArray();
        if (await progress.IsBusyAsync(children, ct))
            throw new WebError(409, "Wait for this piece's recordings to finish processing.");
        var deleted = 0;
        foreach (var child in children)
            deleted += await sessions.DeleteAsync(child.Session, ct);
        deleted += await pieces.DeleteAsync(piece.Masterclass, ct);
        return Results.Ok(new { masterclass_id = id, sessions_deleted = children.Length, objects_deleted = deleted });
    }

    private static async Task<IResult> ScorePrepAsync(string id, HttpContext http, MasterclassStore pieces, IObjectStorage storage,
        CancellationToken ct)
    {
        var piece = WebHttp.Found(await pieces.LoadAsync(http.Tenant(), id, ct));
        return await WebHttp.JsonFileAsync(storage, ReferenceScore.Key(piece, ReferenceScore.Prep), ct);
    }

    private static async Task<IResult> ScorePageAsync(string id, int page, HttpContext http, MasterclassStore pieces,
        IObjectStorage storage, CancellationToken ct)
    {
        var piece = WebHttp.Found(await pieces.LoadAsync(http.Tenant(), id, ct));
        return await WebHttp.FileAsync(storage, ReferenceScore.Key(piece, ReferenceScore.Page(page)), "image/png", ct);
    }
}
