using Fermata.Core.Models;
using Fermata.Core.Storage;
using SkiaSharp;

namespace Fermata.Score.Tests;

internal sealed class ScoreTestData : IDisposable
{
    private readonly string root = Path.GetFullPath($".score-tests-{Guid.NewGuid():N}");
    public MasterclassManifest Masterclass { get; } = new() { Masterclass = new("tenant", "user", "piece"), PieceName = "Piece" };
    public LocalObjectStorage Storage => new(root);
    public string Key(string suffix) => StorageKeys.MasterclassArtifact(Masterclass.Masterclass, $"reference/{suffix}");

    public ScorePrepResult Prep() => new()
    {
        PageCount = 1, PageKeys = [Key("score_pages/page-001.png")],
        Pages = [new ScorePage
        {
            Page = 1, Systems = [new ScoreSystem
            {
                Page = 1, SystemIndex = 1, System = 1, FirstMeasure = 12, LastMeasure = 13,
                Bbox = new BoundingBox(.1, .2, .8, .4),
                Bars = [new ScorePrepBar(12, .1, .5), new ScorePrepBar(13, .5, .9)]
            }]
        }]
    };

    public static VerifiedNote Note(int measure, double beat, string name, int midi) => new()
    {
        NoteId = FormattableString.Invariant($"m{measure}_b{beat:F2}_{name}"),
        Measure = measure, BeatInBar = beat, Names = [name], PitchMidi = [midi]
    };

    public static byte[] StaffPage(params int[] tops) => Png(600, 400, canvas =>
    {
        using var paint = new SKPaint { Color = SKColors.Black };
        foreach (var top in tops)
        {
            foreach (var offset in new[] { 0, 60 })
                for (var line = 0; line < 5; line++)
                    canvas.DrawRect(60, top + offset + line * 7, 481, 1, paint);
            foreach (var x in new[] { 60, 180, 300, 420, 540 })
                canvas.DrawRect(x, top, 1, 89, paint);
        }
    });

    public static byte[] Png(int width, int height, Action<SKCanvas>? draw = null)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        draw?.Invoke(canvas);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }
}
