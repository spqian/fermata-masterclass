using System.Net;
using System.Net.Http.Headers;
using static Fermata.Web.Tests.FermataFactory;

namespace Fermata.Web.Tests;

public sealed class TakeUploadAndPipelineTests
{
    [Theory]
    [InlineData(false, "completed")]
    [InlineData(true, "skipped")]
    public async Task UploadPublishesProgressAndPersistsOnlyApplicableArtifacts(bool quick, string expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var app = new FermataFactory();
        using var client = await app.SignInAsync("musician", ct);
        await SetKeyAsync(client, "test-key", ct);
        var take = await UploadAsync(client, quick, ct);
        var live = await EventsAsync(client, take, ct);
        Assert.Contains($"\"stage\":\"audio_truth\",\"status\":\"{expected}\"", live);
        Assert.Contains($"\"stage\":\"intonation\",\"status\":\"{expected}\"", live);
        var playerFeed = take with { Events = $"{take.Lesson}/events" };
        var replay = await EventsAsync(client, playerFeed, ct);
        Assert.Contains($"\"stage\":\"audio_truth\",\"status\":\"{expected}\"", replay);
        var manifest = (await GetJsonAsync(client, $"{take.Lesson}/manifest", ct)).GetProperty("session");
        Assert.Equal("ready", manifest.GetProperty("state").GetString());
        Assert.Equal(!quick, manifest.GetProperty("has_score").GetBoolean());
        Assert.Equal(expected, manifest.GetProperty("metadata").GetProperty("score_map_state").GetString());
        Assert.Equal("c1", (await GetJsonAsync(client, $"{take.Lesson}/comments", ct)).GetProperty("comments")[0].GetProperty("id").GetString());
        Assert.Equal(quick ? 0 : 1, app.Audio.Calls);
        await CheckArtifactsAsync(client, take, quick, ct);
        await CheckRangeAsync(client, take, ct);
        using var another = await app.SignInAsync("neighbor", ct);
        using var denied = await another.GetAsync(playerFeed.Events, ct);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
    }

    [Fact]
    public async Task QuickTakeCanReusePieceWithoutInheritingItsScore()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var app = new FermataFactory();
        using var client = await app.SignInAsync("musician", ct);
        await SetKeyAsync(client, "test-key", ct);
        var grounded = await UploadAsync(client, false, ct);
        await EventsAsync(client, grounded, ct);
        var quick = await UploadAsync(client, true, ct, grounded.Piece);
        await EventsAsync(client, quick, ct);
        Assert.Equal(grounded.Piece, quick.Piece);
        Assert.Equal(1, app.Audio.Calls);
        var lessons = await GetJsonAsync(client, $"/masterclasses/{quick.Piece}/lessons", ct);
        Assert.Equal(2, lessons.GetArrayLength());
        await CheckArtifactsAsync(client, quick, true, ct);
    }

    [Fact]
    public async Task BarRangeIsStoredAndUsedForUploadAndReruns()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var app = new FermataFactory();
        using var client = await app.SignInAsync("musician", ct);
        await SetKeyAsync(client, "test-key", ct);
        var take = await UploadAsync(client, false, ct, firstMeasure: "2", lastMeasure: "2");
        await CheckAlignmentAsync(2, 2, [2]);

        using var invalid = await client.PostAsync($"{take.Lesson}/rerun?first_measure=3", null, ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var malformed = await client.PostAsync($"{take.Lesson}/rerun?last_measure=0", null, ct);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);

        using var rerun = await client.PostAsync($"{take.Lesson}/rerun?first_measure=&last_measure=1", null, ct);
        Assert.Equal(HttpStatusCode.Accepted, rerun.StatusCode);
        await CheckAlignmentAsync(null, 1, [1]);

        using var cleared = await client.PostAsync($"{take.Lesson}/rerun?last_measure=", null, ct);
        Assert.Equal(HttpStatusCode.Accepted, cleared.StatusCode);
        await CheckAlignmentAsync(null, null, [1, 2]);

        async Task CheckAlignmentAsync(int? first, int? last, int[] measures)
        {
            await EventsAsync(client, take, ct);
            var manifest = await GetJsonAsync(client, $"{take.Lesson}/manifest", ct);
            var metadata = manifest.GetProperty("session").GetProperty("metadata");
            Assert.Equal(first, metadata.TryGetProperty("first_measure", out var from) ? from.GetInt32() : (int?)null);
            Assert.Equal(last, metadata.TryGetProperty("last_measure", out var to) ? to.GetInt32() : (int?)null);
            var map = await GetJsonAsync(client, $"{take.Lesson}/score-map", ct);
            Assert.Equal(measures, map.GetProperty("played_measures").EnumerateArray().Select(m => m.GetInt32()));
        }
    }

    private static async Task CheckArtifactsAsync(HttpClient client, Take take, bool quick, CancellationToken ct)
    {
        if (quick)
        {
            foreach (var route in new[] { "score-map", "intonation", "score-page/1" })
            {
                using var response = await client.GetAsync($"{take.Lesson}/{route}", ct);
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }
            return;
        }
        var map = await GetJsonAsync(client, $"{take.Lesson}/score-map", ct);
        Assert.Equal([1, 2], map.GetProperty("played_measures").EnumerateArray().Select(m => m.GetInt32()));
        var bar = map.GetProperty("bars")[1];
        Assert.Equal(.4, bar.GetProperty("bbox").GetProperty("x").GetDouble());
        Assert.Equal(2.25, bar.GetProperty("start_sec").GetDouble());
        Assert.Equal(2.75, bar.GetProperty("end_sec").GetDouble());
        var tuning = await GetJsonAsync(client, $"{take.Lesson}/intonation", ct);
        Assert.InRange(tuning.GetProperty("estimated_a4_hz").GetDouble(), 400, 480);
        using var page = await client.GetAsync($"{take.Lesson}/score-page/1", ct);
        Assert.Equal("image/png", page.Content.Headers.ContentType?.MediaType);
    }

    private static async Task CheckRangeAsync(HttpClient client, Take take, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{take.Lesson}/video");
        request.Headers.Range = new RangeHeaderValue(0, 3);
        using var response = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal("FAKE", await response.Content.ReadAsStringAsync(ct));
    }
}
