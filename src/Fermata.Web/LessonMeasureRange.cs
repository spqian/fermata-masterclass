using System.Globalization;
using System.Text.Json;
using Fermata.Core.Models;

namespace Fermata.Web;

internal static class LessonMeasureRange
{
    public const string First = "first_measure";
    public const string Last = "last_measure";

    public static void Update(Dictionary<string, JsonElement> metadata, string? first, string? last)
    {
        int? from = first is null ? Read(metadata, First) : Parse(first, First);
        int? to = last is null ? Read(metadata, Last) : Parse(last, Last);
        if (from > to)
            throw new WebError(400, "last_measure must be greater than or equal to first_measure.");
        if (first is not null) Write(metadata, First, from);
        if (last is not null) Write(metadata, Last, to);
    }

    public static VerifiedScore Scope(VerifiedScore score, IReadOnlyDictionary<string, JsonElement> metadata)
    {
        var first = Read(metadata, First);
        var last = Read(metadata, Last);
        if (first is null && last is null) return score;
        var notes = score.Notes.Where(n => n.Measure >= (first ?? 1) && n.Measure <= (last ?? int.MaxValue)).ToArray();
        return notes.Length == 0 ? score : score with { Notes = notes };
    }

    private static int? Parse(string value, string name) =>
        string.IsNullOrWhiteSpace(value) ? null
        : int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var bar) && bar > 0 ? bar
        : throw new WebError(400, $"{name} must be a positive integer.");

    private static int? Read(IReadOnlyDictionary<string, JsonElement> metadata, string name) =>
        metadata.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var bar) && bar > 0 ? bar : null;

    private static void Write(Dictionary<string, JsonElement> metadata, string name, int? bar)
    {
        if (bar is int value) metadata[name] = WebHttp.Json(value);
        else metadata.Remove(name);
    }
}
