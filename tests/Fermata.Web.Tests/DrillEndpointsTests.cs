using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static Fermata.Web.Tests.FermataFactory;

namespace Fermata.Web.Tests;

public sealed class DrillEndpointsTests
{
    [Fact]
    public async Task PracticeClipProducesFeedbackAndAppearsInParentChat()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var app = new FermataFactory();
        using var client = await app.SignInAsync("musician", ct);
        await SetKeyAsync(client, "test-key", ct);
        var take = await UploadAsync(client, true, ct);
        await EventsAsync(client, take, ct);
        using var upload = new MultipartFormDataContent { { new ByteArrayContent("FAKE AUDIO"u8.ToArray()), "file", "drill.wav" } };
        using var response = await client.PostAsync($"{take.Lesson}/comments/c1/practice-clip", upload, ct);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        var drill = result.GetProperty("drill_session_id").GetString()!;
        await EventsAsync(client, new(take.Piece, drill, result.GetProperty("events_url").GetString()!), ct);
        var details = await GetJsonAsync(client, $"/drills/{drill}", ct);
        Assert.Equal("Shape the release.", details.GetProperty("feedback").GetString());
        var threads = await GetJsonAsync(client, $"{take.Lesson}/chat", ct);
        var thread = Assert.Single(threads.EnumerateArray());
        var reply = Assert.Single(thread.GetProperty("messages").EnumerateArray());
        Assert.Equal("Shape the release.", reply.GetProperty("content").GetString());
        using var audio = await client.GetAsync($"/drills/{drill}/audio", ct);
        Assert.Equal("audio/wav", audio.Content.Headers.ContentType?.MediaType);
        using var delete = await client.DeleteAsync($"/drills/{drill}", ct);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
    }
}
