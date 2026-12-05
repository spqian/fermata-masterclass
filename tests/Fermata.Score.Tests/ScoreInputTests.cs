using System.IO.Compression;
using Fermata.Core.Models;
using Microsoft.Extensions.Options;
using SkiaSharp;

namespace Fermata.Score.Tests;

public sealed class ScoreInputTests
{
    [Fact]
    public async Task PreparesVisualScoreAcrossPagesWithoutLocalOmr()
    {
        using var data = new ScoreTestData();
        var storage = data.Storage;
        var ct = CancellationToken.None;
        var artifacts = new Dictionary<string, string>();
        for (var page = 1; page <= 2; page++)
        {
            var name = $"score_photos/page-00{page}.png";
            var key = data.Key(name);
            artifacts.Add($"reference/{name}", key);
            await storage.WriteBytesAsync(key, ScoreTestData.StaffPage(38), ct);
        }
        var mc = data.Masterclass with { Artifacts = artifacts };
        var options = Options.Create(new ScoreOptions { AudiverisHome = "" });
        var runner = new ScoreProcessRunner();
        var service = new ScorePrepService(storage, new PdfRasterizer(runner, options), new PhotoScoreNormalizer(),
            new HomrRunner(runner, options, () => null), new AudiverisRunner(runner, options), new MusicXmlScoreReader(),
            new VisualBarlineDetector(), options);

        var prep = await service.PrepareScoreAsync(mc, ct);

        Assert.Equal(2, prep.PageCount);
        Assert.Equal(1, prep.FirstMusicPage);
        Assert.Null(prep.MusicXmlKey);
        Assert.False(await storage.ExistsAsync(data.Key("musicxml.musicxml"), ct));
        Assert.Equal(prep.PageKeys, (await storage.ReadJsonAsync<ScorePrepResult>(data.Key("score_prep.json"), ct))!.PageKeys);
        var score = (await storage.ReadJsonAsync<VerifiedScore>(data.Key("verified_score.json"), ct))!;
        Assert.Empty(score.Notes);
        var map = new ScoreMapBuilder().Build(prep, score, new AlignmentResult { Notes = [] });
        Assert.Equal(Enumerable.Range(1, 8), map.Bars.Select(b => b.Measure));
        Assert.Equal(2, map.Bars[^1].Page);
        var crop = await new ScoreCropper(storage).CropMeasureOrSystemAsync(mc, prep, 8, null, null, ct);
        Assert.NotEmpty(crop);
    }

    [Fact]
    public async Task ReadsDeclaredMxlRootInsteadOfFirstXmlEntry()
    {
        var ct = CancellationToken.None;
        var path = Path.GetFullPath($".score-{Guid.NewGuid():N}.mxl");
        try
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                AddEntry(zip, "other.xml", "<unrelated/>");
                AddEntry(zip, "META-INF/container.xml", """
                    <container><rootfiles><rootfile full-path="scores/score.musicxml"/></rootfiles></container>
                    """);
                AddEntry(zip, "scores/score.musicxml", "<score-partwise/>");
            }
            Assert.Equal("<score-partwise/>", await AudiverisRunner.ExtractMusicXmlAsync(path, ct));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void NormalizesTransparentPhotoOntoOpaqueWhite()
    {
        var image = ScoreTestData.Png(40, 20, canvas =>
        {
            canvas.Clear(SKColors.Transparent);
            using var paint = new SKPaint { Color = SKColors.Black };
            canvas.DrawRect(5, 5, 10, 10, paint);
        });
        using var normalized = SKBitmap.Decode(new PhotoScoreNormalizer().Normalize(image));
        Assert.Equal(40, normalized.Width);
        Assert.Equal(20, normalized.Height);
        Assert.Equal(SKColors.White, normalized.GetPixel(0, 0));
        Assert.Equal(SKColors.Black, normalized.GetPixel(6, 6));
    }

    private static void AddEntry(ZipArchive zip, string path, string contents)
    {
        using var writer = new StreamWriter(zip.CreateEntry(path).Open());
        writer.Write(contents);
    }
}
