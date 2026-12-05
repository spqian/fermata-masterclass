using Fermata.Audio.Alignment;
using Fermata.Audio.Analysis;
using Fermata.Audio.Dsp;
using Fermata.Audio.Intonation;
using Fermata.Audio.Onnx;
using Fermata.Audio.Pitch;
using Fermata.Audio.Transcription;
using Fermata.Core.Models;
using Xunit;
using static Fermata.Audio.Tests.SyntheticAudio;

namespace Fermata.Audio.Tests;

public sealed class HybridIntonationTests
{
    private static HybridIntonationAnalyzer Analyzer(IF0Tracker tracker) =>
        new(new MonophonicPitchEstimator(tracker), new PolyphonicHarmonicEstimator(), Options);

    [Fact]
    public void MissingModelsAndVisualOnlyScoreRetainUnalignedPerformanceNotes()
    {
        using var models = new OnnxModelRegistry(Options);
        var basic = new BasicPitchTranscriber(models, Options);
        var piano = new PianoTranscriber(models, basic, Options);
        var truth = new AudioTruthService(new TranscriberSelector(basic, piano), new ScoreAligner(), Options);
        var wav = Signal(0.5, t => 0.3 * Sine(440, t));
        var score = new VerifiedScore { Notes = [] };

        var (notes, alignment) = truth.TranscribeAndAlign(wav, score, "violin");

        Assert.Contains(notes, n => n.PitchMidi == 69);
        Assert.Contains(alignment.Notes, n => n.PitchesMidi.Contains(69) && !n.Matched);
        Assert.Empty(alignment.MeasureTimestamps);
        var tracker = new SwiftF0Tracker(models, new YinF0Tracker(Options), Options);
        Assert.Contains(tracker.Track(wav), f => f.Voiced && Math.Abs(f.FrequencyHz - 440) < 1);
        Assert.Contains(Analyzer(tracker).Analyze(wav, alignment, score, "violin").Events, e => e.PitchMidi == 69);
        Assert.Null(new RhythmAnalyzer(Options).Analyze(alignment, score, "violin").MedianTempoBpm);
        Assert.Empty(new VoicingAnalyzer(Options).Analyze(wav, alignment, "piano_solo").Chords);
    }

    [Fact]
    public void CalibratesAndScoresUnmatchedViolinWithoutScore()
    {
        var wav = Signal(0.5, t => 0.3 * Sine(442, t));
        var alignment = new AlignmentResult
        {
            Notes =
            [
                new() { PerformedTimeSec = 0, DwellSec = 0.049, PitchesMidi = [69] },
                new() { PerformedTimeSec = 0.05, DwellSec = 0.55, PitchesMidi = [69, 69] }
            ]
        };
        var result = Analyzer(new YinF0Tracker(Options)).Analyze(wav, alignment, new VerifiedScore { Notes = [] }, "violin");

        var note = Assert.Single(result.Events);
        Assert.Equal(69, note.PitchMidi);
        Assert.Equal(0.05, note.StartSec);
        Assert.Equal(wav.DurationSec, note.EndSec);
        Assert.InRange(result.EstimatedA4Hz, 441.5, 442.5);
        Assert.Equal(1, result.SummaryByPitchClass["A"].Count);
    }

    [Fact]
    public void PianoSkipsUnmatchedNotesWithoutScore()
    {
        var wav = Signal(0.5, t => 0.3 * Sine(442, t));
        var alignment = new AlignmentResult
        {
            Notes = [new() { PerformedTimeSec = 0, DwellSec = 0.5, PitchesMidi = [69] }]
        };
        var result = Analyzer(new YinF0Tracker(Options)).Analyze(wav, alignment, new VerifiedScore { Notes = [] }, "piano");

        Assert.Empty(result.Events);
        Assert.Empty(result.SummaryByPitchClass);
    }

