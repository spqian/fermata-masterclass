using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;
using Fermata.Core.Stores;
using Microsoft.Extensions.DependencyInjection;

namespace Fermata.Agent.Tests;

public sealed class DrillEvaluatorServiceTests
{
    [Fact]
    public async Task UsesParentTargetAndMetricsAndAppendsOneResultPerDrill()
    {
        var storage = new MemoryStorage();
        var parent = TestContext.Session();
        var drill = new SessionManifest { Session = new("tenant", "user", "drill"), Kind = SessionKind.Drill };
        await storage.WriteJsonAsync(StorageKeys.SessionArtifact(parent.Session, "lesson/comments_enriched.json"),
            new TeacherLessonOutput { Summary = "Practice", Lesson = new(), Comments =
                [new() { Id = "trill", Category = "technique", Summary = "Even attacks", Text = "Listen for even attacks." }] }, TestContext.Token);
        await storage.WriteBytesAsync(StorageKeys.SessionArtifact(drill.Session, "artifacts/audio_16k.wav"), new byte[] { 1 }, TestContext.Token);
        await storage.WriteJsonAsync(StorageKeys.SessionArtifact(drill.Session, "analysis/drill_metrics.json"),
            new DrillMetricsResult { NoteCount = 8, DurationSec = 2 }, TestContext.Token);
        var gemini = new FakeGemini { JsonReply = """{"feedback":"Repeat in groups of four."}""" };
        using var provider = TestContext.Services(storage, gemini);
        using var scope = provider.CreateScope();
        var evaluator = scope.ServiceProvider.GetRequiredService<IDrillEvaluator>();
        Assert.Equal("Repeat in groups of four.", await evaluator.EvaluateDrillAsync(drill, parent, "trill", "key", TestContext.Token));
        await evaluator.EvaluateDrillAsync(drill, parent, "trill", "key", TestContext.Token);
        var parts = gemini.JsonRequests[0].Turns[0].Parts;
        Assert.Contains("Listen for even attacks.", parts[0].Text);
        Assert.Contains("\"note_count\":8", parts[0].Text);
        Assert.Equal("audio/wav", parts[1].FileData!.MimeType);
        var thread = await new ChatStore(storage).LoadAsync(parent.Session, "cmt_trill", TestContext.Token);
        Assert.Equal("drill_result", Assert.Single(thread!.Messages).Metadata["type"].GetString());
    }
}
