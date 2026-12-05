using System.Text.Json;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Serialization;
using Microsoft.Extensions.Options;

namespace Fermata.Score.Tests;

public sealed class GeminiVisionScoreReaderTests
{
    [Fact]
    public async Task VerifierWithoutAudiverisPersistsVisionLayoutAndNotesInPageOrder()
    {
        using var data = new ScoreTestData();
        var ct = CancellationToken.None;
        var prep = data.Prep() with
        {
            PageCount = 3,
            PageKeys = [data.Key("title.png"), data.Key("music-1.png"), data.Key("music-2.png")]
        };
        for (var i = 0; i < prep.PageKeys.Count; i++)
            await data.Storage.WriteBytesAsync(prep.PageKeys[i], ScoreTestData.Png(i + 1, 1), ct);
        await data.Storage.WriteJsonAsync(data.Key("verified_score.json"), new VerifiedScore { Notes = [] }, ct);
        var client = new VisionClient(
            """{"is_music_page":false,"key_fifths":0,"beats_per_bar":0,"systems":[]}""",
            """
            {"is_music_page":true,"key_fifths":-2,"beats_per_bar":4,"systems":[
              {"bbox":{"x":-0.25,"y":0.75,"w":1.5,"h":0.5},"bars":[
                {"x_start":-0.1,"x_end":1.1,"notes":[
                  {"beat":1,"pitch_midi":[20,63,70,109],"duration_beats":0.5},
                  {"beat":1.5,"pitch_midi":[109],"duration_beats":0.5},
                  {"beat":2,"pitch_midi":[72],"duration_beats":1}
                ]}
              ]}
            ]}
            """,
            """
            {"is_music_page":true,"key_fifths":2,"beats_per_bar":4,"systems":[
              {"bbox":{"x":0.25,"y":0.25,"w":0.5,"h":0.25},"bars":[
                {"x_start":0.25,"x_end":0.5,"notes":[]},
                {"x_start":0.75,"x_end":0.5,"notes":[{"beat":2.5,"pitch_midi":[66],"duration_beats":1.5}]}
              ]},
              {"bbox":{"x":0.25,"y":0.5,"w":0.5,"h":0.25},"bars":[
                {"x_start":0.25,"x_end":0.75,"notes":[]}
              ]}
            ]}
            """);
        var options = Options.Create(new ScoreOptions { VerifierModel = "vision-test-model" });
        var reader = new GeminiVisionScoreReader(data.Storage, client, options);
        var verifier = new ScoreVerifier(data.Storage, new ScoreCropper(data.Storage), client, options, reader);

        var score = await verifier.VerifyScoreAsync(data.Masterclass, prep, "test-key", ct);

        var layout = Assert.IsType<ScorePrepResult>(await data.Storage.ReadJsonAsync<ScorePrepResult>(data.Key("score_prep.json"), ct));
        Assert.Equal(2, layout.FirstMusicPage);
        Assert.Equal(prep.PageKeys, layout.PageKeys);
        Assert.Equal("non_music", layout.Pages[0].Kind);
        Assert.Empty(layout.Pages[0].Systems);
        var systems = layout.Pages.SelectMany(p => p.Systems).ToArray();
        Assert.Equal([1, 2, 3], systems.Select(s => s.System!.Value));
        Assert.Equal([1, 1, 2], systems.Select(s => s.SystemIndex!.Value));
        Assert.Equal(new BoundingBox(0, .75, 1, .25), systems[0].Bbox);
        Assert.Equal(new ScorePrepBar(1, 0, 1), Assert.Single(systems[0].Bars));
        Assert.Equal([new ScorePrepBar(2, .25, .5), new ScorePrepBar(3, .5, .75)], systems[1].Bars);
        Assert.Equal(4, layout.Pages[2].LastMeasure);

        var persisted = Assert.IsType<VerifiedScore>(await data.Storage.ReadJsonAsync<VerifiedScore>(data.Key("verified_score.json"), ct));
        Assert.Equal(["v-m1-n1", "v-m1-n2", "v-m3-n1"], persisted.Notes.Select(n => n.NoteId));
        Assert.Equal(score.Notes.Select(n => n.NoteId), persisted.Notes.Select(n => n.NoteId));
        Assert.Equal([63, 70], persisted.Notes[0].PitchMidi);
        Assert.Equal(["Eb4", "Bb4"], persisted.Notes[0].Names);
        Assert.Equal(["F#4"], persisted.Notes[2].Names);
        Assert.Equal(2.5, persisted.Notes[2].BeatInBar);
        Assert.Equal(1.5, persisted.Notes[2].DurationBeats);
        Assert.All(persisted.Notes, n =>
        {
            Assert.Equal("gemini_vision", n.Provenance);
            Assert.Equal(.85, n.Confidence);
        });
        Assert.Equal(3, persisted.LlmUsage.Count);
        Assert.All(persisted.LlmUsage, u => Assert.Equal(PipelineStageName.ScoreVerifier, u.Stage));
    }

