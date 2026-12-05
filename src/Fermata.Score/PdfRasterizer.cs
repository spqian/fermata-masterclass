using System.Globalization;
using Microsoft.Extensions.Options;

namespace Fermata.Score;

public sealed class PdfRasterizer(ScoreProcessRunner runner, IOptions<ScoreOptions> options)
{
    public async Task<IReadOnlyList<string>> RenderAsync(string pdfPath, string directory, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.Value.RasterDpi);
        var dpi = options.Value.RasterDpi.ToString(CultureInfo.InvariantCulture);
        directory = Path.GetFullPath(directory);
        await runner.RunAsync(options.Value.PdftoppmPath,
            ["-r", dpi, "-png", Path.GetFullPath(pdfPath), Path.Combine(directory, "page")], directory, ct);
        var pages = Directory.GetFiles(directory, "page-*.png").OrderBy(PageNumber).ToArray();
        return pages.Length > 0 ? pages : throw new InvalidDataException("PDF rasterizer produced no pages.");
    }

    private static int PageNumber(string path) =>
        int.Parse(Path.GetFileNameWithoutExtension(path).AsSpan("page-".Length), CultureInfo.InvariantCulture);
}
