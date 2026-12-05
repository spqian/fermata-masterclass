using System.Text.Json.Serialization;
using Fermata.Core.Models;

namespace Fermata.Web.Contracts;

internal sealed record LessonLibraryResponse(int TotalCount, int ActiveCount, IReadOnlyList<LessonLibraryItem> Items);

internal sealed record LessonLibraryItem(
    string SessionId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? MasterclassId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? PieceName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Movement,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Instrument,
    bool HasScore,
    JobState State,
    string StatusBucket,
    bool IsLive,
    int ProgressPercent,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? CurrentStage,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? CurrentStageLabel,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ErrorMessage,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string PlayerUrl,
    string EventsUrl,
    string Visibility = "private",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ShareUrl = null);
