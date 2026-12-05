using System.Text;
using System.Text.Json;
using Fermata.Agent.Gemini;
using Fermata.Agent.Prompts;
using Fermata.Agent.Services;
using Fermata.Agent.Tools;
using Fermata.Core.Models;
using Microsoft.Extensions.Options;

namespace Fermata.Agent.Tests;

public sealed class AgentToolRegistryTests
{
    private readonly InstrumentProfileCatalog profiles = new();

    [Fact]
    public void PianoGetsChordVoicingButNotIntonationOnlyTool()
    {
        var registry = new AgentToolRegistry([new InspectChordTool(), new InspectBarTool(), new InspectNoteTool()]);
        var piano = registry.DeclarationsFor(profiles.Get("piano")).Select(tool => tool.Name).ToArray();
        var violin = registry.DeclarationsFor(profiles.Get("violin_solo")).Select(tool => tool.Name).ToArray();
        Assert.Contains("inspect_bar", piano);
        Assert.Contains("inspect_chord", piano);
        Assert.DoesNotContain("inspect_note", piano);
        Assert.Contains("inspect_note", violin);
        Assert.DoesNotContain("inspect_chord", violin);
    }

    [Fact]
    public async Task DispatchesReadScoreAndReturnsPngWithLocation()
    {
        var cropper = new FakeCropper();
        var registry = new AgentToolRegistry([new ReadScoreTool(cropper)]);
        var context = new AgentToolContext(TestContext.Session(true), profiles.Get("piano"), "key")
        {
            Masterclass = new() { Masterclass = new("tenant", "user", "piece"), PieceName = "Adagio" },
            ScorePrep = new()
        };
        var result = await registry.ExecuteAsync(context, new("read_score", TestContext.Json("""{"measure":13}""")), TestContext.Token);
        Assert.Equal(13, cropper.LastCrop?.Measure);
        var image = Assert.Single(result, part => part.InlineData is not null).InlineData!;
        Assert.Equal("image/png", image.MimeType);
        Assert.Equal(FakeCropper.Png, image.Data.ToArray());
        Assert.Equal("uploaded_score_image", TestContext.Json(result[0].Text!).GetProperty("source").GetString());
    }

    [Fact]
    public async Task FindsScorePitchTimingAndProvenanceForBarOrNote()
    {
        var registry = new AgentToolRegistry([new InspectBarTool(), new InspectNoteTool()]);
        var context = ExampleContext();
        var bar = await ExecuteAsync(registry, context, "inspect_bar", """{"measure":13}""", TestContext.Token);
        Assert.Equal(78, bar.GetProperty("rhythm").GetProperty("tempo_bpm").GetInt32());
        Assert.Equal(66, bar.GetProperty("score")[0].GetProperty("pitch_midi")[0].GetInt32());
        var note = await ExecuteAsync(registry, context, "inspect_note", """{"note_id":"target"}""", TestContext.Token);
        Assert.Equal(-18, note.GetProperty("pitch")[0].GetProperty("vibrato_center_cents").GetInt32());
        Assert.Equal("vlm_corrected", note.GetProperty("score")[0].GetProperty("provenance").GetString());
        Assert.Equal(21, note.GetProperty("timing")[0].GetProperty("timing_offset_ms").GetInt32());
        var missing = await ExecuteAsync(registry, context, "inspect_note", """{"note_id":"absent"}""", TestContext.Token);
        Assert.True(missing.TryGetProperty("error", out _));
    }

    [Fact]
    public async Task TrillMeasuresAttacksAndRejectsInsufficientEvidence()
    {
        var registry = new AgentToolRegistry([new MeasureTrillTool(new MemoryStorage())]);
        var context = ExampleContext() with { Onsets = [1, 1.1, 1.2, 1.3, 5] };
        var measured = await ExecuteAsync(registry, context, "measure_trill", """{"start_sec":1,"end_sec":1.5}""", TestContext.Token);
        Assert.Equal(10, measured.GetProperty("attack_rate_hz").GetDouble(), precision: 4);
        Assert.Equal(0, measured.GetProperty("ioi_std_dev_ms").GetDouble(), precision: 4);
        var missing = await ExecuteAsync(registry, context, "measure_trill", """{"start_sec":4,"end_sec":6}""", TestContext.Token);
        Assert.True(missing.TryGetProperty("error", out _));
    }

