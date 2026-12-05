using System.Text.Json;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Serialization;
using Microsoft.Extensions.Options;

namespace Fermata.Score.Tests;

public sealed class ScoreVerifierTests
{
    [Fact]
    public async Task PersistsCorrectionsWithStableIdentityAndOriginalReading()
    {
        using var data = new ScoreTestData();
        var ct = CancellationToken.None;
        var prep = data.Prep();
        var key = data.Key("verified_score.json");
        var candidate = ScoreTestData.Note(12, 1, "E5", 76);
        var confirmed = ScoreTestData.Note(13, 1, "G5", 79);
        await data.Storage.WriteJsonAsync(key, new VerifiedScore { Notes = [candidate, confirmed] }, ct);
        await data.Storage.WriteBytesAsync(prep.PageKeys[0], ScoreTestData.Png(200, 200), ct);
        var client = new CorrectionClient();
        var options = Options.Create(new ScoreOptions());
        var verifier = new ScoreVerifier(data.Storage, new ScoreCropper(data.Storage), client, options,
            new GeminiVisionScoreReader(data.Storage, client, options));

        var result = await verifier.VerifyScoreAsync(data.Masterclass, prep, "test-key", ct);
        await verifier.VerifyScoreAsync(data.Masterclass, prep, "test-key", ct);
        var persisted = Assert.IsType<VerifiedScore>(await data.Storage.ReadJsonAsync<VerifiedScore>(key, ct));

        Assert.Equal(1, client.RequestCount);
        Assert.Equal(candidate.NoteId, result.Notes[0].NoteId);
        Assert.Equal(["Eb5"], persisted.Notes[0].Names);
        Assert.Equal([75], persisted.Notes[0].PitchMidi);
        Assert.Equal(76, persisted.Notes[0].OmrReading?.EnumerateArray().Single().GetInt32());
        Assert.Equal("vlm_corrected", persisted.Notes[0].Provenance);
        Assert.Equal(.98, persisted.Notes[0].Confidence);
        Assert.Equal(["trill"], persisted.Notes[0].Ornaments);
        Assert.Equal("vlm_verified", persisted.Notes[1].Provenance);
        Assert.Equal(PipelineStageName.ScoreVerifier, Assert.Single(persisted.LlmUsage).Stage);
    }

    private sealed class CorrectionClient : IGeminiClient
    {
        public int RequestCount { get; private set; }

        public Task<(T Value, LlmUsageRecord? Usage)> GenerateJsonAsync<T>(GeminiRequest request, string apiKey, CancellationToken ct)
        {
            RequestCount++;
            Assert.Equal("gemini-4-carbon", request.Model);
            Assert.Equal("image/png", Assert.Single(request.Turns).Parts[0].InlineData?.MimeType);
            var value = JsonSerializer.Deserialize<T>("""
                {"notes":[{"note_id":"m12_b1.00_E5","pitch_midi":[75],"names":["Eb5"],"ornaments":["trill"],"confidence":0.98},
                          {"note_id":"m13_b1.00_G5","pitch_midi":[79],"confidence":0.99}]}
                """, FermataJson.Options)!;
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
