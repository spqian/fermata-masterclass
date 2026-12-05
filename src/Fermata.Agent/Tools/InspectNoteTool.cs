using System.Text.Json;
using Fermata.Agent.Prompts;
using Fermata.Core.Models;

namespace Fermata.Agent.Tools;

public sealed class InspectNoteTool : IAgentTool
{
    public string Name => "inspect_note";
    public GeminiToolDeclaration Declaration { get; } = ToolData.Declare("inspect_note",
        "Look up a note by note_id or measure and beat; returns tuning reference, cents by temperament, vibrato, timing and provenance.",
        """{"type":"object","properties":{"note_id":{"type":"string"},"measure":{"type":"integer"},"beat":{"type":"number"}}}""");
    public bool IsEnabledFor(InstrumentProfile profile) => profile.HasIntonation;

    public Task<IReadOnlyList<GeminiPart>> ExecuteAsync(AgentToolContext context, JsonElement args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var id = ToolData.Text(args, "note_id");
        var measure = ToolData.Int(args, "measure");
        var beat = ToolData.Number(args, "beat");
        return Task.FromResult(!string.IsNullOrWhiteSpace(id) || measure is not null && beat is not null
            ? Inspect(context, id, measure, beat) : ToolData.Error("Supply note_id or measure and beat."));
    }

    private static IReadOnlyList<GeminiPart> Inspect(AgentToolContext context, string? id, int? measure, double? beat)
    {
        bool Match(string? noteId, int? bar, double? position) => !string.IsNullOrWhiteSpace(id)
            ? noteId == id : bar == measure && Math.Abs((position ?? double.PositiveInfinity) - beat!.Value) <= .02;
        var score = context.VerifiedScore?.Notes.Where(note => Match(note.NoteId, note.Measure, note.BeatInBar)).ToArray() ?? [];
        var timing = context.Alignment?.Notes.Where(note => Match(note.NoteId, note.Measure, note.BeatInBar)).ToArray() ?? [];
        var mapped = context.ScoreMap?.Notes.Where(note => Match(note.NoteId, note.Measure, note.BeatInBar)).ToArray() ?? [];
        var pitch = context.Intonation?.Events.Where(note => Match(note.NoteId, note.Measure, note.BeatInBar)).ToArray() ?? [];
        return score.Length + timing.Length + mapped.Length + pitch.Length == 0
            ? ToolData.Error("No evidence was found for this note.")
            : [ToolData.Json(new { score, timing, mapped, pitch, context.Intonation?.EstimatedA4Hz, scoreStatus = "candidate; verify with read_score" })];
    }
}
