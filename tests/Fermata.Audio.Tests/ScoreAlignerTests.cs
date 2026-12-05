using Fermata.Audio.Alignment;
using Fermata.Audio.Onnx;
using Fermata.Audio.Transcription;
using Fermata.Core.Models;
using Xunit;
using static Fermata.Audio.Tests.SyntheticAudio;

namespace Fermata.Audio.Tests;

public sealed class ScoreAlignerTests
{
    [Fact]
    public void ReacquiresTheNextBarWhenOmrDropsABarAndRenumbersTheRest()
    {
        const int beatsPerBar = 8;
        var fullScore = Passage(10, beatsPerBar);
        var score = new VerifiedScore
        {
            Notes = fullScore.Where(n => n.Measure != 5)
                .Select(n => n.Measure > 5 ? n with { Measure = n.Measure - 1 } : n).ToArray()
        };
        var performed = Performance(fullScore, i => 0.4 + i * 0.5);

        var result = new ScoreAligner().Align(performed, score);

        Assert.Equal(fullScore.Select(n => n.Measure == 5 ? null : n.NoteId), result.Notes.Select(n => n.NoteId));
        Assert.All(result.Notes.Skip(4 * beatsPerBar).Take(beatsPerBar), n => Assert.False(n.Matched));
        Assert.Equal(performed[5 * beatsPerBar].StartSec, result.MeasureTimestamps.Single(m => m.Measure == 5).Start);
    }

    [Fact]
    public void TracksBothTemposAcrossTheMiddleOfAPassage()
    {
        var notes = Passage(16, 4);
        const int midpoint = 32;
        var performed = Performance(notes, i => 0.35 + Math.Min(i, midpoint) * 0.35 + Math.Max(0, i - midpoint) * 0.7);

        var result = new ScoreAligner().Align(performed, new VerifiedScore { Notes = notes });

        Assert.Equal(notes.Select(n => n.NoteId), result.Notes.Select(n => n.NoteId));
        Assert.InRange(result.Notes[12].ExpectedPerfDuration!.Value, 0.33, 0.37);
        Assert.InRange(result.Notes[52].ExpectedPerfDuration!.Value, 0.67, 0.73);
        Assert.InRange(result.Notes[52].TimingOffsetMs!.Value, -50, 50);
    }

    [Fact]
    public void AlignsAnOpeningMovementWithoutCompressingTheFullScore()
    {
        var notes = Passage(30, 4);
        var opening = notes.Take(8 * 4).ToArray();
        var performed = Performance(opening, i => 0.42 + i * 0.575);

        var result = new ScoreAligner().Align(performed, new VerifiedScore { Notes = notes });

        Assert.Equal(opening.Select(n => n.NoteId), result.Notes.Select(n => n.NoteId));
        Assert.Equal(1, result.FirstMeasure);
        Assert.Equal(8, result.LastMeasure);
        Assert.InRange(result.TempoRatio!.Value, 1.13, 1.17);
    }

    [Fact]
    public void AlignsSlowOpeningMovementWithOctaveShiftedTranscription()
    {
        const double ratio = 4.2;
        var notes = Passage(40, 4);
        var opening = notes.Take(21 * 4).ToArray();
        var performed = Performance(opening, i => 4 + i * 0.5 * ratio)
            .Select((n, i) => n with { PitchMidi = n.PitchMidi + 12 * (i % 3) }).ToArray();

        var result = new ScoreAligner().Align(performed, new VerifiedScore { Notes = notes });

        Assert.Equal(opening.Select(n => n.NoteId), result.Notes.Select(n => n.NoteId));
        Assert.Equal(1, result.FirstMeasure);
        Assert.Equal(21, result.LastMeasure);
        Assert.Equal(21, result.MeasureTimestamps.Count);
        Assert.InRange(result.TempoRatio!.Value, 4.18, 4.22);
        Assert.Equal(opening[1].PitchMidi, result.Notes[1].PitchesMidi);
        Assert.Equal(opening[1].PitchMidi[0], result.Notes[1].ScoreMidiPitch);
    }

