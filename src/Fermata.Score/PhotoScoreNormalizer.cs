using SkiaSharp;

namespace Fermata.Score;

public sealed class PhotoScoreNormalizer
{
    public byte[] Normalize(byte[] photo)
    {
        using var data = SKData.CreateCopy(photo);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("Unsupported score photo.");
        using var source = SKBitmap.Decode(codec) ?? throw new InvalidDataException("Invalid score photo.");
        var (x, y, tx, ty, skewX, skewY) = Orientation(codec.EncodedOrigin, source.Width, source.Height);
        var transposed = skewX != 0;
        using var bitmap = new SKBitmap(transposed ? source.Height : source.Width, transposed ? source.Width : source.Height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        canvas.SetMatrix(new SKMatrix(x, skewX, tx, skewY, y, ty, 0, 0, 1));
        canvas.DrawBitmap(source, 0, 0);
        return ScorePng.Encode(bitmap);
    }

    internal static void WritePdf(string path, IReadOnlyList<string> pages, int dpi, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);
        using var stream = File.Create(path);
        using var document = SKDocument.CreatePdf(stream) ?? throw new IOException("Could not create score PDF.");
        foreach (var page in pages)
        {
            ct.ThrowIfCancellationRequested();
            using var bitmap = SKBitmap.Decode(page) ?? throw new InvalidDataException("Invalid normalized score page.");
            var size = new SKRect(0, 0, bitmap.Width * 72f / dpi, bitmap.Height * 72f / dpi);
            var canvas = document.BeginPage(size.Width, size.Height);
            canvas.DrawBitmap(bitmap, size);
            document.EndPage();
        }
        document.Close();
    }

    private static (float X, float Y, float Tx, float Ty, float SkewX, float SkewY) Orientation(
        SKEncodedOrigin origin, int w, int h) => origin switch
    {
        SKEncodedOrigin.TopRight => (-1, 1, w, 0, 0, 0),
        SKEncodedOrigin.BottomRight => (-1, -1, w, h, 0, 0),
        SKEncodedOrigin.BottomLeft => (1, -1, 0, h, 0, 0),
        SKEncodedOrigin.LeftTop => (0, 0, 0, 0, 1, 1),
        SKEncodedOrigin.RightTop => (0, 0, h, 0, -1, 1),
        SKEncodedOrigin.RightBottom => (0, 0, h, w, -1, -1),
        SKEncodedOrigin.LeftBottom => (0, 0, 0, w, 1, -1),
        _ => (1, 1, 0, 0, 0, 0)
    };
}

internal static class ScorePng
{
    public static byte[] Encode(SKBitmap bitmap)
    {
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100) ?? throw new IOException("Could not encode score PNG.");
        return png.ToArray();
    }
}
