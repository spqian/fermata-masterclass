using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fermata.Core.Serialization;

internal sealed class ScoreMapPitchConverter : JsonConverter<IReadOnlyList<int>>
{
    public override IReadOnlyList<int> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.Number => [reader.GetInt32()],
            JsonTokenType.StartArray => JsonSerializer.Deserialize<int[]>(ref reader, options)!,
            _ => throw new JsonException("A score-map pitch must be a MIDI number or a list of MIDI numbers.")
        };

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<int> value, JsonSerializerOptions options)
    {
        // The v2 player expects a scalar for single notes and an array for chords.
        if (value.Count == 1)
            writer.WriteNumberValue(value[0]);
        else
            JsonSerializer.Serialize(writer, value.ToArray(), options);
    }
}
