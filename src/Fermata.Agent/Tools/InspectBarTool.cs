using System.Text.Json;
using Fermata.Agent.Prompts;
using Fermata.Core.Models;

namespace Fermata.Agent.Tools;

public sealed class InspectBarTool : IAgentTool
{
    public string Name => "inspect_bar";
    public GeminiToolDeclaration Declaration { get; } = ToolData.Declare("inspect_bar",
        "Find score candidates, aligned note timing, pitch evidence (if applicable) and rhythm for one bar.",
        """{"type":"object","properties":{"measure":{"type":"integer"}},"required":["measure"]}""");
    public bool IsEnabledFor(InstrumentProfile profile) => true;

    public Task<IReadOnlyList<GeminiPart>> ExecuteAsync(AgentToolContext context, JsonElement args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(ToolData.Int(args, "measure") is { } measure ? Inspect(context, measure)
            : ToolData.Error("Supply the measure number."));
    }

    private static IReadOnlyList<GeminiPart> Inspect(AgentToolContext context, int measure)
    {
        var score = context.VerifiedScore?.Notes.Where(note => note.Measure == measure).ToArray() ?? [];
        var aligned = context.Alignment?.Notes.Where(note => note.Measure == measure).ToArray() ?? [];
        var mapped = context.ScoreMap?.Notes.Where(note => note.Measure == measure).ToArray() ?? [];
        var intonation = context.Profile.HasIntonation
            ? context.Intonation?.Events.Where(note => note.Measure == measure).ToArray() : null;
        var rhythm = context.Rhythm?.PerBar.FirstOrDefault(bar => bar.Measure == measure);
        var time = context.ScoreMap?.Bars.FirstOrDefault(bar => bar.Measure == measure);
        return score.Length + aligned.Length + mapped.Length + (intonation?.Length ?? 0) == 0 && rhythm is null && time is null
            ? ToolData.Error("No evidence was found for this measure.")
            : [ToolData.Json(new { measure, score, aligned, mapped, intonation, rhythm, time, scoreStatus = "candidate; verify with read_score" })];
    }
}
