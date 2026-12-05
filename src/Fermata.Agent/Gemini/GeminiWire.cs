using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Fermata.Core.Models;

namespace Fermata.Agent.Gemini;

internal static class GeminiWire
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    internal static JsonContent Body(GeminiRequest request, IReadOnlyList<GeminiToolDeclaration> tools,
        bool json, bool forceFinal) => JsonContent.Create(new
    {
        contents = request.Turns.Select(turn => new { turn.Role, parts = turn.Parts.SelectMany(Parts) }),
        systemInstruction = request.SystemInstruction is { } instruction ? new { parts = new[] { new { text = instruction } } } : null,
        tools = tools.Count == 0 ? null : new[] { new { functionDeclarations = tools } },
        toolConfig = forceFinal && tools.Count > 0 ? new { functionCallingConfig = new { mode = "NONE" } } : null,
        generationConfig = new
        {
            request.Temperature,
            responseMimeType = json ? "application/json" : null,
            responseSchema = json ? request.ResponseSchema : null
        }
    }, options: Options);

    private static IEnumerable<object> Parts(GeminiPart part)
    {
        if (part.FunctionResponse is not { } response)
        {
            yield return part;
            yield break;
        }

        var details = response.Response.EnumerateObject().Where(property => property.Name != "media")
            .ToDictionary(property => property.Name, property => (object)property.Value);
        var media = response.Response.TryGetProperty("media", out var value)
            ? JsonSerializer.Deserialize<GeminiPart[]>(value, Options) ?? [] : [];
        var inlineParts = new List<object>();
        var references = new List<Dictionary<string, string>>();
        for (var index = 0; index < media.Length; index++)
        {
            if (media[index].InlineData is not { } inline)
                continue;
            var displayName = MediaName(inline.MimeType, index);
            inlineParts.Add(new { inlineData = new { inline.MimeType, inline.Data, displayName } });
            references.Add(new() { ["$ref"] = displayName });
        }
        if (references.Count > 0)
            details["media"] = references;
        yield return new
        {
            functionResponse = new
            {
                response.Name, response.Id, response = details,
                parts = inlineParts.Count == 0 ? null : inlineParts
            }
        };

        foreach (var item in media)
            if (item.FileData is { } file)
                yield return new { fileData = new { file.MimeType, file.FileUri } };
    }

    private static string MediaName(string mimeType, int index) => $"evidence-{index + 1}." +
        (mimeType switch { "image/png" => "png", "video/mp4" => "mp4", _ => "bin" });

    internal static GeminiResponse Read(JsonElement root, string model, GeminiCostEstimator cost)
    {
        var candidate = Get(root, "candidates");
        candidate = candidate.ValueKind == JsonValueKind.Array && candidate.GetArrayLength() > 0 ? candidate[0] : default;
        var parts = Get(Get(candidate, "content"), "parts");
        var usage = Get(root, "usageMetadata");
        return new GeminiResponse
        {
            Parts = parts.ValueKind == JsonValueKind.Array ? parts.Deserialize<GeminiPart[]>(Options) ?? [] : [],
            FinishReason = Text(candidate, "finishReason") ?? Text(Get(root, "promptFeedback"), "blockReason"),
            Usage = usage.ValueKind == JsonValueKind.Object ? cost.Read(model, usage) : null
        };
    }

    internal static JsonElement Get(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) ? value : default;

    internal static string? Text(JsonElement element, string name) =>
        Get(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    internal static int? Int(JsonElement element, string name) =>
        Get(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) ? number : null;
}
