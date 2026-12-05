using Fermata.Core.Models;
using Fermata.Core.Stores;
using Fermata.Web.Contracts;
using Fermata.Web.Pipeline;

namespace Fermata.Web.Endpoints;

internal static class LibraryEndpoints
{
    public static void MapLibrary(this WebApplication app)
    {
        app.MapGet("/api/lessons", ListAsync);
        app.MapGet("/new", (IWebHostEnvironment env) => WebHttp.Page(env, "new"));
    }

    private static async Task<IResult> ListAsync(HttpContext http, SessionStore sessions, SseHub hub,
        string? q, string? state, string? instrument, CancellationToken ct)
    {
        var tenant = http.Tenant();
        var search = q?.Trim();
        var filter = state?.Trim().ToLowerInvariant();
        var instrumentFilter = instrument?.Trim();
        if (filter is not (null or "" or "all" or "processing" or "ready" or "failed"))
            throw new WebError(400, "Choose all, processing, ready or failed.");

        var lessons = (await sessions.ListAsync(tenant, ct))
            .Where(session => session.Kind == SessionKind.Lesson)
            .OrderByDescending(session => session.CreatedAt);
        var totalCount = 0;
        var activeCount = 0;
        var items = new List<LessonLibraryItem>();
        foreach (var listed in lessons)
        {
            var session = listed;
            var live = hub.IsActive(session.Session);
            if (!live && session.State is not (JobState.Ready or JobState.Failed or JobState.Cancelled))
            {
                // The worker persists its terminal state before removing the live feed.
                var latest = await sessions.LoadAsync(session.Session, ct);
                if (latest is null)
                    continue;
                session = latest;
                live = hub.IsActive(session.Session);
            }
            totalCount++;
            if (live)
                activeCount++;

            var lessonInstrument = session.Instrument ?? session.InstrumentProfile;
            if ((!string.IsNullOrEmpty(search) && !Matches(session, lessonInstrument, search))
                || (!string.IsNullOrEmpty(instrumentFilter) &&
                    !string.Equals(lessonInstrument, instrumentFilter, StringComparison.OrdinalIgnoreCase)))
                continue;

            var progress = LessonProgressSnapshot.From(session, live);
            if (filter is not (null or "" or "all") && filter != progress.StatusBucket)
                continue;

            var id = session.Session.SessionId;
            items.Add(new(id, session.MasterclassId, session.Repertoire, session.Movement, lessonInstrument,
                session.HasScore, session.State, progress.StatusBucket, live, progress.ProgressPercent,
                progress.CurrentStage, progress.CurrentStageLabel, progress.ErrorMessage, session.CreatedAt,
                session.UpdatedAt, $"/lessons/{id}/player", $"/api/sessions/{id}/events",
                session.Sharing?.Visibility ?? LessonVisibility.Private, CommunityEndpoints.ShareUrl(session.Sharing)));
        }
        return Results.Ok(new LessonLibraryResponse(totalCount, activeCount, items));
    }

    private static bool Matches(SessionManifest session, string? instrument, string search) =>
        Contains(session.Repertoire, search) || Contains(session.Movement, search)
        || Contains(instrument, search) || Contains(session.Notes, search);

    private static bool Contains(string? value, string search) =>
        value?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;
}
