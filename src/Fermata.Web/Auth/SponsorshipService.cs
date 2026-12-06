using Fermata.Core.Models;
using Fermata.Core.Stores;
using Microsoft.AspNetCore.WebUtilities;

namespace Fermata.Web.Auth;

internal sealed class SponsorshipService(SponsorshipStore store, UserProfileStore profiles, SessionCookieService tokens,
    IStateGate gate, TimeProvider time)
{
    // Core's document stores don't expose compare-and-swap. Serialize sponsorship writes within this host.
    internal const string GateKey = "sponsorship";
    private const string Purpose = "fermata-invite";

    public async Task<SponsorshipInvite> CreateAsync(string teacher, InviteRequest? input, CancellationToken ct)
    {
        if ((await profiles.LoadAsync(teacher, ct))?.EncryptedGeminiKey is null)
            throw new WebError(402, "Add your Gemini API key before inviting students.");
        var now = time.GetUtcNow();
        var invite = new SponsorshipInvite
        {
            InviteId = Guid.NewGuid().ToString("N"), TeacherId = teacher, Label = input?.Label?.Trim() ?? "",
            CreatedAt = now, ExpiresAt = now.AddDays(InRange(input?.ExpiresInDays ?? 90, 365)),
            MaxRedemptions = InRange(input?.MaxRedemptions ?? 30, 500),
            PerStudentDailyLessonCap = InRange(input?.DailyLessonCap ?? 3, 100)
        };
        if (invite.Label.Length > 120)
            throw new WebError(400, "Invite labels may contain up to 120 characters.");
        await store.SaveInviteAsync(invite, ct);
        return invite;
    }

    public string Link(SponsorshipInvite invite) =>
        QueryHelpers.AddQueryString("/redeem", "invite", tokens.Sign(invite.InviteId, Purpose));

    public async Task<SponsorshipInvite> PreviewAsync(string token, CancellationToken ct)
    {
        var id = tokens.Read<string>(token, Purpose) ?? throw new WebError(400, "Invalid invite link.");
        var invite = WebHttp.Found(await store.LoadInviteAsync(id, ct));
        if (invite.RevokedAt is not null || invite.ExpiresAt <= time.GetUtcNow() || invite.Redemptions >= invite.MaxRedemptions)
            throw new WebError(410, "This invite is no longer available.");
        return invite;
    }

    public async Task<SponsorshipRecord> RedeemAsync(string student, string token, CancellationToken ct)
    {
        await using var lease = await gate.EnterAsync(GateKey, ct);
        var invite = await PreviewAsync(token, ct);
        if (invite.TeacherId == student || await ActiveAsync(student, ct) is not null)
            throw new WebError(409, "You cannot redeem this invite with your current sponsorship.");
        var record = new SponsorshipRecord
        {
            StudentId = student, TeacherId = invite.TeacherId, InviteId = invite.InviteId,
            DailyLessonCap = invite.PerStudentDailyLessonCap, CreatedAt = time.GetUtcNow()
        };
        await store.SaveInviteAsync(invite with { Redemptions = invite.Redemptions + 1 }, ct);
        await store.SaveRecordAsync(record, ct);
        return record;
    }

    public async Task<SponsorshipRecord?> ActiveAsync(string student, CancellationToken ct)
    {
        var record = await store.LoadRecordAsync(student, ct);
        return record is { RevokedAt: null, Status: "active" } &&
            await store.LoadInviteAsync(record.InviteId, ct) is { RevokedAt: null } ? record : null;
    }

    public async Task RevokeInviteAsync(string teacher, string inviteId, CancellationToken ct)
    {
        await using var lease = await gate.EnterAsync(GateKey, ct);
        var invite = WebHttp.Found(await store.LoadInviteAsync(inviteId, ct));
        if (invite.TeacherId != teacher)
            throw new WebError(404, "Invite not found.");
        await store.SaveInviteAsync(invite with { RevokedAt = invite.RevokedAt ?? time.GetUtcNow() }, ct);
    }

    public async Task RevokeStudentAsync(string student, string? teacher, CancellationToken ct)
    {
        await using var lease = await gate.EnterAsync(GateKey, ct);
        var record = await store.LoadRecordAsync(student, ct);
        if (teacher is not null && record?.TeacherId != teacher)
            throw new WebError(404, "Student not found.");
        if (record is not null)
            await store.SaveRecordAsync(record with { Status = "revoked", RevokedAt = record.RevokedAt ?? time.GetUtcNow() }, ct);
    }

    public async Task<int> RemainingAsync(SponsorshipRecord record, CancellationToken ct)
    {
        var date = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var ledger = await store.LoadUsageAsync(record.StudentId, date, ct);
        return Math.Max(0, record.DailyLessonCap - (ledger?.Lessons ?? 0));
    }

    public async Task<string> TeacherNameAsync(string id, CancellationToken ct) =>
        (await profiles.LoadAsync(id, ct))?.DisplayName ?? "Fermata teacher";

    private static int InRange(int value, int max) => value >= 1 && value <= max
        ? value : throw new WebError(400, $"Invite limits must be between 1 and {max}.");
}

internal sealed record InviteRequest(string? Label, int? ExpiresInDays, int? MaxRedemptions, int? DailyLessonCap);
