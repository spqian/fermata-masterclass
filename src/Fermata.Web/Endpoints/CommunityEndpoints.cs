using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Stores;
using Fermata.Web.Auth;
using Fermata.Web.Pipeline;

namespace Fermata.Web.Endpoints;

public sealed record PublicLessonView(string ShareToken, string OwnerDisplayName, string SessionId, string PieceName,
    string? Movement, string? Instrument, bool HasScore, LessonVisibility Visibility, string SummarySnippet,
    DateTimeOffset PublishedAt, int PeerCommentCount);

public sealed record LessonVisibilityView(LessonVisibility Visibility,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ShareToken,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ShareUrl);

public sealed record PublicTeacherComment(string Id, double? Start, double? End, string Category, string? CommentType,
    string? Valence, string? Severity, string Summary, string Text, int? Measure, double? Beat,
    IReadOnlyList<CommentReference> References);

public sealed record PublicLessonTakeaway(string? ArtisticSummary, IReadOnlyList<string> WhatWorks,
    IReadOnlyList<AreaToDevelop> AreasToDevelop, IReadOnlyList<string> ThisWeekPractice, string? NextTake);

public sealed record PublicLessonCommentsView(string Summary, PublicLessonTakeaway Lesson,
    IReadOnlyList<MeasureTimestamp> MeasureTimestamps, IReadOnlyList<PublicTeacherComment> Comments);

public sealed record PublicPeerComment(string CommentId, string AuthorDisplayName, double? TimestampSec,
    int? Measure, string Body, DateTimeOffset CreatedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CanDelete);

public sealed record PublicScoreSystem(int? Page, int? SystemIndex, int? System, int? SystemOnPage,
    int FirstMeasure, int LastMeasure, BoundingBox? Bbox, IReadOnlyList<ScorePrepBar> Bars);

public sealed record PublicScorePage(int Page, string? Kind, int? MovementId, int? FirstMeasure,
    int? LastMeasure, IReadOnlyList<PublicScoreSystem> Systems);

public sealed record PublicScorePrep(int SchemaVersion, int? FirstMusicPage, int PageCount, string? Instrument,
    IReadOnlyList<PublicScorePage> Pages);

public sealed record PublicScoreMap(int SchemaVersion, int? FirstMeasure, int? LastMeasure, int? TotalMeasures,
    string? AlignmentSource, IReadOnlyList<int> PlayedMeasures, IReadOnlyList<PublicScoreSystem> Systems,
    IReadOnlyList<ScoreBar> Bars, IReadOnlyList<ScoreMapNote> Notes);

internal static class CommunityEndpoints
{
    private const string MutationGate = "community";
    internal sealed record VisibilityRequest(string? Visibility);
    internal sealed record PeerCommentRequest(string? Body, double? TimestampSec = null, int? Measure = null);
    private sealed record SharedLesson(SharedLessonIndexEntry Entry, SessionManifest Session, MasterclassManifest? Piece);

