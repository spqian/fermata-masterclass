using static Fermata.Score.MusicXmlScoreReader;

namespace Fermata.Score.Tests;

public sealed class ScoreLayoutTests
{
    [Fact]
    public void OrdersSystemsAndBarsByPixelPositionsAndPadsTheNoteBounds()
    {
        var page = ScoreLayout.FromImgPos(2, 1000, 1000,
            [Mark(3, 5, 500, 485), Mark(2, 420, 720, 205), Mark(4, 525, 990, 500), Mark(1, 120, 400, 190)]);

        Assert.Equal(2, page.Page);
        Assert.Equal([1, 3], page.Systems.Select(s => s.FirstMeasure));
        Assert.Equal([1, 2], page.Systems[0].Bars.Select(b => b.BarNumber));
        Assert.Equal([3, 4], page.Systems[1].Bars.Select(b => b.BarNumber));
        var top = Assert.IsType<Core.Models.BoundingBox>(page.Systems[0].Bbox);
        Assert.Equal(.105, top.X, 6);
        Assert.Equal(.145, top.Y, 6);
        Assert.Equal(.630, top.W, 6);
        Assert.Equal(.105, top.H, 6);
        Assert.Equal(.41, page.Systems[0].Bars[0].XFracEnd, 6);
        Assert.Equal(.41, page.Systems[0].Bars[1].XFracStart, 6);
        Assert.Equal(0, page.Systems[1].Bars[0].XFracStart);
        Assert.Equal(1, page.Systems[1].Bars[1].XFracEnd);
    }

    [Theory]
    [InlineData(true, .48)]
    [InlineData(false, .38)]
    public void MergingOrOmittingAMiddleBarDoesNotShiftFollowingBarAnchors(bool merge, double firstDivider)
    {
        var later = new[] { Mark(20, 500, 660, 200), Mark(21, 700, 950, 200) };
        var baseline = ScoreLayout.FromImgPos(1, 1000, 1000,
            [Mark(18, 60, 260, 200), Mark(19, 300, 460, 200), .. later]);
        var changed = ScoreLayout.FromImgPos(1, 1000, 1000,
            [Mark(18, 60, merge ? 460 : 260, 200), .. later]);

        var originalBars = Assert.Single(baseline.Systems).Bars;
        var changedBars = Assert.Single(changed.Systems).Bars;
        Assert.Equal([18, 20, 21], changedBars.Select(b => b.BarNumber));
        Assert.Equal(firstDivider, changedBars[1].XFracStart, 6);
        Assert.Equal(originalBars[2].XFracEnd, changedBars[1].XFracEnd);
        Assert.Equal(originalBars[3], changedBars[2]);
    }

    [Fact]
    public void HonorsExplicitSystemBreakEvenWhenSystemsAreCloseTogether()
    {
        var page = ScoreLayout.FromImgPos(1, 1000, 1000,
            [Mark(1, 10, 300, 100), Mark(2, 10, 310, 140) with { NewSystem = true }]);

        Assert.Equal([1, 2], page.Systems.Select(s => Assert.Single(s.Bars).BarNumber));
    }

    private static MeasureMark Mark(int measure, int minX, int maxX, int y) =>
        new(measure, false, false, new MeasurePosition(minX, maxX, y, y - 10, y + 10));
}
