using SkiaSharp;

namespace Fermata.Score.Tests;

public sealed class ScoreCropperTests
{
    [Theory]
    [InlineData(12, 88, 88)]
    [InlineData(null, 168, 84)]
    public async Task CropsStoredPageWithScopeSpecificMargin(int? measure, int width, int height)
    {
        using var data = new ScoreTestData();
        var prep = data.Prep();
        var ct = CancellationToken.None;
        await data.Storage.WriteBytesAsync(prep.PageKeys[0], ScoreTestData.Png(200, 200), ct);
        var bytes = await new ScoreCropper(data.Storage).CropMeasureOrSystemAsync(data.Masterclass, prep,
            measure, 1, 1, ct);

        using var bitmap = SKBitmap.Decode(bytes);
        Assert.NotNull(bitmap);
        Assert.Equal(width, bitmap.Width);
        Assert.Equal(height, bitmap.Height);
    }
}
