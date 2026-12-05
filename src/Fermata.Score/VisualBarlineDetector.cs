using Fermata.Core.Models;
using SkiaSharp;

namespace Fermata.Score;

public sealed class VisualBarlineDetector
{
    public IReadOnlyList<ScoreSystem> Detect(byte[] png, int page = 1, int firstMeasure = 1)
    {
        using var bitmap = SKBitmap.Decode(png) ?? throw new InvalidDataException("Invalid score page PNG.");
        var ink = InkMask(bitmap);
        var rows = ProjectRows(ink, bitmap.Width, bitmap.Height);
        var lines = Peaks(rows, Math.Max(bitmap.Width * .15, rows.Max() * .52)).Select(p => p.Center).ToArray();
        var staves = FindStaves(lines);
        var systems = GroupStaves(staves, ink, bitmap.Width);
        var measure = firstMeasure;
        return systems.Select((band, index) =>
        {
            var system = Describe(band, systems, index, ink, bitmap.Width, bitmap.Height, page, measure);
            measure += system.Bars.Count;
            return system;
        }).ToArray();
    }

    private static ScoreSystem Describe(Band band, IReadOnlyList<Band> systems, int index, byte[] ink,
        int width, int height, int page, int measure)
    {
        var columns = ProjectColumns(ink, width, band.Top, band.Bottom + 1);
        var edges = Peaks(columns, band.LineCount * .65).Where(p => p.End - p.Start > width * .12).ToArray();
        var left = edges.FirstOrDefault()?.Start ?? Array.FindIndex(columns, n => n >= band.LineCount);
        var right = edges.LastOrDefault()?.End ?? Array.FindLastIndex(columns, n => n >= band.LineCount) + 1;
        left = Math.Clamp(left, 0, width - 1);
        right = Math.Clamp(right, left + 1, width);
        var boundaries = BarBoundaries(columns, band, left, right);
        var bars = boundaries.Zip(boundaries.Skip(1), (a, b) => (a, b))
            .Select((p, i) => new ScorePrepBar(measure + i, (double)p.a / width, (double)p.b / width)).ToArray();
        var topLimit = index == 0 ? 0 : (systems[index - 1].Bottom + band.Top) / 2;
        var bottomLimit = index + 1 == systems.Count ? height : (band.Bottom + systems[index + 1].Top) / 2;
        var pad = 2 * band.Spacing;
        var top = Math.Max(topLimit, band.Top - pad);
        var bottom = Math.Min(bottomLimit, band.Bottom + pad + 1);
        return new ScoreSystem
        {
            Page = page, SystemIndex = index + 1, SystemOnPage = index + 1,
            FirstMeasure = measure, LastMeasure = measure + bars.Length - 1, Bars = bars,
            Bbox = new BoundingBox((double)left / width, (double)top / height,
                (double)(right - left) / width, (double)(bottom - top) / height)
        };
    }

    private static int[] BarBoundaries(int[] profile, Band band, int left, int right)
    {
        var threshold = (band.Bottom - band.Top + 1) * .76;
        var clearance = Math.Max(2, band.Spacing * 1.4);
        var peaks = Peaks(profile, threshold).Where(p => p.End - p.Start <= band.Spacing * 2)
            .Select(p => p.Center).Where(x => x - left > clearance && right - x > clearance);
        var boundaries = new List<int> { left };
        foreach (var peak in peaks)
            if (peak - boundaries[^1] > clearance)
                boundaries.Add(peak);
        boundaries.Add(right);
        return boundaries.ToArray();
    }

    private static List<Band> FindStaves(int[] lines)
    {
        var staves = new List<Band>();
        for (var i = 0; i + 4 < lines.Length;)
        {
            var span = lines.AsSpan(i, 5);
            var spacing = (span[4] - span[0]) / 4.0;
            if (IsStaff(span, spacing))
            {
                staves.Add(new Band(span[0], span[4], (int)Math.Round(spacing), 5));
                i += 5;
                continue;
            }
            i++;
        }
        return staves;
    }

    private static bool IsStaff(ReadOnlySpan<int> lines, double spacing)
    {
        for (var i = 1; i < lines.Length; i++)
            if (Math.Abs(lines[i] - lines[i - 1] - spacing) > Math.Max(1, spacing * .33))
                return false;
        return spacing >= 2;
    }

    private static List<Band> GroupStaves(IEnumerable<Band> staves, byte[] ink, int width)
    {
        var systems = new List<Band>();
        foreach (var staff in staves)
        {
            var previous = systems.LastOrDefault();
            if (previous is not null && Connected(previous, staff, ink, width))
                systems[^1] = previous with { Bottom = staff.Bottom, LineCount = previous.LineCount + staff.LineCount };
            else
                systems.Add(staff);
        }
        return systems;
    }

    private static bool Connected(Band a, Band b, byte[] ink, int width)
    {
        var gap = b.Top - a.Bottom - 1;
        return gap > 0 && gap <= 12 * Math.Max(a.Spacing, b.Spacing) &&
            ProjectColumns(ink, width, a.Bottom + 1, b.Top).Max() >= gap * .88;
    }

    private static IEnumerable<Peak> Peaks(int[] profile, double threshold)
    {
        for (var i = 0; i < profile.Length;)
        {
            var start = i;
            while (i < profile.Length && profile[i] >= threshold)
                i++;
            if (i > start)
                yield return new Peak(start, i);
            i = Math.Max(i, start + 1);
        }
    }

    private static byte[] InkMask(SKBitmap bitmap)
    {
        var pixels = bitmap.Pixels;
        var ink = new byte[pixels.Length];
        for (var i = 0; i < pixels.Length; i++)
        {
            var c = pixels[i];
            var luminance = (299 * c.Red + 587 * c.Green + 114 * c.Blue) / 1000;
            ink[i] = (byte)((255 - luminance) * c.Alpha > 105 * 255 ? 1 : 0);
        }
        return ink;
    }

    private static int[] ProjectRows(byte[] ink, int width, int height)
    {
        var rows = new int[height];
        for (var y = 0; y < height; y++)
            rows[y] = Sum(ink.AsSpan(y * width, width));
        return rows;
    }

    private static int Sum(ReadOnlySpan<byte> values)
    {
        var total = 0;
        foreach (var value in values)
            total += value;
        return total;
    }

    private static int[] ProjectColumns(byte[] ink, int width, int top, int end)
    {
        var columns = new int[width];
        for (var y = top; y < end; y++)
            AddRow(columns, ink.AsSpan(y * width, width));
        return columns;
    }

    private static void AddRow(int[] columns, ReadOnlySpan<byte> row)
    {
        for (var x = 0; x < row.Length; x++)
            columns[x] += row[x];
    }

    private sealed record Peak(int Start, int End) { public int Center => (Start + End - 1) / 2; }
    private sealed record Band(int Top, int Bottom, int Spacing, int LineCount);
}
