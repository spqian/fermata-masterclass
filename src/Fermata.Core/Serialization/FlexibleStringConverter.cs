using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fermata.Core.Serialization;

internal sealed class FlexibleStringConverter : JsonConverter<string>
{
    public override bool HandleNull => true;

    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return reader.GetString()!;
        if (reader.TokenType == JsonTokenType.Null)
            return "";
        if (reader.TokenType == JsonTokenType.Number)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            return doc.RootElement.GetRawText();
        }
        if (reader.TokenType == JsonTokenType.True)
            return "true";
        if (reader.TokenType == JsonTokenType.False)
            return "false";
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("Expected a string, number, boolean, null, or an array of strings.");

        var lines = new List<string>();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
                return string.Join("\n", lines);
            if (reader.TokenType != JsonTokenType.String)
                throw new JsonException("Expected a string in the array.");
            lines.Add(reader.GetString()!);
        }

        throw new JsonException("Expected the end of the string array.");
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);
}
