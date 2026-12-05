using Fermata.Core.Storage;

namespace Fermata.Core.Models;

public sealed record TenantContext(string TenantId, string UserId)
{
    public string TenantId { get; } = ObjectKey.ValidateId(TenantId, nameof(TenantId));
    public string UserId { get; } = ObjectKey.ValidateId(UserId, nameof(UserId));
}

public sealed record MasterclassRef(string TenantId, string UserId, string MasterclassId)
{
    public string TenantId { get; } = ObjectKey.ValidateId(TenantId, nameof(TenantId));
    public string UserId { get; } = ObjectKey.ValidateId(UserId, nameof(UserId));
    public string MasterclassId { get; } = ObjectKey.ValidateId(MasterclassId, nameof(MasterclassId));
}

public sealed record SessionRef(string TenantId, string UserId, string SessionId)
{
    public string TenantId { get; } = ObjectKey.ValidateId(TenantId, nameof(TenantId));
    public string UserId { get; } = ObjectKey.ValidateId(UserId, nameof(UserId));
    public string SessionId { get; } = ObjectKey.ValidateId(SessionId, nameof(SessionId));
}

public enum JobState
{
    Created, Uploaded, Ingesting, Ingested, Analyzing, Aligning,
    GeneratingEvidence, AwaitingLlm, Teaching, Ready, Failed, Cancelled
}

public enum SessionKind { Lesson, Drill }

public static class PipelineStageName
{
    public const string MediaIngest = "media_ingest";
    public const string ScorePrep = "score_prep";
    public const string ScoreVerifier = "score_verifier";
    public const string AudioTruth = "audio_truth";
    public const string Intonation = "intonation";
    public const string Rhythm = "rhythm";
    public const string Voicing = "voicing";
    public const string ScoreMap = "score_map";
    public const string AgenticTeacher = "agentic_teacher";
}
