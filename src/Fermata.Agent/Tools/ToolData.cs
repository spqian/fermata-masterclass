using System.Text.Json;
using Fermata.Core.Models;
using Fermata.Core.Serialization;

namespace Fermata.Agent.Tools;

internal static class ToolData
{
    internal static GeminiToolDeclaration Declare(string name, string description, string schema) =>
        new() { Name = name, Description = description, Parameters = JsonSerializer.Deserialize<JsonElement>(schema) };

    internal static GeminiPart Json(object value) => new() { Text = JsonSerializer.Serialize(value, FermataJson.Options) };

    internal static IReadOnlyList<GeminiPart> Error(string error) => [Json(new { error })];

    internal static int? Int(JsonElement args, string name) =>
        Property(args, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) ? number : null;

    internal static double? Number(JsonElement args, string name) =>
        Property(args, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var number) &&
            double.IsFinite(number) ? number : null;

    internal static string? Text(JsonElement args, string name) =>
        Property(args, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static JsonElement Property(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) ? value : default;

    internal static (double Start, double End)? Window(JsonElement args, double max, double min = .1)
    {
        var start = Number(args, "start_sec");
        var end = Number(args, "end_sec");
        return start is >= 0 && end - start >= min && end - start <= max ? (start.Value, end!.Value) : null;
    }

    internal const string WindowSchema = """
        {"type":"object","properties":{"start_sec":{"type":"number"},"end_sec":{"type":"number"}},"required":["start_sec","end_sec"]}
        """;
}