    private static VerifiedNote[] Passage(int bars, int beatsPerBar)
    {
        var random = new Random(1001);
        return Enumerable.Range(0, bars * beatsPerBar)
            .Select(i => Note(i, 1 + i / beatsPerBar, i % beatsPerBar, random.Next(55, 88))).ToArray();
    }

    [Theory]
    [InlineData(9, 6.5)]
    [InlineData(9, 8.5)]
    [InlineData(1, 4.0)]
    public void AlignsSlowTakesToTheirActualStartingBar(int firstBar, double ratio)
    {
        var score = Passage(22, 4);
        var excerpt = score.Skip((firstBar - 1) * 4).ToArray();
        var performed = Performance(excerpt, i => 4 + i * 0.5 * ratio);

        var result = new ScoreAligner().Align(performed, new VerifiedScore { Notes = score });

        Assert.Equal(excerpt.Select(n => n.NoteId), result.Notes.Select(n => n.NoteId));
        Assert.Equal(firstBar, result.FirstMeasure);
        Assert.Equal(22, result.LastMeasure);
        Assert.InRange(result.TempoRatio!.Value, ratio - 0.02, ratio + 0.02);
        Assert.Equal(performed[(12 - firstBar) * 4].StartSec, result.MeasureTimestamps.Single(m => m.Measure == 12).Start);
    }

    private static TranscribedNote[] Performance(VerifiedNote[] notes, Func<int, double> onset) =>
        notes.Select((n, i) => new TranscribedNote
        {
            PitchMidi = n.PitchMidi[0], StartSec = onset(i), EndSec = onset(i) + 0.22, Amplitude = 0.7
        }).ToArray();

    [Fact]
    public void MatchesRubatoPassageWithUnplayedOpeningAndTruncatedTail()
    {
        int[] pitches = [60, 62, 64, 65, 67, 69, 71, 72, 74, 71, 76, 77, 79, 81, 83, 84];
        var score = new VerifiedScore { Notes = pitches.Select((p, i) => Note(i, 1 + i / 4, i % 4, p)).ToArray() };
        var performed = pitches.Skip(4).Take(7).Select((p, i) =>
        {
            double time = 0.55 + i * 0.5 + 0.075 * Math.Sin(i * Math.PI / 2);
            return new TranscribedNote { PitchMidi = p, StartSec = time, EndSec = time + 0.29, Amplitude = 0.7 };
        }).Append(new TranscribedNote { PitchMidi = 84, StartSec = 10, EndSec = 10.1, Amplitude = 0.01 }).ToArray();
        var result = new ScoreAligner().Align(performed, score);
        Assert.Equal(2, result.FirstMeasure);
        Assert.Equal(3, result.LastMeasure);
        Assert.Equal(Enumerable.Range(4, 7).Select(i => $"n{i}"), result.Notes.Where(n => n.Matched).Select(n => n.NoteId));
        Assert.False(result.Notes[^1].Matched);
        Assert.Equal(2, result.MeasureTimestamps.Count);
    }

    [Fact]
    public void AudioTruthDoesNotExtendPlayedRangeIntoQuietTail()
    {
        using var models = new OnnxModelRegistry(Options);
        var basic = new BasicPitchTranscriber(models, Options);
        var service = new AudioTruthService(new TranscriberSelector(basic, new PianoTranscriber(models, basic, Options)),
            new ScoreAligner(), Options);
        var score = new VerifiedScore { Notes = [Note(0, 1, 0, 69), Note(1, 2, 0, 69)] };
        var wav = Signal(3, t => (t < 0.29 ? 0.35 : 0.002) * Sine(440, t));
        var (notes, alignment) = service.TranscribeAndAlign(wav, score, "violin");
        Assert.InRange(Assert.Single(notes).EndSec, 0.26, 0.32);
        Assert.Equal(1, alignment.FirstMeasure);
        Assert.Equal(1, alignment.LastMeasure);
    }
}
