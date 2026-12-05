using System.Text.Json;
using Fermata.Agent.Prompts;

namespace Fermata.Agent.Tests;

public sealed class JsonBlockExtractorTests
{
    [Theory]
    [InlineData("Explanation\n```JSON\r\n{\"value\":\"in a fence\"}\r\n```\nbye", "in a fence")]
    [InlineData("{\"value\":\"a brace } in a string\"}\ntrailing words", "a brace } in a string")]
    [InlineData("Malformed {bad}! Recovery: {\"value\":\"found\",}", "found")]
    [InlineData("```json\n{\"value\":\"unclosed fence\"}", "unclosed fence")]
    public void ReadsBestAvailableJsonBlock(string input, string expected) =>
        Assert.Equal(expected, JsonBlockExtractor.Extract(input).GetProperty("value").GetString());

    [Fact]
    public void RejectsUnrecoverableJson() =>
        Assert.Throws<JsonException>(() => JsonBlockExtractor.Extract("```json\n{broken\n```"));
}
