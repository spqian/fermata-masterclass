namespace Fermata.Core.Models;

public sealed record UserProfile
{
    public required string GoogleSub { get; init; }
    public required string Email { get; init; }
    public required string DisplayName { get; init; }
    public string PreferredModel { get; init; } = "gemini-4-carbon";
    public string? EncryptedGeminiKey { get; init; }
    public DateTimeOffset? GeminiKeySetAt { get; init; }
    public bool ProMode { get; init; }
    public string? SponsorId { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastLoginAt { get; init; }
}

public sealed record SponsorshipInvite
{
    public required string InviteId { get; init; }
    public required string TeacherId { get; init; }
    public string Label { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ExpiresAt { get; init; }
    public int MaxRedemptions { get; init; } = 30;
    public int Redemptions { get; init; }
    public DateTimeOffset? RevokedAt { get; init; }
    public int PerStudentDailyLessonCap { get; init; } = 3;
    public int SchemaVersion { get; init; } = 1;
}

public sealed record SponsorshipRecord
{
    public required string StudentId { get; init; }
    public required string TeacherId { get; init; }
    public required string InviteId { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? RevokedAt { get; init; }
    public int DailyLessonCap { get; init; } = 3;
    public string Status { get; init; } = "active";
    public int SchemaVersion { get; init; } = 1;
}

public sealed record DailyUsageLedger
{
    public required string StudentId { get; init; }
    public required DateOnly DateUtc { get; init; }
    public int SchemaVersion { get; init; } = 1;
    public int Lessons { get; init; }
    public int InputTokens { get; init; }
    public int OutputTokens { get; init; }
    public decimal EstimatedCostUsd { get; init; }
}
