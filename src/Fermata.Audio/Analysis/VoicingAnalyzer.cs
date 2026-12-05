using Fermata.Audio.Dsp;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Microsoft.Extensions.Options;

namespace Fermata.Audio.Analysis;

public sealed class VoicingAnalyzer(IOptions<AudioOptions> options) : IVoicingAnalyzer
{
    private sealed record Chord(int? Measure, double Start, double End, int[] Pitches);
    private sealed record Envelope(double Peak, double? Attack, double Residue);

    public Task<VoicingResult> AnalyzeAsync(string wav22kPath, AlignmentResult alignment, VerifiedScore score, CancellationToken ct) =>
        AnalyzeAsync(wav22kPath, alignment, score,
            score.Notes.Select(n => n.StaffIndex).OfType<int>().Distinct().Skip(1).Any() ? "keyboard" : "", ct);

    public async Task<VoicingResult> AnalyzeAsync(string wav22kPath, AlignmentResult alignment, VerifiedScore score,
        string instrumentProfile, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!InstrumentProfiles.IsKeyboard(instrumentProfile)) return new();
        return Analyze(await WavReader.ReadAsync(wav22kPath, ct).ConfigureAwait(false), alignment, instrumentProfile, ct);
    }

    public VoicingResult Analyze(AudioSignal signal, AlignmentResult alignment, string instrumentProfile, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!InstrumentProfiles.IsKeyboard(instrumentProfile)) return new();
        var audio = signal.Resample(options.Value.AnalysisSampleRate);
        var groups = alignment.Notes.Where(n => n.Matched && !n.MatchedToWildcard).GroupBy(n =>
            (n.Measure, n.BeatInBar, Start: n.BeatInBar is null ? n.PerformedTimeSec : 0));
        var events = groups.Select(g => new Chord(g.Key.Measure, g.Min(n => n.PerformedTimeSec),
            g.Max(n => n.PerformedTimeSec + n.DwellSec), g.SelectMany(n => n.PitchesMidi.Count > 0 ? n.PitchesMidi
                : n.ScoreMidiPitch is int pitch ? [pitch] : Array.Empty<int>()).Distinct().Order().ToArray())).OrderBy(c => c.Start).ToArray();
        return new() { Chords = events.Select((e, i) => (e, Next: i + 1 < events.Length ? events[i + 1].Start : audio.DurationSec))
            .Where(item => item.e.Pitches.Length >= 2).Select(item => Measure(audio, item.e, item.Next, ct)).ToArray() };
    }

    private static ChordVoicingMetric Measure(AudioSignal audio, Chord chord, double next, CancellationToken ct)
    {
        var voices = chord.Pitches.Select(p => Curve(audio, p, chord, next, ct)).ToArray();
        double top = voices[^1].Peak;
        double accompaniment = voices[..^1].Max(v => v.Peak);
        var attacks = voices.Select(v => v.Attack).OfType<double>().ToArray();
        double peak = voices.Max(v => v.Peak);
        return new()
        {
            Measure = chord.Measure, StartSec = chord.Start, PitchesMidi = chord.Pitches,
            TopVoiceProjectionDb = peak > 1e-8 ? Db(top, accompaniment) : null,
            AttackSpreadMs = attacks.Length >= 2 ? (attacks.Max() - attacks.Min()) * 1000 : null,
            PedalResidueDb = next - chord.End >= 0.06 && peak > 1e-8 ? Db(voices.Max(v => v.Residue), peak) : null
        };
    }

    private static Envelope Curve(AudioSignal audio, int pitch, Chord chord, double next, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        double hz = SpectralMath.MidiToHz(pitch);
        var window = SpectralMath.Hann(Math.Max(32, (int)(audio.SampleRate * Math.Clamp(10 / hz, 0.035, 0.13))));
        double step = 0.005;
        double start = chord.Start - 0.06;
        double limit = Math.Min(chord.End, chord.Start + 0.12);
        var points = Enumerable.Range(0, Math.Max(1, (int)((limit - start) / step) + 1))
            .Select(i => (Time: start + i * step, Magnitude: Magnitude(audio, hz, start + i * step, window))).ToArray();
        double peak = points.Max(p => p.Magnitude);
        double? attack = peak > 1e-4 ? points.First(p => p.Magnitude >= peak * 0.5).Time : null;
        double residue = next - chord.End >= 0.06 ? Magnitude(audio, hz, (next + chord.End) / 2, window) : 0;
        return new(peak, attack, residue);
    }

    private static double Magnitude(AudioSignal audio, double hz, double time, double[] window)
    {
        int first = (int)Math.Round(time * audio.SampleRate) - window.Length / 2;
        double phase = 2 * Math.PI * hz / audio.SampleRate;
        double real = 0, imaginary = 0;
        for (int i = Math.Max(0, -first); i < Math.Min(window.Length, audio.Samples.Length - first); i++)
        {
            double sample = audio.Samples[first + i] * window[i];
            real += sample * Math.Cos(i * phase);
            imaginary += sample * Math.Sin(i * phase);
        }
        return 4 * Math.Sqrt(real * real + imaginary * imaginary) / window.Length;
    }

    private static double Db(double amplitude, double reference) => 20 * Math.Log10(Math.Max(1e-8, amplitude) / Math.Max(1e-8, reference));
}
