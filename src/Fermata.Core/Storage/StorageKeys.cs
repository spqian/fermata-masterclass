using System.Globalization;
using Fermata.Core.Models;

namespace Fermata.Core.Storage;

public static class StorageKeys
{
    public const string MasterclassManifestName = "masterclass.json";
    public const string SessionManifestName = "session.json";
    public const string UserProfilesPrefix = "user_profiles/";
    public const string CommunityTokensPrefix = "community/tokens/";
    public const string SponsorshipInvitesPrefix = "sponsorships/invites/";
    public const string SponsorshipRecordsPrefix = "sponsorships/by_student/";

    public static string CommunityToken(string shareToken) => $"{CommunityTokensPrefix}{Id(shareToken, nameof(shareToken))}.json";
    public static string CommunityCommentsPrefix(string shareToken) => $"community/comments/{Id(shareToken, nameof(shareToken))}/";
    public static string CommunityComment(string shareToken, string commentId) =>
        $"{CommunityCommentsPrefix(shareToken)}{Id(commentId, nameof(commentId))}.json";

    public static string MasterclassesPrefix(TenantContext tenant) => $"{UserPrefix(tenant.TenantId, tenant.UserId)}/masterclasses/";
    public static string SessionsPrefix(TenantContext tenant) => $"{UserPrefix(tenant.TenantId, tenant.UserId)}/sessions/";
    public static string MasterclassPrefix(MasterclassRef reference) =>
        $"{UserPrefix(reference.TenantId, reference.UserId)}/masterclasses/{reference.MasterclassId}/";
    public static string SessionPrefix(SessionRef reference) =>
        $"{UserPrefix(reference.TenantId, reference.UserId)}/sessions/{reference.SessionId}/";

    public static string MasterclassManifest(MasterclassRef reference) => MasterclassArtifact(reference, MasterclassManifestName);
    public static string SessionManifest(SessionRef reference) => SessionArtifact(reference, SessionManifestName);
    public static string MasterclassArtifact(MasterclassRef reference, string relativeKey) =>
        MasterclassPrefix(reference) + ObjectKey.Validate(relativeKey);
    public static string SessionArtifact(SessionRef reference, string relativeKey) =>
        SessionPrefix(reference) + ObjectKey.Validate(relativeKey);
    public static string ChatPrefix(SessionRef reference) => SessionPrefix(reference) + "chat/";
    public static string ChatConversation(SessionRef reference, string conversationId) =>
        $"{ChatPrefix(reference)}{Id(conversationId, nameof(conversationId))}.json";
    public static string UserProfile(string googleSub) => $"{UserProfilesPrefix}{Id(googleSub, nameof(googleSub))}.json";
    public static string SponsorshipInvite(string inviteId) => $"{SponsorshipInvitesPrefix}{Id(inviteId, nameof(inviteId))}.json";
    public static string SponsorshipRecord(string studentId) => $"{SponsorshipRecordsPrefix}{Id(studentId, nameof(studentId))}.json";
    public static string SponsorshipTeacher(string teacherId) => $"sponsorships/by_teacher/{Id(teacherId, nameof(teacherId))}.json";
    public static string DailyUsagePrefix(string studentId) => $"sponsorships/_usage/{Id(studentId, nameof(studentId))}_";
    public static string DailyUsage(string studentId, DateOnly dateUtc) =>
        $"{DailyUsagePrefix(studentId)}{dateUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.json";

    private static string UserPrefix(string tenantId, string userId) => $"tenant/{tenantId}/users/{userId}";
    private static string Id(string value, string parameter) => ObjectKey.ValidateId(value, parameter);
}
