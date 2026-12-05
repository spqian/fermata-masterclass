using System.Text.Json;
using Fermata.Agent.Prompts;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;

namespace Fermata.Agent.Tools;

public sealed class MeasureTrillTool(IObjectStorage storage) : IAgentTool
{
    public string Name => "measure_trill";
    public GeminiToolDeclaration Declaration { get; } = ToolData.Declare("measure_trill",
        "Estimate attack rate (Hz) and inter-onset evenness in a 0.1–10 second ornament window; does not prove pitch alternation.",
        ToolData.WindowSchema);
    public bool IsEnabledFor(InstrumentProfile profile) => true;
    public bool IsAvailable(AgentToolContext context) => context.Grounded &&
        (context.AudioKey is not null || context.Onsets.Count > 0 || context.Alignment is not null);

    public async Task<IReadOnlyList<GeminiPart>> ExecuteAsync(AgentToolContext context, JsonElement args, CancellationToken ct)
    {
        if (ToolData.Window(args, 10) is not { } window)
            return ToolData.Error("Supply a 0.1–10 second ornament window.");
        var onsets = InWindow(context.Onsets, window);
        var source = "detected_onsets";
        if (onsets.Length < 3 && context.AudioKey is { } key)
        {
            source = "waveform_attack_estimate";
            var envelope = await WaveEnvelope.ReadAsync(storage, key, window.Start, window.End, .01, ct);
            onsets = DetectAttacks(envelope);
        }
        if (onsets.Length < 3)
        {
            source = "aligned_attacks";
            onsets = InWindow((context.Alignment?.Notes ?? []).Where(note => note.Matched)
                .Select(note => note.PerformedTimeSec), window);
        }
        if (onsets.Length < 3)
            return ToolData.Error("Fewer than three distinct attacks; rate and evenness are not reliable.");
        var intervals = onsets.Zip(onsets.Skip(1), (left, right) => right - left).ToArray();
        var mean = intervals.Average();
        var deviation = Math.Sqrt(intervals.Average(interval => Math.Pow(interval - mean, 2)));
        return [ToolData.Json(new { onsets, source, AttackRateHz = 1 / mean, IoiStdDevMs = deviation * 1000,
            IoiVariation = deviation / mean, caveat = "Attacks per second, not full alternation cycles; verify pitches separately." })];
    }

    private static double[] InWindow(IEnumerable<double> times, (double Start, double End) window) =>
        times.Where(time => time >= window.Start && time <= window.End).Select(time => Math.Round(time, 3)).Distinct().Order().ToArray();

    private static double[] DetectAttacks(IReadOnlyList<EnvelopeSample> envelope)
    {
        var result = new List<double>();
        for (var index = 1; index < envelope.Count; index++)
        {
            var point = envelope[index];
            if (point.Dbfs > -60 && point.Dbfs - envelope[index - 1].Dbfs >= 5 &&
                (result.Count == 0 || point.TimeSec - result[^1] >= .05))
                result.Add(point.TimeSec);
        }
        return result.ToArray();
    }
}
