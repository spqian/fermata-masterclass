using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using SkiaSharp;

namespace Fermata.Score;

public sealed class ScoreCropper(IObjectStorage storage) : IScoreCropper
{
    public async Task<byte[]> CropMeasureOrSystemAsync(MasterclassManifest mc, ScorePrepResult prep,
        int? measure, int? page, int? systemIndex, CancellationToken ct)
    {
        var (pageNumber, system) = Locate(prep, measure, page, systemIndex);
        var box = system.Bbox ?? throw new InvalidDataException("Score system has no bounding box.");
        var bar = measure is null ? null : BarsFor(system).FirstOrDefault(b => b.BarNumber == measure);
        var region = bar is null ? box : new BoundingBox(bar.XFracStart, box.Y, bar.XFracEnd - bar.XFracStart, box.H);
        var key = prep.PageKeys.ElementAtOrDefault(pageNumber - 1) ?? ScoreArtifacts.Key(mc, ScoreArtifacts.Page(pageNumber));
        return Crop(await storage.ReadBytesAsync(key, ct), region, bar is null ? .02 : .04);
    }

    internal static IEnumerable<ScorePrepBar> BarsFor(ScoreSystem system)
    {
        if (system.Bars.Count > 0)
            return system.Bars;
        var count = system.LastMeasure - system.FirstMeasure + 1;
        var box = system.Bbox ?? new BoundingBox(0, 0, 1, 1);
        return Enumerable.Range(0, Math.Max(0, count)).Select(i =>
            new ScorePrepBar(system.FirstMeasure + i, box.X + box.W * i / count, box.X + box.W * (i + 1) / count));
    }

    private static (int Page, ScoreSystem System) Locate(ScorePrepResult prep, int? measure, int? page, int? index)
    {
        if (measure is null && (page is null || index is null))
            throw new ArgumentException("Supply a measure or both a page and a system index.");
        var candidates = prep.Pages.Where(p => page is null || p.Page == page)
            .SelectMany(p => p.Systems.Select(s => (p.Page, System: s)))
            .Where(s => index is null || (s.System.SystemIndex ?? s.System.SystemOnPage) == index);
        return candidates.Where(s => measure is null || BarsFor(s.System).Any(b => b.BarNumber == measure))
            .Select(s => ((int Page, ScoreSystem System)?)s).FirstOrDefault()
            ?? throw new KeyNotFoundException("The requested score measure or system was not found.");
    }

    private static byte[] Crop(byte[] png, BoundingBox box, double margin)
    {
        if (!new[] { box.X, box.Y, box.W, box.H }.All(double.IsFinite) || box.W <= 0 || box.H <= 0)
            throw new InvalidDataException("Invalid score crop bounding box.");
        using var bitmap = SKBitmap.Decode(png) ?? throw new InvalidDataException("Invalid score page PNG.");
        var x = PixelBounds(box.X, box.W, margin, bitmap.Width);
        var y = PixelBounds(box.Y, box.H, margin, bitmap.Height);
        using var cropped = new SKBitmap();
        if (x.End <= x.Start || y.End <= y.Start ||
            !bitmap.ExtractSubset(cropped, new SKRectI(x.Start, y.Start, x.End, y.End)))
            throw new InvalidDataException("Score crop does not intersect the page.");
        return ScorePng.Encode(cropped);
    }

    private static (int Start, int End) PixelBounds(double origin, double size, double margin, int pixels) =>
        ((int)Math.Floor(Math.Clamp(origin - size * margin, 0, 1) * pixels),
         (int)Math.Ceiling(Math.Clamp(origin + size * (1 + margin), 0, 1) * pixels));
}
