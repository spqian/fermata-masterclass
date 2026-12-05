using System.Numerics;
using Fermata.Audio.Dsp;
using Fermata.Core.Models;

namespace Fermata.Audio.Alignment;

public sealed class ScoreAligner
{
    private const double ExtraPenalty = 0.45;
    private const double MissingPenalty = 0.9;
    private const double ConsecutiveMatchBonus = 0.65;
    private const double ChordWindow = 0.035;
    private const double OctaveMatchWeight = 0.55;
    private const int SeedSampleCount = 36;
    private const int SeedSubdivisions = 4;
    private static readonly double[] TempoSeeds = [0.35, 0.55, 0.8, 1.1, 1.5, 2.1, 2.9, 3.9, 5.2, 6.5, 7.6, 9.0];
    private static readonly double[] SeedRatios = TempoSeeds.Zip(TempoSeeds.Skip(1), (a, b) => Enumerable.Range(0, SeedSubdivisions)
        .Select(i => a + (b - a) * i / SeedSubdivisions)).SelectMany(x => x).Append(TempoSeeds[^1]).ToArray();
    private sealed record Played(double Time, TranscribedNote[] Notes, int[] Pitches)
    {
        public uint PitchClasses { get; } = PitchClassMask(Pitches);
    }
    private readonly record struct Search(double BaseRadius, double RadiusGrowth, double MaxRadius,
        double ResidualWeight, double ResidualCap, double ResidualLimit)
    {
        public double Radius(double elapsed) => Math.Min(MaxRadius, BaseRadius + RadiusGrowth * elapsed);
    }
    private static readonly Search InitialSearch = new(8, 0.12, 20, 0.25, 8, 20);
    private static readonly Search RefinedSearch = new(4, 0.06, 8, 0.65, 4, 8);
    private enum Move : byte { Start, Match, FirstMatch, Extra, Missing }
    private readonly record struct Cell(double Score, Move Move)
    {
        public static Cell Unreachable => new(double.NegativeInfinity, Move.Start);
    }
    private sealed record Band(int First, Cell[] Cells)
    {
        public int Last => First + Cells.Length - 1;
        public Cell At(int column) => column >= First && column <= Last ? Cells[column - First] : Cell.Unreachable;
    }

    public AlignmentResult Align(IReadOnlyList<TranscribedNote> notes, VerifiedScore score, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var played = Group(notes);
        var written = ScoreTimeline.Build(score);
        if (played.Length == 0 || written.Length == 0)
            return Result(played.Select((p, i) => ToAligned(p, null, i, null)).ToArray(), null);
        var times = written.Select(w => w.Time).ToArray();
        double span = (played[^1].Time - played[0].Time) / Math.Max(0.5, times[^1] - times[0]);
        var map = Seed(played, written, times, Math.Clamp(span, TimeMap.MinSlope, TimeMap.MaxSlope), ct);
        var indices = Match(played, written, times, map, InitialSearch, ct);
        for (int pass = 0; pass < 2; pass++)
        {
            map = Refit(map, played, times, indices);
            indices = Match(played, written, times, map, RefinedSearch, ct);
        }
        map = Refit(map, played, times, indices);
        var rows = played.Select((p, i) => ToAligned(p, indices[i] >= 0 ? written[indices[i]] : null, i, map)).ToArray();
        return Result(rows, map);
    }

    private static Played[] Group(IReadOnlyList<TranscribedNote> notes)
    {
        var ordered = notes.Where(n => double.IsFinite(n.StartSec) && double.IsFinite(n.EndSec) && n.EndSec > n.StartSec)
            .OrderBy(n => n.StartSec).ToArray();
        var groups = new List<Played>();
        for (int first = 0; first < ordered.Length;)
        {
            int next = first + 1;
            while (next < ordered.Length && ordered[next].StartSec - ordered[first].StartSec <= ChordWindow) next++;
            var chord = ordered[first..next];
            groups.Add(new(chord[0].StartSec, chord, chord.Select(n => n.PitchMidi).Distinct().Order().ToArray()));
            first = next;
        }
        return groups.ToArray();
    }

