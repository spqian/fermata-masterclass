using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Fermata.Agent.Tests;

public sealed class LessonTeacherServiceTests
{
    private const string Reply = """
        ```json
        {"summary":"Shape the line toward the cadence.","played_measures":[13],"lesson":{},"comments":[
          {"id":"shape","category":"musical","summary":"Shape the line","text":"Release into the cadence.","measure":13}]}
        ```
        """;

    private const string ReviewedReply = """
        {"summary":"Reviewed: shape the line with a calmer release.","played_measures":[13],"lesson":{},"comments":[
          {"id":"shape","category":"musical","summary":"Shape the line","text":"Release gently into the cadence.","measure":13}]}
        """;

    [Theory]
    [InlineData(true, "grounded")]
    [InlineData(false, "quick_take")]
    public async Task PersistsEvidenceAwareLessonAndRunsSingleTurnNeonAudioReview(bool grounded, string mode)
    {
        var storage = new MemoryStorage();
        var session = TestContext.Session(grounded);
        var masterclass = await SeedAsync(storage, session, TestContext.Token);
        var fake = new FakeGemini
        {
            JsonReply = ReviewedReply,
            ToolLoop = async (request, tools, handle, _, ct) =>
            {
                Assert.Equal("gemini-4-carbon", request.Model);
                await AssertPromptAsync(request, tools, handle, grounded, ct);
                return new()
                {
                    Response = new() { Parts = [new() { Text = Reply }] },
                    ToolCalls = grounded ? [new() { Name = "read_score" }] : []
                };
            }
        };
        using var provider = TestContext.Services(storage, fake);
        using var scope = provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ITeacherService>();
        var result = await service.TeachLessonAsync(session, masterclass, "key", TestContext.Token);

        var lesson = await storage.ReadJsonAsync<TeacherLessonOutput>(Key(session, "lesson/comments_enriched.json"), TestContext.Token);
        Assert.Equal("Reviewed: shape the line with a calmer release.", lesson?.Summary);
        Assert.Equal(result.Summary, lesson?.Summary);
        Assert.Equal(mode, lesson?.Metadata?["mode"].GetString());
        Assert.Equal(grounded ? 13 : (int?)null, Assert.Single(result.Comments).Measure);
        Assert.Equal(grounded ? 4.5 : (double?)null, Assert.Single(result.Comments).Start);
        Assert.Equal(grounded ? 1 : 0, (await storage.ReadJsonAsync<ToolCallAudit[]>(
            Key(session, "analysis/teach_tool_calls.json"), TestContext.Token))!.Length);
        Assert.True(await storage.ExistsAsync(Key(session, "llm/raw_teacher_response.json"), TestContext.Token));
        Assert.True(await storage.ExistsAsync(Key(session, "llm/raw_teacher_review_response.json"), TestContext.Token));

        var review = Assert.Single(fake.JsonRequests);
        Assert.Equal("gemini-4-neon", review.Model);
        var reviewParts = Assert.Single(review.Turns).Parts;
        Assert.Contains("Draft lesson to review", string.Join('\n', reviewParts.Select(part => part.Text)));
        Assert.Equal("audio/wav", Assert.Single(reviewParts, part => part.FileData is not null).FileData!.MimeType);
        Assert.Equal(["video/mp4", "audio/wav"], fake.Uploads);
    }

    [Fact]
    public async Task SkipsReviewPassWhenTeacherModelAlreadyMatchesReviewModel()
    {
        var storage = new MemoryStorage();
        var session = TestContext.Session(grounded: false);
        var masterclass = await SeedAsync(storage, session, TestContext.Token);
        var fake = new FakeGemini
        {
            ToolLoop = (request, _, _, _, _) =>
            {
                Assert.Equal("gemini-4-neon", request.Model);
                return Task.FromResult(new GeminiToolLoopResult { Response = new() { Parts = [new() { Text = Reply }] } });
            }
        };
        using var provider = TestContext.Services(storage, fake, geminiOptions: opt => opt.TeacherModel = "gemini-4-neon");
        using var scope = provider.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<ITeacherService>()
            .TeachLessonAsync(session, masterclass, "key", TestContext.Token);

        Assert.Equal("Shape the line toward the cadence.", result.Summary);
        Assert.Empty(fake.JsonRequests);
        Assert.False(await storage.ExistsAsync(Key(session, "llm/raw_teacher_review_response.json"), TestContext.Token));
    }

