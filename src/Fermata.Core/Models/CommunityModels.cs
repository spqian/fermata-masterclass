namespace Fermata.Core.Models;

public enum LessonVisibility { Private, Unlisted, Community }

public sealed record LessonSharingState
{
    public LessonVisibility Visibility { get; init; } = LessonVisibility.Private;
    public string? ShareToken { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }
}

public sealed record SharedLessonIndexEntry
{
    public required string ShareToken { get; init; }
    public required string TenantId { get; init; }
    public required string OwnerUserId { get; init; }
    public required string OwnerDisplayName { get; init; }
    public required string SessionId { get; init; }
    public required string PieceName { get; init; }
    public string? Movement { get; init; }
    public string? Instrument { get; init; }
    public bool HasScore { get; init; }
    public LessonVisibility Visibility { get; init; }
    public string SummarySnippet { get; init; } = "";
    public required DateTimeOffset PublishedAt { get; init; }
    public int PeerCommentCount { get; init; }
}

public sealed record PeerComment
{
    public required string CommentId { get; init; }
    public required string ShareToken { get; init; }
    public required string AuthorUserId { get; init; }
    public required string AuthorDisplayName { get; init; }
    public double? TimestampSec { get; init; }
    public int? Measure { get; init; }
    public required string Body { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}