    public static void MapCommunity(this WebApplication app)
    {
        app.MapPut("/api/lessons/{id}/visibility", VisibilityAsync);
        app.MapGet("/api/community", CommunityAsync);
        var share = app.MapGroup("/api/share/{token}");
        share.MapGet("", LessonAsync);
        share.MapGet("/comments", CommentsAsync);
        share.MapGet("/video", VideoAsync);
        share.MapGet("/score-map", ScoreMapAsync);
        share.MapGet("/score-prep", ScorePrepAsync);
        share.MapGet("/intonation", IntonationAsync);
        share.MapGet("/score-page/{page:int:min(1)}", ScorePageAsync);
        share.MapGet("/peer-comments", PeerCommentsAsync);
        share.MapPost("/peer-comments", AddPeerCommentAsync);
        share.MapDelete("/peer-comments/{commentId}", DeletePeerCommentAsync);
        share.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return await next(context);
        });
    }

    private static async Task<IResult> VisibilityAsync(string id, VisibilityRequest request, HttpContext http,
        SessionStore sessions, MasterclassStore pieces, ICommunityIndex index, PeerCommentStore peers,
        UserProfileStore profiles, IObjectStorage storage, IStateGate gate, CancellationToken ct)
    {
        var tenant = http.Tenant();
        var visibility = request.Visibility switch
        {
            "private" => LessonVisibility.Private,
            "unlisted" => LessonVisibility.Unlisted,
            "community" => LessonVisibility.Community,
            _ => throw new WebError(400, "Visibility must be private, unlisted, or community.")
        };
        await using var lease = await gate.EnterAsync(MutationGate, ct);
        await using var sessionLease = await gate.EnterAsync(
            PipelineJob.SessionGateKey(new(tenant.TenantId, tenant.UserId, id)), ct);
        var lesson = await LessonEndpoints.RequireAsync(sessions, tenant, id, SessionKind.Lesson, ct);
        if (visibility != LessonVisibility.Private && lesson.State != JobState.Ready)
            throw new WebError(409, "Only a ready lesson can be shared.");
        var sharing = lesson.Sharing ?? new();
        var token = sharing.ShareToken;
        if (visibility != LessonVisibility.Private && token is null)
            token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var next = sharing with
        {
            Visibility = visibility, ShareToken = token,
            PublishedAt = visibility == LessonVisibility.Private ? sharing.PublishedAt : sharing.PublishedAt ?? DateTimeOffset.UtcNow
        };
        // Remove first: revocation remains effective even if saving the manifest fails.
        if (visibility == LessonVisibility.Private && token is not null)
            await index.RemoveAsync(token, ct);
        await sessions.SaveAsync(lesson with { Sharing = next }, ct);
        if (visibility != LessonVisibility.Private)
        {
            var piece = await LessonEndpoints.PieceAsync(pieces, tenant, lesson, ct);
            var comments = await LessonEndpoints.ReadCommentsAsync(lesson, storage, ct);
            var summary = comments?.Summary ?? "";
            await index.UpsertAsync(new()
            {
                ShareToken = token!, TenantId = tenant.TenantId, OwnerUserId = tenant.UserId,
                OwnerDisplayName = (await profiles.LoadAsync(tenant.UserId, ct))?.DisplayName ?? tenant.UserId,
                SessionId = id, PieceName = piece?.PieceName ?? lesson.Repertoire ?? "",
                Movement = piece?.Movement ?? lesson.Movement,
                Instrument = piece?.Instrument ?? lesson.Instrument ?? lesson.InstrumentProfile ?? piece?.InstrumentProfile,
                HasScore = lesson.HasScore, Visibility = visibility, SummarySnippet = summary[..Math.Min(summary.Length, 300)],
                PublishedAt = next.PublishedAt!.Value, PeerCommentCount = (await peers.ListAsync(token!, ct)).Count
            }, ct);
        }
        return Results.Ok(new LessonVisibilityView(visibility,
            visibility == LessonVisibility.Private ? null : token,
            ShareUrl(next)));
    }

    internal static string? ShareUrl(LessonSharingState? sharing) =>
        sharing is { Visibility: not LessonVisibility.Private, ShareToken: { Length: > 0 } token }
            ? $"/api/share/{token}" : null;

    private static async Task<IResult> CommunityAsync(HttpContext http, ICommunityIndex index, SessionStore sessions,
        CancellationToken ct, string? instrument = null, string? q = null, int? limit = null)
    {
        _ = http.Tenant();
        var entries = await index.ListCommunityAsync(instrument, q, Math.Clamp(limit ?? 30, 1, 50), ct);
        var views = new List<PublicLessonView>();
        foreach (var entry in entries)
        {
            var session = await sessions.LoadAsync(new SessionRef(entry.TenantId, entry.OwnerUserId, entry.SessionId), ct);
            if (IsShared(session, entry.ShareToken) && session!.Sharing!.Visibility == LessonVisibility.Community)
                views.Add(View(entry));
        }
        return Results.Ok(views);
    }

    private static bool IsShared(SessionManifest? session, string token) =>
        session is { Kind: SessionKind.Lesson, Sharing: { Visibility: not LessonVisibility.Private } sharing }
        && sharing.ShareToken == token;

    private static async Task<SharedLesson> RequireSharedAsync(string token, ICommunityIndex index,
        SessionStore sessions, MasterclassStore pieces, CancellationToken ct)
    {
        var entry = WebHttp.Found(await index.FindByTokenAsync(token, ct));
        if (entry.Visibility == LessonVisibility.Private)
            throw new WebError(404, "Not found.");
        var tenant = new TenantContext(entry.TenantId, entry.OwnerUserId);
        var session = await sessions.LoadAsync(tenant, entry.SessionId, ct);
        if (!IsShared(session, token))
            throw new WebError(404, "Not found.");
        return new(entry, session!, await LessonEndpoints.PieceAsync(pieces, tenant, session!, ct));
    }

    private static PublicLessonView View(SharedLessonIndexEntry e) =>
        new(e.ShareToken, e.OwnerDisplayName, e.SessionId, e.PieceName, e.Movement, e.Instrument, e.HasScore,
            e.Visibility, e.SummarySnippet, e.PublishedAt, e.PeerCommentCount);

    private static async Task<IResult> LessonAsync(string token, ICommunityIndex index, SessionStore sessions,
        MasterclassStore pieces, CancellationToken ct) =>
        Results.Ok(View((await RequireSharedAsync(token, index, sessions, pieces, ct)).Entry));

    private static async Task<IResult> CommentsAsync(string token, ICommunityIndex index, SessionStore sessions,
        MasterclassStore pieces, IObjectStorage storage, CancellationToken ct)
    {
        var shared = await RequireSharedAsync(token, index, sessions, pieces, ct);
        var comments = await LessonEndpoints.ReadCommentsAsync(shared.Session, storage, ct)
            ?? new TeacherLessonOutput { Summary = "", Lesson = new() };
        var takeaway = comments.Lesson;
        return Results.Ok(new PublicLessonCommentsView(comments.Summary,
            new(takeaway.ArtisticSummary, takeaway.WhatWorks, takeaway.AreasToDevelop, takeaway.ThisWeekPractice, takeaway.NextTake),
            comments.MeasureTimestamps, comments.Comments.Select(c => new PublicTeacherComment(c.Id, c.Start, c.End,
                c.Category, c.CommentType, c.Valence, c.Severity, c.Summary, c.Text, c.Measure, c.Beat, c.References)).ToArray()));
    }

    private static async Task<IResult> VideoAsync(string token, ICommunityIndex index, SessionStore sessions,
        MasterclassStore pieces, IObjectStorage storage, CancellationToken ct)
    {
        var shared = await RequireSharedAsync(token, index, sessions, pieces, ct);
        return await WebHttp.FileAsync(storage, shared.Session.Artifacts.GetValueOrDefault(LessonArtifacts.Preview), "video/mp4", ct);
    }

    private static async Task<SharedLesson> RequireScoreAsync(string token, ICommunityIndex index,
        SessionStore sessions, MasterclassStore pieces, CancellationToken ct)
    {
        var shared = await RequireSharedAsync(token, index, sessions, pieces, ct);
        if (!shared.Session.HasScore)
            throw new WebError(404, "Not found.");
        return shared;
    }

    private static async Task<T> ReadAsync<T>(IObjectStorage storage, string? key, CancellationToken ct) where T : class
    {
        if (key is null)
            throw new WebError(404, "Not found.");
        return WebHttp.Found(await storage.ReadJsonAsync<T>(key, ct));
    }

    private static PublicScoreSystem SystemView(ScoreSystem s) =>
        new(s.Page, s.SystemIndex, s.System, s.SystemOnPage, s.FirstMeasure, s.LastMeasure, s.Bbox, s.Bars);

    private static async Task<IResult> ScoreMapAsync(string token, ICommunityIndex index, SessionStore sessions,
        MasterclassStore pieces, IObjectStorage storage, CancellationToken ct)
    {
        var shared = await RequireScoreAsync(token, index, sessions, pieces, ct);
        var map = await ReadAsync<ScoreMap>(storage, shared.Session.Artifacts.GetValueOrDefault(LessonArtifacts.ScoreMap), ct);
        return Results.Ok(new PublicScoreMap(map.SchemaVersion, map.FirstMeasure, map.LastMeasure, map.TotalMeasures,
            map.AlignmentSource, map.PlayedMeasures, map.Systems.Select(SystemView).ToArray(),
            map.Bars.Select(b => b with { Image = null }).ToArray(), map.Notes));
    }

    private static async Task<IResult> ScorePrepAsync(string token, ICommunityIndex index, SessionStore sessions,
        MasterclassStore pieces, IObjectStorage storage, CancellationToken ct)
    {
        var shared = await RequireScoreAsync(token, index, sessions, pieces, ct);
        var key = shared.Session.Artifacts.GetValueOrDefault(ReferenceScore.Prep)
            ?? (shared.Piece is { } piece ? ReferenceScore.Key(piece, ReferenceScore.Prep) : null);
        var prep = await ReadAsync<ScorePrepResult>(storage, key, ct);
        return Results.Ok(new PublicScorePrep(prep.SchemaVersion, prep.FirstMusicPage, prep.PageCount, prep.Instrument,
            prep.Pages.Select(p => new PublicScorePage(p.Page, p.Kind, p.MovementId, p.FirstMeasure, p.LastMeasure,
                p.Systems.Select(SystemView).ToArray())).ToArray()));
    }

    private static async Task<IResult> IntonationAsync(string token, ICommunityIndex index, SessionStore sessions,
        MasterclassStore pieces, IObjectStorage storage, CancellationToken ct)
    {
        var shared = await RequireScoreAsync(token, index, sessions, pieces, ct);
        return Results.Ok(await ReadAsync<IntonationResult>(storage,
            shared.Session.Artifacts.GetValueOrDefault(LessonArtifacts.Intonation), ct));
    }

    private static async Task<IResult> ScorePageAsync(string token, int page, ICommunityIndex index, SessionStore sessions,
        MasterclassStore pieces, IObjectStorage storage, CancellationToken ct)
    {
        var shared = await RequireScoreAsync(token, index, sessions, pieces, ct);
        return await WebHttp.FileAsync(storage, shared.Piece is { } piece
            ? ReferenceScore.Key(piece, ReferenceScore.Page(page)) : null, "image/png", ct);
    }

    private static bool CanDelete(PeerComment comment, SharedLesson lesson, string? userId) =>
        userId == comment.AuthorUserId || userId == lesson.Entry.OwnerUserId;

    private static PublicPeerComment PeerView(PeerComment c, bool canDelete) =>
        new(c.CommentId, c.AuthorDisplayName, c.TimestampSec, c.Measure, c.Body, c.CreatedAt, canDelete);

    private static async Task<IResult> PeerCommentsAsync(string token, HttpContext http, TenantContextResolver identity,
        ICommunityIndex index, SessionStore sessions, MasterclassStore pieces, PeerCommentStore peers, CancellationToken ct)
    {
        var shared = await RequireSharedAsync(token, index, sessions, pieces, ct);
        var userId = identity.TryResolve(http)?.UserId;
        return Results.Ok((await peers.ListAsync(token, ct)).Select(c => PeerView(c, CanDelete(c, shared, userId))).ToArray());
    }

    private static async Task<IResult> AddPeerCommentAsync(string token, PeerCommentRequest request, HttpContext http,
        ICommunityIndex index, SessionStore sessions, MasterclassStore pieces, PeerCommentStore peers,
        UserProfileStore profiles, IStateGate gate, CancellationToken ct)
    {
        var tenant = http.Tenant();
        if (string.IsNullOrWhiteSpace(request.Body) || request.Body.Length > 2000
            || request.TimestampSec is { } time && (!double.IsFinite(time) || time < 0) || request.Measure is < 1)
            throw new WebError(400, "Provide a body of 1..2000 characters, a non-negative timestamp, and a positive measure.");
        await using var lease = await gate.EnterAsync(MutationGate, ct);
        var shared = await RequireSharedAsync(token, index, sessions, pieces, ct);
        var comment = new PeerComment
        {
            CommentId = Guid.NewGuid().ToString("N"), ShareToken = token, AuthorUserId = tenant.UserId,
            AuthorDisplayName = (await profiles.LoadAsync(tenant.UserId, ct))?.DisplayName ?? tenant.UserId,
            Body = request.Body.Trim(), TimestampSec = request.TimestampSec, Measure = request.Measure
        };
        await peers.SaveAsync(comment, ct);
        await index.UpsertAsync(shared.Entry with { PeerCommentCount = (await peers.ListAsync(token, ct)).Count }, ct);
        return Results.Created($"/api/share/{token}/peer-comments/{comment.CommentId}", PeerView(comment, true));
    }

    private static async Task<IResult> DeletePeerCommentAsync(string token, string commentId, HttpContext http,
        ICommunityIndex index, SessionStore sessions, MasterclassStore pieces, PeerCommentStore peers,
        IStateGate gate, CancellationToken ct)
    {
        var tenant = http.Tenant();
        await using var lease = await gate.EnterAsync(MutationGate, ct);
        var shared = await RequireSharedAsync(token, index, sessions, pieces, ct);
        var comment = WebHttp.Found(await peers.LoadAsync(token, commentId, ct));
        if (!CanDelete(comment, shared, tenant.UserId))
            throw new WebError(403, "Only the author or lesson owner can delete this comment.");
        await peers.DeleteAsync(token, commentId, ct);
        await index.UpsertAsync(shared.Entry with { PeerCommentCount = (await peers.ListAsync(token, ct)).Count }, ct);
        return Results.NoContent();
    }
}
