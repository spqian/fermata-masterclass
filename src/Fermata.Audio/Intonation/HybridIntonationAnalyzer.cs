using Fermata.Audio.Dsp;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Fermata.Audio.Intonation;

public sealed record PitchClassDistribution(double MedianCents, double P10, double P90, double Spread);

public sealed class HybridIntonationAnalyzer(
    [FromKeyedServices(IntonationMethod.Swiftf0)] IPitchEstimatorStrategy mono,
    [FromKeyedServices(IntonationMethod.PhaseHarmonic)] IPitchEstimatorStrategy poly,
    IOptions<AudioOptions> options) : IIntonationAnalyzer
{
    private sealed record Event(AlignedNote Note, int[] Pitches, AudioSignal Body, double End, ScoreKeySignature? Key);
    private sealed record Measurement(Event Event, IntonationMethod Method, PitchEstimate Estimate);

    public async Task<IntonationResult> AnalyzeAsync(string wav22kPath, AlignmentResult alignment,
        VerifiedScore score, string instrumentProfile, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (InstrumentProfiles.IsFixedPitch(instrumentProfile)) return Empty();
        return Analyze(await WavReader.ReadAsync(wav22kPath, ct).ConfigureAwait(false), alignment, score, instrumentProfile, ct);
    }

    public IntonationResult Analyze(AudioSignal signal, AlignmentResult alignment, VerifiedScore score,
        string instrumentProfile, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (InstrumentProfiles.IsFixedPitch(instrumentProfile)) return Empty();
        var events = Events(signal.Resample(options.Value.AnalysisSampleRate), alignment, score).ToArray();
        var monophonic = events.Where(e => e.Pitches.Length == 1).SelectMany(e => Measure(e, mono, 440, ct)).ToArray();
        double offset = Calibrate(monophonic);
        double a4 = SpectralMath.MidiToHz(69 + offset / 100);
        var scored = monophonic.Concat(events.Where(e => e.Pitches.Length > 1).SelectMany(e => Measure(e, poly, a4, ct)))
            .OrderBy(m => m.Event.Note.PerformedTimeSec).Select(m => Score(m, a4)).ToArray();
        return new()
        {
            EstimatedA4Hz = a4, GlobalOffsetCents = offset, Events = scored,
            SummaryByPitchClass = ByPitchClass(scored).ToDictionary(g => g.Key, g => Summary(g.ToArray()))
        };
    }

    public static IReadOnlyDictionary<string, PitchClassDistribution> GetPitchClassDistributions(IntonationResult result) =>
        ByPitchClass(result.Events).ToDictionary(g => g.Key, g =>
        {
            var sorted = g.Order().ToArray();
            double p10 = SpectralMath.QuantileSorted(sorted, 0.1);
            double p90 = SpectralMath.QuantileSorted(sorted, 0.9);
            return new PitchClassDistribution(SpectralMath.QuantileSorted(sorted, 0.5), p10, p90, p90 - p10);
        });

    private static IntonationResult Empty() => new() { EstimatedA4Hz = 440, GlobalOffsetCents = 0 };

    private static IEnumerable<Event> Events(AudioSignal signal, AlignmentResult alignment, VerifiedScore score)
    {
        var matched = alignment.Notes.Where(n => n.Matched && !n.MatchedToWildcard && n.DwellSec > 0);
        var candidates = matched.Any()
            ? ScoreEvents(matched, score)
            : alignment.Notes.Where(n => n.DwellSec >= 0.05 && n.PitchesMidi.Count > 0)
                .Select(n => (n, n.PitchesMidi.Distinct().Order().ToArray(), n.PerformedTimeSec + n.DwellSec, score.KeySignature));

        foreach (var (note, pitches, eventEnd, key) in candidates)
        {
            double start = note.PerformedTimeSec;
            double end = Math.Min(signal.DurationSec, eventEnd);
            if (end <= start) continue;
            bool trim = end - start >= 0.17;
            yield return new(note, pitches, signal.Slice(start + (trim ? 0.06 : 0), end - (trim ? 0.04 : 0)), end, key);
        }
    }

    private static IEnumerable<(AlignedNote Note, int[] Pitches, double End, ScoreKeySignature? Key)> ScoreEvents(
        IEnumerable<AlignedNote> matched, VerifiedScore score)
    {
        var notes = score.Notes.ToLookup(n => n.NoteId);
        var groups = matched.GroupBy(n => (n.Measure, n.BeatInBar, Start: n.BeatInBar is null ? n.PerformedTimeSec : 0));
        foreach (var group in groups)
        {
            var note = group.MinBy(n => n.PerformedTimeSec)!;
            var pitches = group.SelectMany(n => n.PitchesMidi.Count > 0 ? n.PitchesMidi
                : n.ScoreMidiPitch is int pitch ? [pitch] : Array.Empty<int>()).Distinct().Order().ToArray();
            if (pitches.Length == 0) continue;
            yield return (note, pitches, group.Max(n => n.PerformedTimeSec + n.DwellSec),
                notes[note.NoteId ?? ""].FirstOrDefault()?.KeySignature ?? score.KeySignature);
        }
    }

    private static IEnumerable<Measurement> Measure(Event musicalEvent, IPitchEstimatorStrategy strategy, double a4, CancellationToken ct) =>
        strategy.Estimate(musicalEvent.Body, musicalEvent.Pitches, a4, ct).Select(p => new Measurement(musicalEvent, strategy.Method, p));

    private static double Calibrate(Measurement[] mono)
    {
        var offsets = mono.Where(m => m.Estimate is { Confidence: >= 0.65, VibratoWidthCents: <= 16 }
                && m.Event.Body.DurationSec >= 0.08)
            .Select(m => SpectralMath.Cents(m.Estimate.FrequencyHz, SpectralMath.MidiToHz(m.Estimate.Midi)))
            .Where(c => Math.Abs(c) <= 75).ToArray();
        return offsets.Length == 0 ? 0 : SpectralMath.Quantile(offsets, 0.5);
    }

    private static IntonationEvent Score(Measurement m, double a4)
    {
        var e = m.Estimate;
        double equal = SpectralMath.Cents(e.FrequencyHz, SpectralMath.MidiToHz(e.Midi, a4));
        double just = equal - SpectralMath.TemperamentOffset(e.Midi, m.Event.Key, "just");
        double pyth = equal - SpectralMath.TemperamentOffset(e.Midi, m.Event.Key, "pythagorean");
        var note = m.Event.Note;
        return new()
        {
            NoteId = note.NoteId, Measure = note.Measure, BeatInBar = note.BeatInBar, PitchMidi = e.Midi,
            StartSec = note.PerformedTimeSec, EndSec = m.Event.End, EstimatedHz = e.FrequencyHz, CentsVs12Tet = equal,
            CentsVsJust = just, CentsVsPythagorean = pyth, VibratoRateHz = e.VibratoRateHz, VibratoWidthCents = e.VibratoWidthCents,
            VibratoCenterCents = m.Method == IntonationMethod.Swiftf0 ? equal : null, Method = m.Method, Confidence = e.Confidence,
            BestTemperament = new[] { ("12_tet", equal), ("just", just), ("pythagorean", pyth) }.MinBy(x => Math.Abs(x.Item2)).Item1
        };
    }

    private static IEnumerable<IGrouping<string, double>> ByPitchClass(IEnumerable<IntonationEvent> events) =>
        events.Where(e => e.CentsVs12Tet.HasValue).GroupBy(e => SpectralMath.PitchClassName(e.PitchMidi), e => e.CentsVs12Tet!.Value);

    private static PitchClassSummary Summary(double[] values)
    {
        double mean = values.Average();
        return new() { Count = values.Length, MedianCents = SpectralMath.Quantile(values, 0.5), MeanCents = mean,
            StdDevCents = Math.Sqrt(values.Average(x => (x - mean) * (x - mean))) };
    }
}
