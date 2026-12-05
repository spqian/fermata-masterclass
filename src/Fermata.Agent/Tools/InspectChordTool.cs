using System.Text.Json;
using Fermata.Agent.Prompts;
using Fermata.Core.Models;

namespace Fermata.Agent.Tools;

public sealed class InspectChordTool : IAgentTool
{
    public string Name => "inspect_chord";
    public GeminiToolDeclaration Declaration { get; } = ToolData.Declare("inspect_chord",
        "Inspect keyboard chord pitches, top-voice projection, attack spread and pedal residue by measure and/or timestamp.",
        """{"type":"object","properties":{"measure":{"type":"integer"},"time_sec":{"type":"number"}}}""");
    public bool IsEnabledFor(InstrumentProfile profile) => profile.HasKeyboardVoicing;

    public Task<IReadOnlyList<GeminiPart>> ExecuteAsync(AgentToolContext context, JsonElement args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var measure = ToolData.Int(args, "measure");
        var time = ToolData.Number(args, "time_sec");
        return Task.FromResult(measure is null && time is null ? ToolData.Error("Supply measure or time_sec.")
            : Inspect(context, measure, time));
    }

    private static IReadOnlyList<GeminiPart> Inspect(AgentToolContext context, int? measure, double? time)
    {
        var chords = (context.Voicing?.Chords ?? []).Where(chord => measure is null || chord.Measure == measure)
            .Where(chord => time is null || Math.Abs(chord.StartSec - time.Value) <= .3)
            .OrderBy(chord => time is null ? chord.StartSec : Math.Abs(chord.StartSec - time.Value)).Take(time is null ? 12 : 1)
            .ToArray();
        var notes = (context.ScoreMap?.Notes ?? []).Where(note => note.PitchMidi.Count > 1 &&
            (measure is null || note.Measure == measure) &&
            (time is null || Math.Abs((note.PerfTime ?? note.StartSec ?? double.PositiveInfinity) - time.Value) <= .3)).Take(12).ToArray();
        return chords.Length + notes.Length == 0 ? ToolData.Error("No chord evidence matched this location.")
            : [ToolData.Json(new { chords, notes, scoreStatus = "candidate; verify with read_score" })];
    }
}
