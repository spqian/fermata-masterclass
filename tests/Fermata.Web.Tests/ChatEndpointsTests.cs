using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using static Fermata.Web.Tests.FermataFactory;

namespace Fermata.Web.Tests;

public sealed class ChatEndpointsTests
{
    [Fact]
    public async Task StreamedReplyPersistsAcrossRequestsAndCanBeDeleted()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var app = new FermataFactory(enableTools: false);
        using var client = await app.SignInAsync("musician", ct);
        using var profile = await client.PatchAsJsonAsync("/api/me/profile",
            new { gemini_api_key = "test-key", preferred_model = "gemini-2.5-flash" }, ct);
        profile.EnsureSuccessStatusCode();
        var take = await UploadAsync(client, true, ct);
        await EventsAsync(client, take, ct);
        Assert.Equal("gemini-2.5-flash", app.Gemini.LessonModel);
        var chat = $"{take.Lesson}/chat";
        await AssertStreamedAsync(client, chat, ct);
        var conversation = await GetJsonAsync(client, $"{chat}/test-thread", ct);
        Assert.Equal("How should I practice the release?", conversation.GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.Equal("Practice slowly.", conversation.GetProperty("messages")[1].GetProperty("content").GetString());
        using var followUp = await client.PostAsJsonAsync(chat, new { message = "How slowly?", conversation_id = "test-thread" }, ct);
        followUp.EnsureSuccessStatusCode();
        Assert.Equal("Practice slowly.", (await followUp.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("reply").GetString());
        var list = await GetJsonAsync(client, chat, ct);
        Assert.Equal(1, list.GetArrayLength());
        Assert.Equal(4, list[0].GetProperty("messages").GetArrayLength());
        using var deleted = await client.DeleteAsync($"{chat}/test-thread", ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var removed = await client.GetAsync($"{chat}/test-thread", ct);
        Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
    }

    private static async Task AssertStreamedAsync(HttpClient client, string chat, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, chat)
        {
            Content = JsonContent.Create(new { message = "How should I practice the release?", conversation_id = "test-thread" })
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        var events = await response.Content.ReadAsStringAsync(ct);
        Assert.Contains("event: start", events);
        Assert.Contains("event: delta", events);
        Assert.Contains("\"text\":\"Practice \"", events);
        Assert.Contains("\"text\":\"slowly.\"", events);
        Assert.Contains("event: done", events);
        Assert.DoesNotContain("event: error", events);
    }
}