    [Fact]
    public async Task ReaderKeepsOriginalLayoutWhenNoValidSystemsRemain()
    {
        using var data = new ScoreTestData();
        var ct = CancellationToken.None;
        var prep = data.Prep();
        await data.Storage.WriteBytesAsync(prep.PageKeys[0], ScoreTestData.Png(1, 1), ct);
        var reader = new GeminiVisionScoreReader(data.Storage, new VisionClient("""
            {"is_music_page":true,"key_fifths":0,"beats_per_bar":4,"systems":[
              {"bbox":{"x":2,"y":0,"w":0.5,"h":1},"bars":[{"x_start":0,"x_end":1,"notes":[]}]}
            ]}
            """), Options.Create(new ScoreOptions { VerifierModel = "vision-test-model" }));

        var (layout, score) = await reader.ReadAsync(data.Masterclass, prep, "test-key", ct);

        Assert.Same(prep, layout);
        Assert.Empty(score.Notes);
        Assert.Null(score.KeySignature);
        Assert.Equal(PipelineStageName.ScoreVerifier, Assert.Single(score.LlmUsage).Stage);
        var persisted = Assert.IsType<ScorePrepResult>(await data.Storage.ReadJsonAsync<ScorePrepResult>(data.Key("score_prep.json"), ct));
        Assert.Equal(prep.Pages[0].Systems[0].Bars, persisted.Pages[0].Systems[0].Bars);
    }

    private sealed class VisionClient(params string[] replies) : IGeminiClient
    {
        public Task<(T Value, LlmUsageRecord? Usage)> GenerateJsonAsync<T>(GeminiRequest request, string apiKey, CancellationToken ct)
        {
            Assert.Equal("test-key", apiKey);
            Assert.Equal("vision-test-model", request.Model);
            Assert.Equal(0d, request.Temperature);
            Assert.True(request.ResponseSchema?.GetProperty("properties").TryGetProperty("systems", out _));
            var image = Assert.IsType<GeminiInlineData>(Assert.Single(Assert.Single(request.Turns).Parts).InlineData);
            Assert.Equal("image/png", image.MimeType);
            // The PNG's IHDR width identifies the source page independently of request order.
            var width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(image.Data.Span[16..]);
            var value = JsonSerializer.Deserialize<T>(replies[width - 1], FermataJson.Options)!;
            return Task.FromResult<(T, LlmUsageRecord?)>((value, new LlmUsageRecord { Provider = "gemini", Model = request.Model }));
        }

        public Task<GeminiUploadedFile> UploadFileAsync(string path, string mimeType, string apiKey, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<GeminiToolLoopResult> GenerateWithToolsAsync(GeminiRequest request, IReadOnlyList<GeminiToolDeclaration> tools,
            GeminiToolHandler handleToolAsync, int maxToolCalls, string apiKey, CancellationToken ct,
            Action<int, IReadOnlyList<string>>? onProgress = null) => throw new NotSupportedException();
        public IAsyncEnumerable<GeminiResponse> StreamChatAsync(GeminiRequest request, string apiKey, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