    [Fact]
    public void Calibrates442HzScaleBeforeScoringNotes()
    {
        using var models = new OnnxModelRegistry(Options);
        var analyzer = Analyzer(new SwiftF0Tracker(models, new YinF0Tracker(Options), Options));
        int[] scale = [67, 69, 71, 72, 74, 76, 78, 79];
        var wav = Signal(scale.Length * 0.4, t => 0.35 * Sine(SpectralMath.MidiToHz(scale[(int)(t / 0.4)], 442), t));
        var result = analyzer.Analyze(wav, Aligned(scale.Select((p, i) => (i * 0.4, 0.4, new[] { p })).ToArray()),
            Score(scale.Select(p => new[] { p }).ToArray()), "violin");
        Assert.InRange(result.EstimatedA4Hz, 441.5, 442.5);
        Assert.Equal(scale.Length, result.Events.Count);
        Assert.All(result.Events, note => Assert.InRange(note.CentsVs12Tet!.Value, -3, 3));
        Assert.InRange(HybridIntonationAnalyzer.GetPitchClassDistributions(result)["G"].Spread, 0, 3);
    }

    [Fact]
    public void EstimatesVibratoCenterRateAndPeakToPeakWidth()
    {
        const int rate = 22050;
        double phase = 0;
        var wav = Signal(1.37, t =>
        {
            phase += 2 * Math.PI * 440 * Math.Pow(2, 25 * Sine(6, t) / 1200) / rate;
            return 0.4 * Math.Sin(phase);
        }, rate);
        var result = Analyzer(new YinF0Tracker(Options)).Analyze(wav, Aligned((0, 1.37, [69])), Score([69]), "violin");
        var note = Assert.Single(result.Events);
        Assert.InRange(note.VibratoCenterCents!.Value, -3, 3);
        Assert.InRange(note.VibratoRateHz!.Value, 5, 7);
        Assert.InRange(note.VibratoWidthCents!.Value, 40, 60);
    }

    [Fact]
    public void SeparatesUpperNotesFromStrongBassOvertones()
    {
        double g = SpectralMath.MidiToHz(55);
        double d = SpectralMath.MidiToHz(74.09);
        double b = SpectralMath.MidiToHz(83);
        var wav = Signal(0.7, t => 0.22 * Sine(g, t) + 0.21 * Sine(3 * g, t)
            + 0.12 * Sine(d, t) + 0.10 * Sine(d * 2, t) + 0.10 * Sine(b, t) + 0.08 * Sine(b * 2, t));
        var result = Analyzer(new YinF0Tracker(Options)).Analyze(wav, Aligned((0, 0.7, [55, 74, 83])),
            Score([55, 74, 83]), "violin");
        Assert.Equal(3, result.Events.Count);
        var expected = new Dictionary<int, double> { [55] = g, [74] = d, [83] = b };
        Assert.All(result.Events, note =>
        {
            Assert.Equal(IntonationMethod.PhaseHarmonic, note.Method);
            Assert.InRange(SpectralMath.Cents(note.EstimatedHz!.Value, expected[note.PitchMidi]), -5, 5);
        });
    }

    [Fact]
    public async Task KeyboardSkipsEvenOpeningTheWav()
    {
        var result = await Analyzer(new YinF0Tracker(Options)).AnalyzeAsync("not-a-file.wav",
            Aligned((0, 1, [69])), Score([69]), "piano_solo", CancellationToken.None);
        Assert.Empty(result.Events);
        Assert.Equal(0, result.GlobalOffsetCents);
    }

    [Theory]
    [InlineData(82.4069)]
    [InlineData(440.3)]
    [InlineData(1760.7)]
    public void YinResolvesCleanOffGridFrequenciesWithinTwoCents(double hz)
    {
        var wav = Signal(0.35, t => 0.3 * Sine(hz, t), 16000);
        var frames = new YinF0Tracker(Options).Track(wav).Where(f => f.Voiced).ToArray();
        Assert.True(frames.Length >= 20);
        Assert.All(frames, f => Assert.InRange(SpectralMath.Cents(f.FrequencyHz, hz), -2, 2));
    }
}
