using Fermata.Audio.Analysis;
using Fermata.Audio.Dsp;
using Fermata.Core.Models;
using Xunit;
using static Fermata.Audio.Tests.SyntheticAudio;

namespace Fermata.Audio.Tests;

public sealed class RhythmAndVoicingTests
{
    [Fact]
    public void ReportsTempoRubatoLateOnsetAndHesitation()
    {
        double[] times = [0, 0.5, 1, 1.5, 2, 2.5, 3.17, 4.12];
        var score = new VerifiedScore { Notes = times.Select((_, i) => Note(i, 1 + i / 4, i % 4, 60 + i)).ToArray() };
        var alignment = new AlignmentResult { Notes = times.Select((t, i) => new AlignedNote
        {
            NoteId = $"n{i}", Measure = 1 + i / 4, BeatInBar = i % 4, Matched = true, PerformedTimeSec = t, DwellSec = 0.25
        }).ToArray() };
        var result = new RhythmAnalyzer(Options).Analyze(alignment, score, "violin");
        Assert.Equal(120, result.MedianTempoBpm);
        Assert.False(result.PerBar[0].Hesitation);
        Assert.Equal(0, result.PerBar[0].RubatoPercent);
        Assert.True(result.PerBar[1].Hesitation);
        Assert.True(result.PerBar[1].RubatoPercent > 30);
        Assert.Contains(result.PerBar[1].OffPulseOffsetsMs, ms => ms is > 160 and < 180);
    }

    [Fact]
    public void MeasuresKeyboardTopVoiceProjectionAttackSpreadAndPedalResidue()
    {
        var wav = Signal(0.55, t => Voice(60, t, 0.105, 0.12) + Voice(76, t, 0.13, 0.24));
        var alignment = Aligned((0.105, 0.245, [60, 76]));
        var analyzer = new VoicingAnalyzer(Options);
        var chord = Assert.Single(analyzer.Analyze(wav, alignment, "piano_solo").Chords);
        Assert.InRange(chord.TopVoiceProjectionDb!.Value, 5.5, 6.5);
        Assert.InRange(chord.AttackSpreadMs!.Value, 15, 35);
        Assert.InRange(chord.PedalResidueDb!.Value, -21, -19);
        Assert.Empty(analyzer.Analyze(wav, alignment, "violin").Chords);
    }

    private static double Voice(int midi, double time, double start, double level) =>
        time < start ? 0 : (time < 0.35 ? level : 0.1 * level) * Sine(SpectralMath.MidiToHz(midi), time);
}
