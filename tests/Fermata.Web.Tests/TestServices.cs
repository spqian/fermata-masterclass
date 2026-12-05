using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Fermata.Audio.Alignment;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;

namespace Fermata.Web.Tests;

internal sealed class TestGemini : IGeminiClient
{
    public string? LessonModel { get; private set; }
    public string? LessonKey { get; private set; }

    public Task<GeminiUploadedFile> UploadFileAsync(string path, string mimeType, string apiKey, CancellationToken ct) =>
        Task.FromResult(new GeminiUploadedFile("files/test", "https://example.invalid/media", mimeType));

    public Task<(T Value, LlmUsageRecord? Usage)> GenerateJsonAsync<T>(GeminiRequest request, string apiKey, CancellationToken ct)
    {
        if (request.ResponseSchema is { } schema && schema.GetProperty("properties").TryGetProperty("is_music_page", out _))
        {
            var vision = JsonSerializer.Deserialize<T>("""
                {"is_music_page":true,"key_fifths":0,"beats_per_bar":4,"systems":[
                  {"bbox":{"x":0.1,"y":0.2,"w":0.8,"h":0.3},"bars":[
                    {"x_start":0.1,"x_end":0.4,"notes":[{"beat":1,"pitch_midi":[60],"duration_beats":4}]},
                    {"x_start":0.4,"x_end":0.9,"notes":[{"beat":1,"pitch_midi":[62],"duration_beats":4}]}
                  ]}
                ]}
                """, Fermata.Core.Serialization.FermataJson.Options)!;
            return Task.FromResult<(T, LlmUsageRecord?)>((vision, null));
        }
        var json = typeof(T) == typeof(TeacherLessonOutput)
            ? """{"summary":"Shape the phrase","lesson":{"next_take":"Repeat slowly"},"comments":[{"id":"c1","category":"phrasing","summary":"Shape the release","text":"Try a gentler release.","measure":1,"start":0}]}"""
            : """{"allowed":true,"feedback":"Shape the release."}""";
        return Task.FromResult((JsonSerializer.Deserialize<T>(json, Fermata.Core.Serialization.FermataJson.Options)!, (LlmUsageRecord?)null));
    }

    public Task<GeminiToolLoopResult> GenerateWithToolsAsync(GeminiRequest request, IReadOnlyList<GeminiToolDeclaration> tools,
        GeminiToolHandler handleToolAsync, int maxToolCalls, string apiKey, CancellationToken ct,
        Action<int, IReadOnlyList<string>>? onProgress = null)
    {
        LessonModel = request.Model;
        LessonKey = apiKey;
        return Task.FromResult(new GeminiToolLoopResult
        {
            Response = new() { Parts = [new() { Text = """
                {"summary":"Shape the phrase","lesson":{"next_take":"Repeat slowly"},
                 "comments":[{"id":"c1","category":"phrasing","summary":"Shape the release","text":"Try a gentler release.","measure":1,"start":0}]}
                """ }] }
        });
    }

    public async IAsyncEnumerable<GeminiResponse> StreamChatAsync(GeminiRequest request, string apiKey,
        [EnumeratorCancellation] CancellationToken ct)
    {
        yield return new() { Parts = [new() { Text = "Practice " }] };
        await Task.Delay(10, ct);
        yield return new() { Parts = [new() { Text = "slowly." }] };
    }
}

internal sealed class TestFfmpeg : IFfmpegRunner
{
    public Task ExtractAudioAsync(string sourcePath, string wavPath, int sampleRate, CancellationToken ct)
    {
        const int payload = 4096;
        var wav = new byte[44 + payload];
        "RIFF"u8.CopyTo(wav);
        "WAVEfmt "u8.CopyTo(wav.AsSpan(8));
        "data"u8.CopyTo(wav.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28), sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34), 16);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), payload);
        return File.WriteAllBytesAsync(wavPath, wav, ct);
    }

    public Task TranscodePreviewVideoAsync(string sourcePath, string outputPath, CancellationToken ct) =>
        File.WriteAllBytesAsync(outputPath, "FAKE VIDEO"u8.ToArray(), ct);

    public Task ExtractVideoClipAsync(string sourcePath, string outputPath, double startSec, double endSec, CancellationToken ct) =>
        TranscodePreviewVideoAsync(sourcePath, outputPath, ct);

    public Task<IReadOnlyList<string>> ExtractFramesAsync(string sourcePath, string outputDirectory, double everySeconds, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<double> ProbeDurationSecAsync(string sourcePath, CancellationToken ct) => Task.FromResult(1d);
}

internal sealed class TestScorePrep(IObjectStorage storage) : IScorePrepService
{
    public async Task<ScorePrepResult> PrepareScoreAsync(MasterclassManifest mc, CancellationToken ct)
    {
        var page = StorageKeys.MasterclassArtifact(mc.Masterclass, "reference/score_pages/page-001.png");
        var prep = new ScorePrepResult { PageCount = 1, FirstMusicPage = 1, PageKeys = [page] };
        await storage.WriteBytesAsync(page, new byte[] { 137, 80, 78, 71 }, ct);
        await storage.WriteJsonAsync(StorageKeys.MasterclassArtifact(mc.Masterclass, "reference/score_prep.json"), prep, ct);
        await storage.WriteJsonAsync(StorageKeys.MasterclassArtifact(mc.Masterclass, "reference/verified_score.json"),
            new VerifiedScore { MasterclassId = mc.Masterclass.MasterclassId, Notes = [] }, ct);
        return prep;
    }
}

internal sealed class TestAudioTruth : IAudioTruthService
{
    private int calls;
    public int Calls => Volatile.Read(ref calls);
    public Func<CancellationToken, Task>? BeforeAlignment { get; set; }

    public async Task<(IReadOnlyList<TranscribedNote> Notes, AlignmentResult Alignment)> TranscribeAndAlignAsync(
        string wav16kPath, VerifiedScore score, string instrumentProfile, CancellationToken ct)
    {
        Assert.True(File.Exists(wav16kPath));
        Interlocked.Increment(ref calls);
        if (BeforeAlignment is { } wait)
            await wait(ct);
        TranscribedNote[] notes =
        [
            new() { PitchMidi = 60, StartSec = .25, EndSec = .75 },
            new() { PitchMidi = 62, StartSec = 2.25, EndSec = 2.75 }
        ];
        return (notes, new ScoreAligner().Align(notes, score, ct));
    }
}
