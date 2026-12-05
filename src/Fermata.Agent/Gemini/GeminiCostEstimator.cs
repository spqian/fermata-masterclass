using System.Text.Json;
using Fermata.Core.Models;

namespace Fermata.Agent.Gemini;

public sealed class GeminiCostEstimator
{
    private static readonly (string Prefix, decimal Input, decimal Output, decimal Cache)[] Rates =
    [
        ("gemini-4-neon", 2.50m, 15m, .25m), ("gemini-4-carbon", .50m, 3m, .05m),
        ("gemini-4-hydrogen", .15m, .60m, .015m),
        ("gemini-3.1-flash-lite", .25m, 1.50m, .025m), ("gemini-3-flash", .50m, 3m, .05m),
        ("gemini-3.1-pro", 2m, 12m, .20m), ("gemini-3-pro", 2m, 12m, .20m),
        ("gemini-2.5-flash-lite", .10m, .40m, .01m), ("gemini-2.5-flash", .30m, 2.50m, .03m),
        ("gemini-2.5-pro", 1.25m, 10m, .125m), ("gemini-2.0-flash", .10m, .40m, .025m)
    ];

    public decimal? EstimateUsd(string model, int? inputTokens, int? outputTokens, int? cachedTokens = null)
    {
        var (prefix, input, output, cache) = Rates.FirstOrDefault(rate => model.StartsWith(rate.Prefix, StringComparison.Ordinal));
        if (prefix is null || inputTokens is not >= 0 || outputTokens is not >= 0)
            return null;
        var cached = Math.Clamp(cachedTokens ?? 0, 0, inputTokens.Value);
        var premium = inputTokens > 200_000 && prefix.EndsWith("-pro", StringComparison.Ordinal);
        return ((inputTokens - cached) * input * (premium ? 2 : 1)
            + cached * cache * (premium ? 2 : 1)
            + outputTokens * (premium ? 15m : output)) / 1_000_000m;
    }

    internal LlmUsageRecord Read(string model, JsonElement usage)
    {
        var input = GeminiWire.Int(usage, "promptTokenCount");
        var output = (GeminiWire.Int(usage, "candidatesTokenCount") ?? 0) + (GeminiWire.Int(usage, "thoughtsTokenCount") ?? 0);
        var cached = GeminiWire.Int(usage, "cachedContentTokenCount");
        return new LlmUsageRecord
        {
            Provider = "gemini", Model = model, InputTokens = input, OutputTokens = output,
            CachedTokens = cached, EstimatedCostUsd = EstimateUsd(model, input, output, cached),
            Timestamp = DateTimeOffset.UtcNow
        };
    }
}
