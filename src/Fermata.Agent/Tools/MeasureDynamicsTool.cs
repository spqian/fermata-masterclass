using System.Text.Json;
using Fermata.Agent.Prompts;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;

namespace Fermata.Agent.Tools;

public sealed class MeasureDynamicsTool(IObjectStorage storage) : IAgentTool
{
    public string Name => "measure_dynamics";
    public GeminiToolDeclaration Declaration { get; } = ToolData.Declare("measure_dynamics",
        "Measure RMS loudness in a 0.1–30 second phrase window, relative to the window peak (not calibrated SPL).",
        ToolData.WindowSchema);
    public bool IsEnabledFor(InstrumentProfile profile) => true;
    public bool IsAvailable(AgentToolContext context) => context.Grounded && context.AudioKey is not null;

    public async Task<IReadOnlyList<GeminiPart>> ExecuteAsync(AgentToolContext context, JsonElement args, CancellationToken ct)
    {
        if (ToolData.Window(args, 30) is not { } window || context.AudioKey is not { } key)
            return ToolData.Error("Supply a 0.1–30 second window and a PCM audio artifact.");
        var samples = await WaveEnvelope.ReadAsync(storage, key, window.Start, window.End, .2, ct);
        if (samples.Count == 0)
            return ToolData.Error("No audio samples exist in that window.");
        var peak = samples.MaxBy(sample => sample.Dbfs)!;
        var active = samples.Select(sample => sample.Dbfs).Where(db => db > Math.Max(-75, peak.Dbfs - 45)).Order().ToArray();
        return [ToolData.Json(new
        {
            window.Start, window.End, peak,
            dynamicRangeDb = active.Length == 0 ? (double?)null : Math.Round(Percentile(active, .9) - Percentile(active, .1), 1),
            envelope = samples.Select(sample => new { sample.TimeSec, RelativeDb = Math.Round(sample.Dbfs - peak.Dbfs, 1) }),
            method = "200 ms RMS per channel-sample; active P90–P10; dBFS, not acoustic SPL"
        })];
    }

    private static double Percentile(double[] sorted, double p)
    {
        var index = (sorted.Length - 1) * p;
        var lower = (int)index;
        return sorted[lower] + (sorted[(int)Math.Ceiling(index)] - sorted[lower]) * (index - lower);
    }
}
