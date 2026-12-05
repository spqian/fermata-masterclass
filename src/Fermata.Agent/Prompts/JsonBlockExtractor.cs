using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Fermata.Agent.Prompts;

public static partial class JsonBlockExtractor
{
    public static JsonElement Extract(string text) => TryExtract(text, out var value)
        ? value : throw new JsonException("No valid JSON was found in the model response.");

    public static bool TryExtract(string text, out JsonElement value)
    {
        foreach (Match fence in Fences().Matches(text))
            if (TryRead(Encoding.UTF8.GetBytes(fence.Groups[1].Value.Trim()), out value))
                return true;
        var bytes = Encoding.UTF8.GetBytes(text);
        if (TryRead(bytes, out value))
            return true;
        for (var index = 0; index < bytes.Length; index++)
            if (bytes[index] is (byte)'{' or (byte)'[' && TryRead(bytes.AsSpan(index), out value))
                return true;
        value = default;
        return false;
    }

    private static bool TryRead(ReadOnlySpan<byte> bytes, out JsonElement value)
    {
        try
        {
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { AllowTrailingCommas = true });
            using var document = JsonDocument.ParseValue(ref reader);
            value = document.RootElement.Clone();
            return value.ValueKind != JsonValueKind.Null;
        }
        catch (JsonException)
        {
            value = default;
            return false;
        }
    }

    [GeneratedRegex(@"```(?:json)?[ \t]*\r?\n([\s\S]*?)(?:```|\z)", RegexOptions.IgnoreCase)]
    private static partial Regex Fences();
}
