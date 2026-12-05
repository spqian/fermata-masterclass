using System.Text;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Microsoft.Extensions.Options;
using SkiaSharp;

namespace Fermata.Score;

public sealed class ScorePrepService(IObjectStorage storage, PdfRasterizer rasterizer,
    PhotoScoreNormalizer photos, HomrRunner homr, AudiverisRunner audiveris, MusicXmlScoreReader reader,
    VisualBarlineDetector detector, IOptions<ScoreOptions> options) : IScorePrepService
{
    public async Task<ScorePrepResult> PrepareScoreAsync(MasterclassManifest mc, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var directory = Directory.CreateDirectory($".fermata-score-{Guid.NewGuid():N}").FullName;
        try
        {
            var pdf = Path.Combine(directory, "score.pdf");
            var useHomr = homr.IsConfigured;
            var useAudiveris = !useHomr && audiveris.IsConfigured;
            var paths = await StagePagesAsync(mc, pdf, directory, useAudiveris, ct);
            var keys = await PersistPagesAsync(mc, paths, ct);
            var (score, pages, xmlKey) = useHomr
                ? await ReadHomrAsync(mc, paths, ct)
                : await ReadFallbackAsync(mc, paths, pdf, directory, useAudiveris, ct);
            var prep = new ScorePrepResult
            {
                PageCount = pages.Count, PageKeys = keys, Pages = pages,
                FirstMusicPage = pages.FirstOrDefault(p => p.Systems.Count > 0)?.Page,
                Instrument = mc.Instrument, MusicXmlKey = xmlKey
            };
            await storage.WriteJsonAsync(ScoreArtifacts.Key(mc, ScoreArtifacts.Verified), score, ct);
            await storage.WriteJsonAsync(ScoreArtifacts.Key(mc, ScoreArtifacts.Prep), prep, ct);
            return prep;
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private async Task<(VerifiedScore Score, IReadOnlyList<ScorePage> Pages, string? XmlKey)> ReadHomrAsync(
        MasterclassManifest mc, IReadOnlyList<string> paths, CancellationToken ct)
    {
        using var slots = new SemaphoreSlim(Math.Max(1, options.Value.HomrConcurrency));
        async Task<string> RecognizeAsync(string path)
        {
            await slots.WaitAsync(ct);
            try { return await homr.RecognizePageAsync(path, ct); }
            finally { slots.Release(); }
        }

        var documents = await Task.WhenAll(paths.Select(RecognizeAsync));
        var id = mc.Masterclass.MasterclassId;
        var notes = new List<VerifiedNote>();
        var pages = new List<ScorePage>();
        ScoreKeySignature? keySignature = null;
        string? xmlKey = null;
        var nextMeasure = 1;
        var ordinal = 0;
        for (var i = 0; i < documents.Length; i++)
        {
            var page = i + 1;
            var reading = reader.ReadDocument(documents[i], id, provenance: "homr");
            var numbers = reading.Measures.Select(m => m.Number).Concat(reading.Score.Notes.Select(n => n.Measure))
                .Distinct().ToDictionary(n => n, _ => nextMeasure++);
            var measures = reading.Measures.Select(m => m with { Number = numbers[m.Number] }).ToArray();
            notes.AddRange(reading.Score.Notes.Select(n => n with
            {
                Measure = numbers[n.Measure], NoteId = MusicXmlScoreReader.NoteId(numbers[n.Measure], n.BeatInBar, n.Names)
            }).OrderBy(n => n.Measure).ThenBy(n => n.BeatInBar));
            keySignature ??= reading.Score.KeySignature;

            var layout = await ReadHomrLayoutAsync(paths[i], page, nextMeasure, measures, ct);
            if (numbers.Count == 0)
                nextMeasure += layout.Systems.Sum(s => s.Bars.Count);
            pages.Add(layout with { Systems = layout.Systems.Select(s => s with { System = ++ordinal }).ToArray() });

            var key = ScoreArtifacts.Key(mc, documents.Length == 1
                ? ScoreArtifacts.MusicXml : ScoreArtifacts.PageMusicXml(page));
            await storage.WriteBytesAsync(key, Encoding.UTF8.GetBytes(documents[i]), ct);
            if (documents.Length == 1)
                xmlKey = key;
        }
        return (new VerifiedScore { MasterclassId = id, Notes = notes, KeySignature = keySignature }, pages, xmlKey);
    }

    private async Task<ScorePage> ReadHomrLayoutAsync(string path, int page, int nextMeasure,
        IReadOnlyList<MusicXmlScoreReader.MeasureMark> measures, CancellationToken ct)
    {
        var png = await File.ReadAllBytesAsync(path, ct);
        if (measures.Any(m => m.ImagePos is not null))
        {
            var bounds = SKBitmap.DecodeBounds(png);
            return ScoreLayout.FromImgPos(page, bounds.Width, bounds.Height, measures);
        }
        var visual = detector.Detect(png, page, measures.Count == 0 ? nextMeasure : measures[0].Number);
        return measures.Count == 0
            ? ScoreLayout.ToPage(page, visual.ToArray())
            : ScoreLayout.Reconcile([visual], measures, startPage: page)[0];
    }

    private async Task<(VerifiedScore Score, IReadOnlyList<ScorePage> Pages, string? XmlKey)> ReadFallbackAsync(
        MasterclassManifest mc, IReadOnlyList<string> paths, string pdf, string directory, bool useAudiveris,
        CancellationToken ct)
    {
        var id = mc.Masterclass.MasterclassId;
        if (!useAudiveris)
            return (new VerifiedScore { MasterclassId = id, Notes = [] }, await ReadLayoutAsync(paths, null, ct), null);
        var xml = await audiveris.RecognizeAsync(pdf, directory, ct);
        var reading = reader.ReadDocument(xml, id);
        var key = ScoreArtifacts.Key(mc, ScoreArtifacts.MusicXml);
        await storage.WriteBytesAsync(key, Encoding.UTF8.GetBytes(xml), ct);
        return (reading.Score, await ReadLayoutAsync(paths, reading.Measures, ct), key);
    }

    private async Task<IReadOnlyList<string>> StagePagesAsync(MasterclassManifest mc, string pdf, string directory,
        bool useAudiveris, CancellationToken ct)
    {
        var pdfKey = ScoreArtifacts.Key(mc, ScoreArtifacts.Pdf);
        if (await storage.ExistsAsync(pdfKey, ct))
        {
            await storage.ReadToFileAsync(pdfKey, pdf, ct);
            return await rasterizer.RenderAsync(pdf, directory, ct);
        }
        var uploaded = mc.Artifacts.Where(a => a.Key.StartsWith(ScoreArtifacts.Photos, StringComparison.Ordinal))
            .OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => a.Value).ToArray();
        if (uploaded.Length == 0)
            throw new FileNotFoundException("No reference/score_pdf or reference/score_photos/ pages found.", pdfKey);
        var paths = new List<string>();
        foreach (var key in uploaded)
        {
            var path = Path.Combine(directory, FormattableString.Invariant($"page-{paths.Count + 1:000}.png"));
            await File.WriteAllBytesAsync(path, photos.Normalize(await storage.ReadBytesAsync(key, ct)), ct);
            paths.Add(path);
        }
        if (useAudiveris)
            PhotoScoreNormalizer.WritePdf(pdf, paths, options.Value.RasterDpi, ct);
        return paths;
    }

    private async Task<IReadOnlyList<string>> PersistPagesAsync(MasterclassManifest mc, IReadOnlyList<string> paths,
        CancellationToken ct)
    {
        var keys = paths.Select((_, i) => ScoreArtifacts.Key(mc, ScoreArtifacts.Page(i + 1))).ToArray();
        for (var i = 0; i < keys.Length; i++)
            await storage.WriteFromFileAsync(keys[i], paths[i], ct);
        return keys;
    }

    private async Task<IReadOnlyList<ScorePage>> ReadLayoutAsync(IReadOnlyList<string> paths,
        IReadOnlyList<MusicXmlScoreReader.MeasureMark>? measures, CancellationToken ct)
    {
        var visual = new List<IReadOnlyList<ScoreSystem>>();
        var measure = 1;
        foreach (var path in paths)
        {
            var systems = detector.Detect(await File.ReadAllBytesAsync(path, ct), visual.Count + 1, measure);
            visual.Add(systems);
            measure += systems.Sum(s => s.Bars.Count);
        }
        return measures is null ? ScoreLayout.FromVisual(visual) : ScoreLayout.Reconcile(visual, measures);
    }
}