    private static async Task AssertPromptAsync(GeminiRequest request, IReadOnlyList<GeminiToolDeclaration> tools,
        GeminiToolHandler handle, bool grounded, CancellationToken ct)
    {
        var parts = Assert.Single(request.Turns).Parts;
        var text = string.Join('\n', parts.Select(part => part.Text));
        Assert.Contains("Prior takes", text);
        Assert.Contains("Keep the repeated notes light", text);
        Assert.Equal("video/mp4", Assert.Single(parts, part => part.FileData is not null).FileData!.MimeType);
        if (grounded)
        {
            Assert.Contains("uploaded score image is the authority", request.SystemInstruction);
            Assert.Contains("Gb4", text);
            Assert.Equal("image/png", Assert.Single(parts, part => part.InlineData is not null).InlineData!.MimeType);
            Assert.Contains(tools, tool => tool.Name == "read_score");
            var crop = await handle(new("read_score", TestContext.Json("""{"measure":13}""")), ct);
            Assert.Contains(crop, part => part.InlineData?.MimeType == "image/png");
            return;
        }
        Assert.Contains("Quick Take (video-only)", request.SystemInstruction);
        Assert.DoesNotContain("Gb4", text);
        Assert.DoesNotContain(parts, part => part.InlineData is not null);
        Assert.Equal("watch_clip", Assert.Single(tools).Name);
    }

    private static async Task<MasterclassManifest> SeedAsync(MemoryStorage storage, SessionManifest session, CancellationToken ct)
    {
        var masterclass = new MasterclassManifest
        {
            Masterclass = new("tenant", "user", "piece"), PieceName = "Adagio", Lessons = ["prior", "current"]
        };
        var prior = new SessionRef("tenant", "user", "prior");
        await storage.WriteJsonAsync(StorageKeys.SessionArtifact(prior, "lesson/comments_enriched.json"),
            new TeacherLessonOutput { Summary = "First reading", Lesson = new() { ThisWeekPractice = ["Keep the repeated notes light"] } }, ct);
        await storage.WriteBytesAsync(Key(session, "artifacts/video_480p.mp4"), new byte[] { 1, 2 }, ct);
        await storage.WriteBytesAsync(Key(session, "artifacts/audio_16k.wav"), new byte[] { 3, 4 }, ct);
        await storage.WriteJsonAsync(Key(session, "score/score_map.json"),
            new ScoreMap { PlayedMeasures = [13], Bars = [new() { Measure = 13, StartSec = 4.5 }] }, ct);
        string MasterclassKey(string path) => StorageKeys.MasterclassArtifact(masterclass.Masterclass, path);
        await storage.WriteJsonAsync(MasterclassKey("reference/verified_score.json"), new VerifiedScore
        {
            Notes = [new() { NoteId = "target", Measure = 13, BeatInBar = 1, Names = ["Gb4"], PitchMidi = [66] }]
        }, ct);
        await storage.WriteJsonAsync(MasterclassKey("reference/score_prep.json"),
            new ScorePrepResult { PageKeys = ["reference/page.png"] }, ct);
        await storage.WriteBytesAsync(MasterclassKey("reference/page.png"), FakeCropper.Png, ct);
        return masterclass;
    }

    private static string Key(SessionManifest session, string artifact) => StorageKeys.SessionArtifact(session.Session, artifact);
}
