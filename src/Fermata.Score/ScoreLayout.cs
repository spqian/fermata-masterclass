using Fermata.Core.Models;

namespace Fermata.Score;

internal static class ScoreLayout
{
    public static IReadOnlyList<ScorePage> FromVisual(IReadOnlyList<IReadOnlyList<ScoreSystem>> visual)
    {
        var ordinal = 0;
        return visual.Select((systems, i) => ToPage(i + 1,
            systems.Select(s => s with { System = ++ordinal }).ToArray())).ToArray();
    }

    public static ScorePage FromImgPos(int page, int width, int height,
        IReadOnlyList<MusicXmlScoreReader.MeasureMark> measures)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var groups = XmlSystems(measures, page);
        var systems = groups.Length > 1
            ? groups.Select(g => Positioned(measures.Where(m => g.Numbers.Contains(m.Number))).ToArray())
                .Where(g => g.Length > 0).OrderBy(g => g.Average(m => m.Position.MedianY))
            : ClusterByY(Positioned(measures), height * .05);

        return ToPage(page, systems.Select((group, i) => PositionedSystem(page, i + 1, width, height, group)).ToArray());
    }

    private static IEnumerable<PositionedMeasure> Positioned(IEnumerable<MusicXmlScoreReader.MeasureMark> measures) =>
        measures.Where(m => m.ImagePos is not null).Select(m => new PositionedMeasure(m.Number, m.ImagePos!));

    private static IEnumerable<PositionedMeasure[]> ClusterByY(IEnumerable<PositionedMeasure> measures, double tolerance)
    {
        var group = new List<PositionedMeasure>();
        foreach (var measure in measures.OrderBy(m => m.Position.MedianY))
        {
            if (group.Count > 0 && measure.Position.MedianY - group[0].Position.MedianY > tolerance)
            {
                yield return group.ToArray();
                group.Clear();
            }
            group.Add(measure);
        }
        if (group.Count > 0)
            yield return group.ToArray();
    }

    private static ScoreSystem PositionedSystem(int page, int index, int width, int height, PositionedMeasure[] group)
    {
        var ordered = group.OrderBy(m => m.Position.MinX).ToArray();
        var left = Fraction(ordered[0].Position.MinX / width - .015);
        var right = Fraction(ordered.Max(m => m.Position.MaxX) / width + .015);
        var top = Fraction(ordered.Min(m => m.Position.MinY) / height - .035);
        var bottom = Fraction(ordered.Max(m => m.Position.MaxY) / height + .035);
        var bars = new ScorePrepBar[ordered.Length];
        var start = left;
        for (var i = 0; i < ordered.Length; i++)
        {
            var end = right;
            if (i + 1 < ordered.Length)
            {
                var (current, next) = (ordered[i].Position, ordered[i + 1].Position);
                var divider = (Math.Min(current.MaxX, next.MinX) + next.MinX) / (2 * width);
                end = Fraction(divider);
            }
            bars[i] = new ScorePrepBar(ordered[i].Number, start, end);
            start = end;
        }
        return new ScoreSystem
        {
            Page = page, System = index, SystemIndex = index, SystemOnPage = index,
            FirstMeasure = bars.Min(b => b.BarNumber), LastMeasure = bars.Max(b => b.BarNumber),
            Bbox = new BoundingBox(left, top, right - left, bottom - top), Bars = bars
        };
    }

    private static double Fraction(double value) => Math.Clamp(value, 0, 1);

    public static IReadOnlyList<ScorePage> Reconcile(IReadOnlyList<IReadOnlyList<ScoreSystem>> visual,
        IReadOnlyList<MusicXmlScoreReader.MeasureMark> measures, int startPage = 1)
    {
        var detected = visual.SelectMany(s => s).ToArray();
        var firstPage = detected.FirstOrDefault()?.Page ?? startPage;
        var xmlSystems = XmlSystems(measures, firstPage);
        var systemCount = measures.Count == 0 ? 0 : Math.Max(1, detected.Length);
        var hasPageBreaks = measures.Skip(1).Any(m => m.NewPage);
        var useXml = xmlSystems.Length == detected.Length || hasPageBreaks || detected.Length == 0;
        var systems = useXml
            ? XmlLayout(xmlSystems, detected, hasPageBreaks || detected.Length == 0, startPage + visual.Count - 1)
            : VisualLayout(detected.Take(systemCount).ToArray(), measures);
        var byPage = systems.ToLookup(s => s.Page);
        return Enumerable.Range(startPage, visual.Count).Select(page => ToPage(page, byPage[page].ToArray())).ToArray();
    }

    private static XmlSystem[] XmlSystems(IReadOnlyList<MusicXmlScoreReader.MeasureMark> measures, int firstPage)
    {
        var group = 0;
        var page = firstPage;
        return measures.Select((m, i) =>
        {
            page += i > 0 && m.NewPage ? 1 : 0;
            group += i > 0 && (m.NewPage || m.NewSystem) ? 1 : 0;
            return (Group: group, Page: page, m.Number);
        }).GroupBy(x => x.Group).Select(g => new XmlSystem(g.First().Page, g.Select(x => x.Number).ToArray())).ToArray();
    }

    private static ScoreSystem[] XmlLayout(XmlSystem[] xml, ScoreSystem[] detected, bool byPage, int lastPage)
    {
        if (!byPage)
            return xml.Select((s, i) => Number(detected[i], s.Numbers, i + 1)).ToArray();
        var visual = detected.ToLookup(s => s.Page);
        return xml.Select(s => s with { Page = Math.Min(s.Page, lastPage) }).GroupBy(s => s.Page)
            .SelectMany(g => MatchPage(g.Key, g.ToArray(), visual[g.Key].ToArray()))
            .Select((s, i) => s with { System = i + 1 }).ToArray();
    }

    private static IEnumerable<ScoreSystem> MatchPage(int page, XmlSystem[] xml, ScoreSystem[] detected) =>
        xml.Select((s, i) => Number(detected.Length == xml.Length ? detected[i] : new ScoreSystem
        {
            Page = page, SystemIndex = i + 1, SystemOnPage = i + 1, FirstMeasure = 0, LastMeasure = 0,
            Bbox = new BoundingBox(0, (double)i / xml.Length, 1, 1d / xml.Length)
        }, s.Numbers, 0));

    private static ScoreSystem[] VisualLayout(ScoreSystem[] detected, IReadOnlyList<MusicXmlScoreReader.MeasureMark> measures)
    {
        var offset = 0;
        return detected.Take(measures.Count).Select((system, i) =>
        {
            var remaining = measures.Count - offset;
            var reserve = Math.Min(detected.Length, measures.Count) - i - 1;
            var count = reserve == 0 ? remaining : Math.Clamp(system.Bars.Count, 1, remaining - reserve);
            var numbers = measures.Skip(offset).Take(count).Select(m => m.Number).ToArray();
            offset += count;
            return Number(system, numbers, i + 1);
        }).ToArray();
    }

    private static ScoreSystem Number(ScoreSystem system, int[] numbers, int ordinal)
    {
        var box = system.Bbox ?? new BoundingBox(0, 0, 1, 1);
        var bars = system.Bars.Count == numbers.Length
            ? system.Bars.Select((b, i) => b with { BarNumber = numbers[i] }).ToArray()
            : numbers.Select((n, i) => new ScorePrepBar(n, box.X + box.W * i / numbers.Length,
                box.X + box.W * (i + 1) / numbers.Length)).ToArray();
        return system with { System = ordinal, FirstMeasure = numbers[0], LastMeasure = numbers[^1], Bars = bars };
    }

    internal static ScorePage ToPage(int page, ScoreSystem[] systems) => new()
    {
        Page = page, Kind = systems.Length == 0 ? "non_music" : "music", Systems = systems,
        FirstMeasure = systems.FirstOrDefault()?.FirstMeasure, LastMeasure = systems.LastOrDefault()?.LastMeasure
    };

    private sealed record XmlSystem(int Page, int[] Numbers);
    private sealed record PositionedMeasure(int Number, MusicXmlScoreReader.MeasurePosition Position);
}
