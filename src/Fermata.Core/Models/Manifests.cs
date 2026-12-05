using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fermata.Core.Models;

public sealed record MasterclassManifest
{
    public int SchemaVersion { get; init; } = 1;
    public required MasterclassRef Masterclass { get; init; }
    public required string PieceName { get; init; }
    public string? Movement { get; init; }
    public string? Instrument { get; init; }
    public string? InstrumentProfile { get; init; }
    public string? WorkId { get; init; }
    public string? ScoreUrl { get; init; }
    public string? Notes { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyDictionary<string, string> Artifacts { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, JsonElement> Metadata { get; init; } = new Dictionary<string, JsonElement>();
    public IReadOnlyList<string> Lessons { get; init; } = [];
}

public sealed record SessionManifest
{
    public int SchemaVersion { get; init; } = 1;
    public required SessionRef Session { get; init; }
    public SessionKind Kind { get; init; } = SessionKind.Lesson;
    public JobState State { get; init; } = JobState.Created;
    public bool HasScore { get; init; }
    public LessonSharingState? Sharing { get; init; }
    public string? MasterclassId { get; init; }
    public string? SourceFilename { get; init; }
    public string? Repertoire { get; init; }
    public string? Movement { get; init; }
    public string? Instrument { get; init; }
    public string? InstrumentProfile { get; init; }
    public string? Notes { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyDictionary<string, string> Artifacts { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, JsonElement> Metadata { get; init; } = new Dictionary<string, JsonElement>();
    public IReadOnlyList<LlmUsageRecord> LlmUsage { get; init; } = [];
    public IReadOnlyList<PipelineError> Errors { get; init; } = [];
}

public sealed record PipelineError
{
    public required string Stage { get; init; }
    [JsonPropertyName("error")]
    public required string Message { get; init; }
    public string? Code { get; init; }
    public bool Warning { get; init; }
    [JsonPropertyName("at")]
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record LlmUsageRecord
{
    public required string Provider { get; init; }
    public required string Model { get; init; }
    public string? Stage { get; init; }
    public int? InputTokens { get; init; }
    public int? OutputTokens { get; init; }
    public int? CachedTokens { get; init; }
    public decimal? EstimatedCostUsd { get; init; }
    public IReadOnlyList<ToolCallAudit>? ToolCalls { get; init; }
    public int? Turns { get; init; }
    [JsonPropertyName("at")]
    public DateTimeOffset? Timestamp { get; init; }
}

public enum StageStatus { Pending, Running, Completed, Skipped, Failed, Cancelled }

public sealed record PipelineEvent
{
    public required string SessionId { get; init; }
    public required string Stage { get; init; }
    public required StageStatus Status { get; init; }
    public double? Progress { get; init; }
    public string? Message { get; init; }
    public PipelineError? Error { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}
