using Fermata.Core.Models;

namespace Fermata.Agent.Services;

internal static class UsageSummary
{
    internal static LlmUsageRecord? Combine(string model, string stage, IReadOnlyList<LlmUsageRecord> usage,
        IReadOnlyList<ToolCallAudit> audits) => usage.Count == 0 ? null : new()
    {
        Provider = "gemini", Model = model, Stage = stage,
        InputTokens = usage.Sum(turn => turn.InputTokens), OutputTokens = usage.Sum(turn => turn.OutputTokens),
        CachedTokens = usage.Sum(turn => turn.CachedTokens),
        EstimatedCostUsd = usage.All(turn => turn.EstimatedCostUsd.HasValue) ? usage.Sum(turn => turn.EstimatedCostUsd) : null,
        ToolCalls = audits, Turns = usage.Count, Timestamp = DateTimeOffset.UtcNow
    };
}
