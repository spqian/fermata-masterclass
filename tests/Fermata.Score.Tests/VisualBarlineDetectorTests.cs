namespace Fermata.Score.Tests;

public sealed class VisualBarlineDetectorTests
{
    [Fact]
    public void DetectsTwoGrandStaffSystemsWithFourBarsEach()
    {
        var png = ScoreTestData.StaffPage(38, 220);
        var systems = new VisualBarlineDetector().Detect(png);

        Assert.Equal(2, systems.Count);
        var topBox = Assert.IsType<Core.Models.BoundingBox>(systems[0].Bbox);
        var bottomBox = Assert.IsType<Core.Models.BoundingBox>(systems[1].Bbox);
        Assert.True(topBox.Y + topBox.H <= bottomBox.Y);
        Assert.True(topBox.Y < 38d / 400);
        Assert.Equal(8, systems[1].LastMeasure);
        Assert.All(systems, system =>
        {
            Assert.Equal(4, system.Bars.Count);
            Assert.All(system.Bars, bar => Assert.True(bar.XFracStart < bar.XFracEnd));
            Assert.Equal([.1, .3, .5, .7], system.Bars.Select(bar => bar.XFracStart));
        });
    }
}
