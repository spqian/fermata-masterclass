using System.Net;
using System.Text.Json;
using Fermata.Core.Models;
using Fermata.Core.Stores;
using Microsoft.Extensions.DependencyInjection;
using static Fermata.Web.Tests.FermataFactory;

namespace Fermata.Web.Tests;

public sealed class LibraryEndpointsTests
{
    private const string Library = "/api/lessons";

    [Fact]
    public async Task LibraryFiltersTenantLessonsAndKeepsUnfilteredCounts()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var app = new FermataFactory();
        using var anonymous = app.CreateClient();
        using var denied = await anonymous.GetAsync(Library, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var client = await app.SignInAsync("musician", ct);
        var store = app.Services.GetRequiredService<SessionStore>();
        var older = new SessionManifest
        {
            Session = new("musician", "musician", "older"), State = JobState.Ready, Repertoire = "Prelude",
            Movement = "Largo", InstrumentProfile = "violin", Notes = "Watch phrasing",
            MasterclassId = "piece-one", HasScore = true, CreatedAt = DateTimeOffset.UtcNow.AddDays(-1)
        };
        var newer = older with
        {
            Session = new("musician", "musician", "newer"), State = JobState.Failed,
            Repertoire = "Sonata", Movement = null, Instrument = "Cello", Notes = null, HasScore = false,
            CreatedAt = older.CreatedAt.AddHours(1),
            Errors = [new() { Stage = "ready", Message = "Could not find audio." }]
        };
        await store.SaveAsync(newer, ct);
        await store.SaveAsync(older, ct);
        await store.SaveAsync(newer with { Session = new("musician", "musician", "drill"), Kind = SessionKind.Drill }, ct);
        await store.SaveAsync(newer with { Session = new("neighbor", "neighbor", "private-lesson") }, ct);

        var listing = await GetJsonAsync(client, Library, ct);
        Assert.Equal(2, listing.GetProperty("total_count").GetInt32());
        Assert.Equal(0, listing.GetProperty("active_count").GetInt32());
        Assert.Equal(["newer", "older"], Items(listing).Select(Id));
        var ready = Items(listing)[1];
        Assert.Equal("piece-one", ready.GetProperty("masterclass_id").GetString());
        Assert.True(ready.GetProperty("has_score").GetBoolean());
        Assert.Equal("private", ready.GetProperty("visibility").GetString());
        Assert.Equal(JsonValueKind.Null, ready.GetProperty("share_url").ValueKind);
        Assert.Equal("/lessons/older/player", ready.GetProperty("player_url").GetString());
        Assert.Equal("/api/sessions/older/events", ready.GetProperty("events_url").GetString());

        foreach (var term in new[] { "preLUDE", "larGo", "ViOlIn", "pHRASING" })
            Assert.Equal("older", Id(Assert.Single(Items(await GetJsonAsync(client, $"{Library}?q={term}", ct)))));
        var filtered = await GetJsonAsync(client, $"{Library}?state=failed&instrument=cello&q=Son", ct);
        Assert.Equal(2, filtered.GetProperty("total_count").GetInt32());
        var failed = Assert.Single(Items(filtered));
        Assert.Equal("newer", Id(failed));
        Assert.Equal("Could not find audio.", failed.GetProperty("error_message").GetString());
        Assert.Empty(Items(await GetJsonAsync(client, $"{Library}?state=ready&instrument=cello", ct)));
    }

    [Fact]
    public async Task LibraryTracksBackgroundProgressAndRecognizesInterruptedLessons()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var app = new FermataFactory();
        using var client = await app.SignInAsync("musician", ct);
        await SetKeyAsync(client, "test-key", ct);
        await app.Services.GetRequiredService<SessionStore>().SaveAsync(new()
        {
            Session = new("musician", "musician", "interrupted"),
            Repertoire = "Interrupted",
            State = JobState.Aligning
        }, ct);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Audio.BeforeAlignment = token =>
        {
            started.TrySetResult();
            return release.Task.WaitAsync(token);
        };

        var active = await UploadAsync(client, quick: false, ct);
        Take queued;
        try
        {
            await started.Task.WaitAsync(ct);
            queued = await UploadAsync(client, quick: true, ct);
            var listing = await GetJsonAsync(client, $"{Library}?state=processing", ct);
            Assert.Equal(3, listing.GetProperty("total_count").GetInt32());
            Assert.Equal(2, listing.GetProperty("active_count").GetInt32());
            var pending = Items(listing).Single(item => Id(item) == queued.Id);
            Assert.True(pending.GetProperty("is_live").GetBoolean());
            Assert.Equal(0, pending.GetProperty("progress_percent").GetInt32());
            Assert.Equal(JsonValueKind.Null, pending.GetProperty("current_stage").ValueKind);
            var processing = Items(listing).Single(item => Id(item) == active.Id);
            Assert.True(processing.GetProperty("is_live").GetBoolean());
            Assert.Equal(17, processing.GetProperty("progress_percent").GetInt32());
            Assert.Equal("audio_truth", processing.GetProperty("current_stage").GetString());
            Assert.Equal("Match performance to score", processing.GetProperty("current_stage_label").GetString());

            var failed = await GetJsonAsync(client, $"{Library}?state=failed", ct);
            Assert.Equal(2, failed.GetProperty("active_count").GetInt32());
            var interrupted = Assert.Single(Items(failed));
            Assert.Equal("interrupted", Id(interrupted));
            Assert.False(interrupted.GetProperty("is_live").GetBoolean());
            Assert.Equal("Processing was interrupted. Open to rerun.", interrupted.GetProperty("error_message").GetString());
        }
        finally { release.TrySetResult(); }

        await EventsAsync(client, active, ct);
        await EventsAsync(client, queued, ct);
        var ready = Items(await GetJsonAsync(client, $"{Library}?state=ready", ct));
        Assert.Equal(2, ready.Length);
        Assert.All(ready, lesson => Assert.Equal(100, lesson.GetProperty("progress_percent").GetInt32()));
    }

    [Theory]
    [InlineData("/", "Lesson Library")]
    [InlineData("/new", "Create a lesson")]
    public async Task LessonPagesServeHtml(string path, string heading)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var app = new FermataFactory();
        using var client = app.CreateClient();
        using var response = await client.GetAsync(path, ct);
        response.EnsureSuccessStatusCode();
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains($"<h1>{heading}</h1>", await response.Content.ReadAsStringAsync(ct));
    }

    private static JsonElement[] Items(JsonElement listing) => listing.GetProperty("items").EnumerateArray().ToArray();
    private static string Id(JsonElement item) => item.GetProperty("session_id").GetString()!;
}
