using Fermata.Core.Abstractions;
using Fermata.Core.Models;

namespace Fermata.Score;

public sealed class ScoreMapBuilder : IScoreMapBuilder
{
    public ScoreMap Build(ScorePrepResult prep, VerifiedScore score, AlignmentResult alignment)
    {
        var systems = prep.Pages.SelectMany(p => p.Systems.Select(s =>
            s with { Page = s.Page ?? p.Page })).Select((s, i) => s with { System = s.System ?? i + 1 }).ToArray();
        var anchors = new AlignmentLookup(alignment, score.Notes);
        var bars = systems.SelectMany(s => ScoreCropper.BarsFor(s).Select(b => MakeBar(s, b, anchors))).ToArray();
        var byMeasure = bars.ToLookup(b => b.Measure);
        var notes = score.Notes.GroupBy(n => n.Measure).OrderBy(g => g.Key)
            .SelectMany(g => MakeNotes(g, byMeasure[g.Key].FirstOrDefault(), anchors)).ToArray();
        var measures = bars.Select(b => b.Measure).Concat(notes.Select(n => n.Measure)).Distinct().Order().ToArray();
        var played = alignment.MeasureTimestamps.Select(m => m.Measure)
            .Concat(alignment.Notes.Select(n => n.Measure).OfType<int>())
            .Concat(notes.Where(n => n.PerfTime is not null).Select(n => n.Measure)).Distinct().Order().ToArray();
        return new ScoreMap
        {
            MasterclassId = score.MasterclassId, Notes = notes, Systems = systems, Bars = bars,
            TotalMeasures = measures.Length, PlayedMeasures = played,
            FirstMeasure = alignment.FirstMeasure ?? First(played) ?? First(measures),
            LastMeasure = alignment.LastMeasure ?? Last(played) ?? Last(measures),
            AlignmentSource = played.Length > 0 ? "audio_truth" : null
        };
    }

    private static ScoreBar MakeBar(ScoreSystem system, ScorePrepBar bar, AlignmentLookup alignment)
    {
        var box = system.Bbox;
        var x = bar.XFracStart;
        var end = bar.XFracEnd;
        var relative = box is { W: > 0 }
            ? new[] { Fraction((x - box.X) / box.W), Fraction((end - box.X) / box.W) }
            : [x, end];
        var (startTime, endTime) = alignment.BarTimes(bar.BarNumber);
        return new ScoreBar
        {
            Measure = bar.BarNumber, MidiMeasure = bar.BarNumber, Page = system.Page, System = system.System,
            SystemIndex = system.SystemIndex, SystemOnPage = system.SystemOnPage, Image = system.Image,
            XFracStart = x, XFracEnd = end, HighlightXFrac = relative, SystemBbox = box,
            Bbox = box is null ? null : new BoundingBox(x, box.Y, end - x, box.H),
            StartSec = startTime, EndSec = endTime
        };
    }

    private static IEnumerable<ScoreMapNote> MakeNotes(IEnumerable<VerifiedNote> notes, ScoreBar? bar, AlignmentLookup lookup)
    {
        var onsets = notes.GroupBy(n => n.BeatInBar).OrderBy(g => g.Key).ToArray();
        var x = bar?.HighlightXFrac?[0];
        var width = bar?.HighlightXFrac?[1] - x;
        return onsets.SelectMany((g, i) => g.Select(n => MakeNote(n, bar, lookup.Find(n),
            x + i * width / onsets.Length, x + (i + 1) * width / onsets.Length)));
    }

    private static ScoreMapNote MakeNote(VerifiedNote note, ScoreBar? bar, AlignedNote? alignment, double? x, double? end) =>
        new()
        {
            NoteId = note.NoteId, Measure = note.Measure, MidiMeasure = note.Measure, BeatInBar = note.BeatInBar,
            PitchMidi = note.PitchMidi, Names = note.Names, Page = bar?.Page, System = bar?.System,
            SystemIndex = bar?.SystemIndex, XFrac = x, XFracEnd = end, ScoreTime = alignment?.ScoreTimeSec,
            PerfTime = alignment?.PerformedTimeSec, StartSec = alignment?.PerformedTimeSec,
            EndSec = alignment is null ? null : alignment.PerformedTimeSec + alignment.DwellSec
        };

    private static double Fraction(double value) => Math.Clamp(value, 0, 1);
    private static int? First(int[] values) => values.Length == 0 ? null : values[0];
    private static int? Last(int[] values) => values.Length == 0 ? null : values[^1];

    private sealed class AlignmentLookup(AlignmentResult alignment, IReadOnlyList<VerifiedNote> notes)
    {
        private readonly ILookup<string?, AlignedNote> byId = alignment.Notes.ToLookup(n => n.NoteId);
        private readonly ILookup<int?, AlignedNote> byMeasure = IndexMeasures(alignment, notes);
        private readonly ILookup<int, MeasureTimestamp> timestamps = alignment.MeasureTimestamps.ToLookup(m => m.Measure);

        public AlignedNote? Find(VerifiedNote note) =>
            Preferred(byId[note.NoteId], note) ?? Preferred(byMeasure[note.Measure].Where(n =>
                n.BeatInBar is { } beat && Math.Abs(beat - note.BeatInBar) < .005 &&
                ((n.ScoreMidiPitch is { } p && note.PitchMidi.Contains(p)) || n.PitchesMidi.Intersect(note.PitchMidi).Any())), note);

        public (double? Start, double? End) BarTimes(int measure)
        {
            var anchor = timestamps[measure].FirstOrDefault();
            var notes = byMeasure[measure];
            var start = anchor?.Start ?? notes.Select(n => (double?)n.PerformedTimeSec).Min();
            var end = anchor?.End ?? (start is not null ? timestamps[measure + 1].FirstOrDefault()?.Start : null)
                ?? notes.Select(n => (double?)(n.PerformedTimeSec + n.DwellSec)).Max();
            return (start, end);
        }

        private static ILookup<int?, AlignedNote> IndexMeasures(AlignmentResult alignment, IReadOnlyList<VerifiedNote> notes)
        {
            var measures = notes.ToLookup(n => n.NoteId);
            return alignment.Notes.ToLookup(n => n.Measure ?? measures[n.NoteId ?? ""].FirstOrDefault()?.Measure);
        }

        private static AlignedNote? Preferred(IEnumerable<AlignedNote> rows, VerifiedNote note) => rows
            .Where(n => n.Measure is null || n.Measure == note.Measure)
            .Where(n => n.StaffIndex is null || note.StaffIndex is null || n.StaffIndex == note.StaffIndex)
            .OrderByDescending(n => n.Matched).ThenBy(n => n.PerformedTimeSec).FirstOrDefault();
    }
}