    [Fact]
    public async Task DynamicsReportsTheLouderAudioInterval()
    {
        var storage = new MemoryStorage();
        const string key = "audio.wav";
        await storage.WriteBytesAsync(key, ExampleWav(), TestContext.Token);
        var registry = new AgentToolRegistry([new MeasureDynamicsTool(storage)]);
        var result = await ExecuteAsync(registry, ExampleContext() with { AudioKey = key }, "measure_dynamics",
            """{"start_sec":0,"end_sec":0.4}""", TestContext.Token);
        var envelope = result.GetProperty("envelope");
        Assert.Equal(-20, envelope[0].GetProperty("relative_db").GetDouble(), precision: 1);
        Assert.Equal(0, envelope[1].GetProperty("relative_db").GetDouble());
    }

    [Fact]
    public async Task WatchClipIsAvailableInQuickTakeButRejectsWindowsOverTenSeconds()
    {
        var storage = new MemoryStorage();
        var fake = new FakeGemini();
        var media = new MediaArtifacts(storage, fake, Options.Create(new GeminiOptions
        {
            WorkingDirectory = Path.Combine(AppContext.BaseDirectory, "media-work")
        }));
        var key = "artifacts/video_480p.mp4";
        await storage.WriteBytesAsync(key, new byte[] { 1 }, TestContext.Token);
        var context = ExampleContext() with { Grounded = false, VideoKey = key };
        var registry = new AgentToolRegistry([new WatchClipTool(storage, new FakeFfmpeg(), media), new InspectNoteTool()]);
        Assert.Equal("watch_clip", Assert.Single(registry.DeclarationsFor(context)).Name);
        var invalid = await ExecuteAsync(registry, context, "watch_clip", """{"start_sec":5,"end_sec":16}""", TestContext.Token);
        Assert.True(invalid.TryGetProperty("error", out _));
        var clipped = await registry.ExecuteAsync(context, new("watch_clip",
            TestContext.Json("""{"start_sec":15,"end_sec":23}""")), TestContext.Token);
        Assert.Equal(20, TestContext.Json(clipped[0].Text!).GetProperty("end_sec").GetDouble());
        Assert.Equal("video/mp4", clipped[1].FileData!.MimeType);
        Assert.Single(fake.Uploads);
    }

    private static byte[] ExampleWav()
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8); writer.Write(836); writer.Write("WAVEfmt "u8); writer.Write(16);
        writer.Write((short)1); writer.Write((short)1); writer.Write(1000); writer.Write(2000);
        writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(800);
        for (var sample = 0; sample < 400; sample++)
            writer.Write(sample < 200 ? (short)1000 : (short)10000);
        return bytes.ToArray();
    }

    private AgentToolContext ExampleContext() => new(TestContext.Session(true), profiles.Get("violin_solo"), "key")
    {
        VerifiedScore = new() { Notes = [new() { NoteId = "target", Measure = 13, BeatInBar = 1, PitchMidi = [66], Provenance = "vlm_corrected" }] },
        Intonation = new()
        {
            EstimatedA4Hz = 442, GlobalOffsetCents = 0,
            Events = [new() { NoteId = "target", Measure = 13, PitchMidi = 66, StartSec = 1, VibratoCenterCents = -18, Method = IntonationMethod.PhaseHarmonic }]
        },
        Alignment = new() { Notes = [new() { NoteId = "target", Measure = 13, PerformedTimeSec = 1, DwellSec = .15, TimingOffsetMs = 21 }] },
        Rhythm = new() { PerBar = [new() { Measure = 13, TempoBpm = 78 }] }
    };

    private static async Task<JsonElement> ExecuteAsync(AgentToolRegistry registry, AgentToolContext context,
        string name, string args, CancellationToken ct) =>
        TestContext.Json(Assert.Single(await registry.ExecuteAsync(context, new(name, TestContext.Json(args)), ct)).Text!);
}
