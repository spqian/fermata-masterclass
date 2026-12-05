using System.Text.Json;
using System.Text.Json.Serialization;
using Fermata.Core.Serialization;

namespace Fermata.Core.Models;

public sealed record CommentReference
{
    public int? Measure { get; init; }
    public double? Beat { get; init; }
    public string? NoteName { get; init; }
    public int? Page { get; init; }
    public int? SystemIndex { get; init; }
    public string? NoteId { get; init; }
}

public sealed record TeacherComment
{
    [JsonConverter(typeof(FlexibleStringConverter))]
    public required string Id { get; init; }
    public double? Start { get; init; }
    public double? End { get; init; }
    [JsonConverter(typeof(FlexibleStringConverter))]
    public required string Category { get; init; }
    public string? CommentType { get; init; }
    public string? Valence { get; init; }
    [JsonConverter(typeof(FlexibleStringConverter))]
    public string? Severity { get; init; }
    [JsonConverter(typeof(FlexibleStringConverter))]
    public required string Summary { get; init; }
    [JsonConverter(typeof(FlexibleStringConverter))]
    public required string Text { get; init; }
    public int? Measure { get; init; }
    public double? Beat { get; init; }
    public string? EvidenceRef { get; init; }
    public IReadOnlyList<string> Provenance { get; init; } = [];
    public IReadOnlyList<CommentReference> References { get; init; } = [];
}

public sealed record AreaToDevelop
{
    [JsonConverter(typeof(FlexibleStringConverter))]
    public required string Focus { get; init; }
    [JsonConverter(typeof(FlexibleStringConverter))]
    public required string Priority { get; init; }
    [JsonConverter(typeof(FlexibleStringConverter))]
    public required string Exercise { get; init; }
}

public sealed record LessonTakeaway
{
    [JsonConverter(typeof(FlexibleStringConverter))]
    public string? ArtisticSummary { get; init; }
    public IReadOnlyList<string> WhatWorks { get; init; } = [];
    public IReadOnlyList<AreaToDevelop> AreasToDevelop { get; init; } = [];
    public IReadOnlyList<string> ThisWeekPractice { get; init; } = [];
    public IReadOnlyList<JsonElement> SuggestedEtudes { get; init; } = [];
    [JsonConverter(typeof(FlexibleStringConverter))]
    public string? NextTake { get; init; }
}

public sealed record MeasureTimestamp(int Measure, double Start, double? End = null);

public sealed record TeacherLessonOutput
{
    public string? Repertoire { get; init; }
    public IReadOnlyList<int> PlayedMeasures { get; init; } = [];
    [JsonConverter(typeof(FlexibleStringConverter))]
    public required string Summary { get; init; }
    public required LessonTakeaway Lesson { get; init; }
    [JsonConverter(typeof(FlexibleStringConverter))]
    public string ProgressNotes { get; init; } = "";
    [JsonConverter(typeof(FlexibleStringConverter))]
    public string? EnrichmentNotes { get; init; }
    public JsonElement? LessonBlocker { get; init; }
    public IReadOnlyList<MeasureTimestamp> MeasureTimestamps { get; init; } = [];
    public IReadOnlyList<TeacherComment> Comments { get; init; } = [];
    public IReadOnlyList<JsonElement> Dropped { get; init; } = [];
    [JsonPropertyName("_meta")]
    public IReadOnlyDictionary<string, JsonElement>? Metadata { get; init; }
}

public sealed record ToolCallAudit
{
    [JsonPropertyName("tool")]
    public required string Name { get; init; }
    [JsonPropertyName("args")]
    public JsonElement? Arguments { get; init; }
    public JsonElement? Result { get; init; }
    public int? Turn { get; init; }
    public string? Status { get; init; }
    public double? DurationSec { get; init; }
    public string? Error { get; init; }
}

public sealed record GeminiPart
{
    public string? Text { get; init; }
    public GeminiInlineData? InlineData { get; init; }
    public GeminiFileData? FileData { get; init; }
    public GeminiFunctionCall? FunctionCall { get; init; }
    public GeminiFunctionResponse? FunctionResponse { get; init; }
    public string? ThoughtSignature { get; init; }
    public bool? Thought { get; init; }
}

public sealed record GeminiInlineData(string MimeType, ReadOnlyMemory<byte> Data);
public sealed record GeminiFileData(string MimeType, string FileUri);
public sealed record GeminiFunctionCall(string Name, JsonElement Args, string? Id = null);
public sealed record GeminiFunctionResponse(string Name, JsonElement Response, string? Id = null);
public sealed record GeminiTurn(string Role, IReadOnlyList<GeminiPart> Parts);
public sealed record GeminiUploadedFile(string Name, string Uri, string MimeType);

public sealed record GeminiRequest
{
    public required string Model { get; init; }
    public required IReadOnlyList<GeminiTurn> Turns { get; init; }
    public string? SystemInstruction { get; init; }
    public JsonElement? ResponseSchema { get; init; }
    public double? Temperature { get; init; }
}

public sealed record GeminiToolDeclaration
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public JsonElement? Parameters { get; init; }
}

public sealed record GeminiResponse
{
    public IReadOnlyList<GeminiPart> Parts { get; init; } = [];
    public string? FinishReason { get; init; }
    public LlmUsageRecord? Usage { get; init; }
}

public sealed record GeminiToolLoopResult
{
    public required GeminiResponse Response { get; init; }
    public IReadOnlyList<ToolCallAudit> ToolCalls { get; init; } = [];
    public IReadOnlyList<LlmUsageRecord> Usage { get; init; } = [];
}
