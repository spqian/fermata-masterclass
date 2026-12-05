using Fermata.Core.Stores;
using Fermata.Web.Auth;

namespace Fermata.Web.Endpoints;

internal static class SponsorshipEndpoints
{
    public static void MapSponsorships(this WebApplication app)
    {
        var group = app.MapGroup("/api/sponsorships");
        group.MapPost("/invites", CreateAsync);
        group.MapGet("/invites", InvitesAsync);
        group.MapPost("/invites/{id}/revoke", RevokeAsync);
        group.MapDelete("/invites/{id}", RevokeAsync);
        group.MapGet("/students", StudentsAsync);
        group.MapDelete("/students/{id}", RemoveStudentAsync);
        group.MapGet("/redeem/preview", PreviewAsync);
        group.MapPost("/redeem", RedeemAsync);
        group.MapGet("/me", MeAsync);
        group.MapPost("/me/leave", LeaveAsync);
    }

    private static async Task<IResult> CreateAsync(HttpContext http, InviteRequest? body, SponsorshipService service, CancellationToken ct)
    {
        var invite = await service.CreateAsync(http.Tenant().UserId, body, ct);
        return Results.Ok(new { invite, url = service.Link(invite) });
    }

    private static async Task<IResult> InvitesAsync(HttpContext http, SponsorshipStore store, SponsorshipService service,
        CancellationToken ct)
    {
        var invites = await store.ListInvitesAsync(http.Tenant().UserId, ct);
        return Results.Ok(new { invites = invites.Select(invite => new
        {
            invite.InviteId, invite.Label, invite.ExpiresAt, invite.RevokedAt, invite.MaxRedemptions, invite.Redemptions,
            invite.PerStudentDailyLessonCap, url = service.Link(invite)
        }) });
    }

    private static async Task<IResult> RevokeAsync(string id, HttpContext http, SponsorshipService service, CancellationToken ct)
    {
        await service.RevokeInviteAsync(http.Tenant().UserId, id, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> StudentsAsync(HttpContext http, SponsorshipStore store, CancellationToken ct)
    {
        var user = http.Tenant().UserId;
        var records = await store.ListRecordsAsync(user, ct);
        var active = (await store.ListInvitesAsync(user, ct)).Where(i => i.RevokedAt is null).Select(i => i.InviteId).ToHashSet();
        return Results.Ok(new { students = records.Select(r => active.Contains(r.InviteId) ? r : r with { Status = "revoked" }) });
    }

    private static async Task<IResult> RemoveStudentAsync(string id, HttpContext http, SponsorshipService service, CancellationToken ct)
    {
        await service.RevokeStudentAsync(id, http.Tenant().UserId, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> PreviewAsync(string invite, SponsorshipService service, CancellationToken ct)
    {
        var record = await service.PreviewAsync(invite, ct);
        return Results.Ok(new { teacher_name = await service.TeacherNameAsync(record.TeacherId, ct),
            daily_lesson_cap = record.PerStudentDailyLessonCap, record.Label, seats_remaining = record.MaxRedemptions - record.Redemptions });
    }

    private static async Task<IResult> RedeemAsync(HttpContext http, RedeemRequest body, SponsorshipService service, CancellationToken ct)
    {
        var record = await service.RedeemAsync(http.Tenant().UserId, body.Invite, ct);
        return Results.Ok(new { sponsorship = record, teacher_name = await service.TeacherNameAsync(record.TeacherId, ct),
            lessons_remaining_today = await service.RemainingAsync(record, ct) });
    }

    private static async Task<IResult> MeAsync(HttpContext http, SponsorshipService service, CancellationToken ct)
    {
        var record = await service.ActiveAsync(http.Tenant().UserId, ct);
        return record is null ? Results.Ok(new { sponsored = false }) : Results.Ok(new
        {
            sponsored = true, teacher_name = await service.TeacherNameAsync(record.TeacherId, ct),
            record.DailyLessonCap, since = record.CreatedAt, lessons_remaining_today = await service.RemainingAsync(record, ct)
        });
    }

    private static async Task<IResult> LeaveAsync(HttpContext http, SponsorshipService service, CancellationToken ct)
    {
        await service.RevokeStudentAsync(http.Tenant().UserId, null, ct);
        return Results.NoContent();
    }

    internal sealed record RedeemRequest(string Invite);
}