    private static TimeMap Seed(Played[] played, ScoreEvent[] written, double[] times, double span, CancellationToken ct)
    {
        var sample = SeedSamples(played);
        var anchors = played.Take(3).Select(p => p.Notes.MaxBy(Salience)!).ToArray();
        double anchorStrength = anchors.Max(Salience);
        var pitchClasses = written.Select(w => PitchClassMask(w.Pitches)).ToArray();
        double bestRatio = span, bestOffset = played[0].Time - span * times[0];
        double bestScore = Rate(bestRatio, bestOffset);
        for (int j = 0; j < written.Length; j++)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var anchor in anchors)
            {
                if ((PitchClass(anchor.PitchMidi) & pitchClasses[j]) == 0) continue;
                double weight = anchorStrength > 0 ? Salience(anchor) / anchorStrength : 1;
                if (weight < 0.25) continue;
                double duration = written[j].Notes.Where(n => n.PitchMidi.Any(p => PitchClass(p) == PitchClass(anchor.PitchMidi)))
                    .Max(n => n.DurationBeats ?? 1) * ScoreTimeline.SecondsPerBeat;
                foreach (double ratio in SeedRatios)
                {
                    double offset = anchor.StartSec - ratio * times[j];
                    double length = anchor.EndSec - anchor.StartSec;
                    double support = weight * Math.Clamp(duration * ratio / length, 0, 1);
                    double rating = Rate(ratio, offset) + 0.1 * sample.Length * support;
                    if (rating > bestScore) (bestRatio, bestOffset, bestScore) = (ratio, offset, rating);
                }
            }
        }
        return TimeMap.Linear(bestRatio, bestOffset);

        double Rate(double ratio, double offset)
        {
            double rating = -0.01 * Math.Abs(Math.Log(ratio));
            foreach (var n in sample)
                rating += SeedScore(n.PitchMidi, (n.StartSec - offset) / ratio, written, times, pitchClasses);
            return rating;
        }
    }

    private static TranscribedNote[] SeedSamples(Played[] played)
    {
        if (played.Length <= SeedSampleCount) return played.Select(p => p.Notes.MaxBy(Salience)!).ToArray();
        var notes = played.SelectMany(p => p.Notes).ToArray();
        var sample = new List<TranscribedNote>(SeedSampleCount);
        double step = (played[^1].Time - played[0].Time) / SeedSampleCount;
        // Take one salient attack from each time slice so bursts of DSP overtones don't dominate the seed.
        for (int first = 0, bin = 0; bin < SeedSampleCount; bin++)
        {
            double end = bin == SeedSampleCount - 1 ? double.PositiveInfinity : played[0].Time + (bin + 1) * step;
            TranscribedNote? best = null;
            for (; first < notes.Length && notes[first].StartSec < end; first++)
                if (best is null || Salience(notes[first]) > Salience(best)) best = notes[first];
            if (best is not null) sample.Add(best);
        }
        return sample.ToArray();
    }

    private static double Salience(TranscribedNote n) =>
        n.Amplitude * Math.Sqrt(Math.Min(2, n.EndSec - n.StartSec)) * Math.Pow(2, -n.PitchMidi / 24.0);

    private static double SeedScore(int pitch, double scoreTime, ScoreEvent[] written, double[] times, uint[] pitchClasses)
    {
        const double window = 0.5;
        int first = LowerBound(times, scoreTime - window);
        int last = LowerBound(times, scoreTime + window);
        double best = 0;
        uint pitchClass = PitchClass(pitch);
        for (int j = first; j < last; j++)
        {
            if ((pitchClasses[j] & pitchClass) == 0) continue;
            double similarity = Array.BinarySearch(written[j].Pitches, pitch) >= 0 ? 1 : OctaveMatchWeight;
            best = Math.Max(best, similarity * (1 - Math.Abs(scoreTime - times[j]) / window));
        }
        return best;
    }

    private static int[] Match(Played[] played, ScoreEvent[] written, double[] times, TimeMap map, Search search, CancellationToken ct)
    {
        // A stretched segment may smooth over a gap, so trust its timing less than its pitch chain.
        double scale = Math.Max(1, map.TempoRatio);
        var predictions = written.Select(w => (Time: map.At(w.Time), Scale: Math.Min(1, map.TempoRatio / map.SlopeAt(w.Time)),
            PitchClasses: PitchClassMask(w.Pitches))).ToArray();
        var bands = new Band[played.Length];
        for (int i = 0; i < played.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            double time = played[i].Time;
            double radius = scale * search.Radius((time - played[0].Time) / scale);
            int first = LowerBound(times, map.InverseAt(time - radius)) + 1;
            int last = LowerBound(times, map.InverseAt(time + radius));
            var row = bands[i] = new(first, new Cell[Math.Max(0, last - first + 1)]);
            for (int j = row.First; j <= row.Last; j++)
            {
                var prediction = predictions[j - 1];
                double residual = Math.Abs(time - prediction.Time) / scale;
                double penalty = search.ResidualWeight * Math.Min(residual * prediction.Scale, search.ResidualCap);
                double similarity = Compatibility(played[i], written[j - 1], prediction.PitchClasses);
                row.Cells[j - first] = Choose(similarity, penalty, residual < search.ResidualLimit, i, j,
                    i > 0 ? bands[i - 1] : null, row);
            }
        }
        return Trace(bands);
    }

    private static Cell Choose(double similarity, double penalty, bool withinLimit,
        int i, int j, Band? previous, Band current)
    {
        var diagonal = previous?.At(j - 1) ?? Cell.Unreachable;
        // A pitch chain is stronger evidence than an isolated pitch near a smoothed-over gap.
        double continuation = diagonal.Score + (diagonal.Move is Move.Match or Move.FirstMatch ? ConsecutiveMatchBonus : 0);
        bool newPath = continuation < -i * ExtraPenalty;
        double from = newPath ? -i * ExtraPenalty : continuation;
        double match = similarity > 0 && withinLimit ? from + 2.8 * similarity - penalty : double.NegativeInfinity;
        double extra = (previous?.At(j).Score ?? double.NegativeInfinity) - ExtraPenalty;
        double missing = current.At(j - 1).Score - MissingPenalty;
        if (match >= extra && match >= missing) return new(match, newPath ? Move.FirstMatch : Move.Match);
        return extra >= missing ? new(extra, Move.Extra) : new(missing, Move.Missing);
    }

    private static int[] Trace(Band[] bands)
    {
        int[] indices = Enumerable.Repeat(-1, bands.Length).ToArray();
        var best = EndOfPath(bands);
        for (int i = best.Row, j = best.Col; i >= 0 && j > 0;)
        {
            var cell = bands[i].At(j);
            if (!double.IsFinite(cell.Score)) break;
            if (cell.Move is Move.Match or Move.FirstMatch) indices[i] = j - 1;
            if (cell.Move == Move.FirstMatch) break;
            (i, j) = cell.Move switch { Move.Match => (i - 1, j - 1), Move.Extra => (i - 1, j), _ => (i, j - 1) };
        }
        return indices;
    }

    private static (int Row, int Col) EndOfPath(Band[] bands)
    {
        int bestRow = -1, bestColumn = 0;
        double best = -bands.Length * ExtraPenalty;
        for (int i = 0; i < bands.Length; i++)
        {
            var row = bands[i];
            int column = Enumerable.Range(row.First, row.Cells.Length).DefaultIfEmpty(row.First).MaxBy(j => row.At(j).Score);
            double score = row.At(column).Score - (bands.Length - 1 - i) * ExtraPenalty;
            if (score <= best) continue;
            (bestRow, bestColumn, best) = (i, column, score);
        }
        return (bestRow, bestColumn);
    }

    private static TimeMap Refit(TimeMap map, Played[] played, double[] times, int[] indices) =>
        map.Refit(indices.Select((j, i) => (j, i)).Where(p => p.j >= 0)
            .Select(p => new TimeMap.Knot(times[p.j], played[p.i].Time)).ToArray());

    private static uint PitchClass(int pitch) => 1u << (pitch % 12);

    private static uint PitchClassMask(int[] pitches)
    {
        uint mask = 0;
        foreach (int pitch in pitches) mask |= PitchClass(pitch);
        return mask;
    }

    private static double Compatibility(Played p, ScoreEvent s, uint scoreClasses)
    {
        if (s.Pitches.Length == 0) return 0.35;
        uint additional = p.PitchClasses & scoreClasses;
        if (additional == 0) return 0;
        int exact = 0;
        for (int i = 0, j = 0; i < p.Pitches.Length && j < s.Pitches.Length;)
        {
            int played = p.Pitches[i], written = s.Pitches[j];
            if (played == written)
            {
                exact++;
                additional &= ~PitchClass(played);
            }
            if (played <= written) i++;
            if (played >= written) j++;
        }
        return Math.Min(1, (exact + OctaveMatchWeight * BitOperations.PopCount(additional)) / Math.Max(p.Pitches.Length, s.Pitches.Length));
    }

    private static int LowerBound(double[] times, double time)
    {
        int result = Array.BinarySearch(times, time);
        return result < 0 ? ~result : result;
    }

    private static AlignedNote ToAligned(Played p, ScoreEvent? s, int index, TimeMap? map)
    {
        int[] scorePitches = [];
        if (s is { Pitches.Length: > 0 })
        {
            scorePitches = p.Pitches.Intersect(s.Pitches).ToArray();
            if (scorePitches.Length == 0)
                scorePitches = s.Pitches.Where(m => (p.PitchClasses & PitchClass(m)) != 0).ToArray();
        }
        var matching = s?.Notes.FirstOrDefault(n => n.PitchMidi.Intersect(scorePitches).Any()) ?? s?.Notes.FirstOrDefault();
        var pitches = scorePitches.Length > 0 ? scorePitches : p.Pitches;
        double? expected = s is not null && map is not null ? map.At(s.Time) : null;
        return new()
        {
            StateIdx = index, PerformedTimeSec = p.Time, DwellSec = p.Notes.Max(n => n.EndSec) - p.Time,
            Amplitude = p.Notes.Max(n => n.Amplitude), PitchesMidi = pitches, Names = pitches.Select(Name).ToArray(),
            NoteId = matching?.NoteId, Measure = matching?.Measure, BeatInBar = matching?.BeatInBar, StaffIndex = matching?.StaffIndex,
            ScoreMidiPitch = scorePitches.Length > 0 ? scorePitches[0] : null, ScoreTimeSec = s?.Time,
            TimingOffsetMs = (p.Time - expected) * 1000,
            ExpectedPerfDuration = s is not null && map is not null && matching?.DurationBeats is double beats
                ? map.At(s.Time + beats * ScoreTimeline.SecondsPerBeat) - expected : null,
            Matched = s is not null, MatchedToWildcard = s is { Pitches.Length: 0 }, Confidence = s is null ? null : "high"
        };
    }

    private static string Name(int midi) => $"{SpectralMath.PitchClassName(midi)}{midi / 12 - 1}";

    private static AlignmentResult Result(AlignedNote[] rows, TimeMap? map)
    {
        var played = rows.Where(n => n.Measure.HasValue && !n.MatchedToWildcard).ToArray();
        var bars = played.GroupBy(n => n.Measure!.Value).Select(g => new MeasureTimestamp(g.Key,
            g.Min(n => n.PerformedTimeSec), g.Max(n => n.PerformedTimeSec + n.DwellSec))).ToArray();
        return new()
        {
            Notes = rows, FirstMeasure = bars.FirstOrDefault()?.Measure, LastMeasure = bars.LastOrDefault()?.Measure,
            TempoRatio = bars.Length > 0 ? map?.TempoRatio : null, MeasureTimestamps = bars
        };
    }
}
