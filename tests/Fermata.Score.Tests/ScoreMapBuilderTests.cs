using Fermata.Core.Models;

namespace Fermata.Score.Tests;

public sealed class ScoreMapBuilderTests
{
    [Fact]
    public void JoinsCorrectedNotesByIdAndBuildsSystemRelativeHighlights()
    {
        using var data = new ScoreTestData();
        var first = ScoreTestData.Note(12, 1, "E5", 76) with { Names = ["Eb5"], PitchMidi = [75] };
        var next = ScoreTestData.Note(12, 3, "G5", 79);
        var alignment = new AlignmentResult
        {
            Notes = [new AlignedNote { NoteId = first.NoteId, PerformedTimeSec = 1.25, DwellSec = .25, ScoreTimeSec = 0 },
                     new AlignedNote { Measure = 12, BeatInBar = 3, ScoreMidiPitch = 79, PerformedTimeSec = 2, DwellSec = .2 }],
            MeasureTimestamps = [new MeasureTimestamp(12, 1.2), new MeasureTimestamp(13, 2.5, 3.7)]
        };
        var map = new ScoreMapBuilder().Build(data.Prep(), new VerifiedScore { Notes = [next, first] }, alignment);

        Assert.Equal([12, 13], map.PlayedMeasures);
        Assert.Equal(2.5, map.Bars[0].EndSec);
        Assert.Equal(1.2, map.Bars[0].StartSec);
        Assert.Equal("m12_b1.00_E5", map.Notes[0].NoteId);
        Assert.Equal([75], map.Notes[0].PitchMidi);
        Assert.Equal(1.25, map.Notes[0].PerfTime);
        Assert.Equal(0, map.Notes[0].XFrac);
        Assert.Equal(.25, map.Notes[0].XFracEnd);
        Assert.Equal(.25, map.Notes[1].XFrac);
        Assert.Equal(.5, map.Notes[1].XFracEnd);
        Assert.Equal(2, map.Notes[1].PerfTime);
    }
}
