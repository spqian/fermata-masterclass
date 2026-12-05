using System.Net;
using System.Text;
using System.Text.Json;
using Fermata.Agent.Gemini;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;
using Fermata.Core.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Fermata.Agent.Tests;

public sealed class GeminiHttpClientTests
{
    private static readonly GeminiRequest Prompt = new()
    {
        Model = "gemini-2.5-flash", SystemInstruction = "Read the recording.",
        Turns = [new("user", [new() { Text = "Please help" }])]
    };

    [Fact]
    public async Task GenerateJsonUsesRestWireFormatAndBillsThoughtTokens()
    {
        var handler = new ScriptedHandler(
            _ => Json("""{"candidates":[{"content":{"parts":[{"text":"ignore","thought":true},{"text":"{\"allowed\":true}"}]}}],"usageMetadata":{"promptTokenCount":1000,"cachedContentTokenCount":200,"candidatesTokenCount":100,"thoughtsTokenCount":20}}"""));
        using var http = new HttpClient(handler);
        var (value, usage) = await Client(http).GenerateJsonAsync<JsonElement>(Prompt, "test-key", TestContext.Token);

        var sent = Assert.Single(handler.Requests);
        Assert.Equal("/v1beta/models/gemini-2.5-flash:generateContent", sent.Path);
        Assert.Equal("test-key", sent.Key);
        Assert.Equal("application/json", sent.Json.GetProperty("generationConfig").GetProperty("responseMimeType").GetString());
        Assert.Equal("Read the recording.", sent.Json.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.True(value.GetProperty("allowed").GetBoolean());
        Assert.Equal(120, usage?.OutputTokens);
        Assert.Equal(.000546m, usage?.EstimatedCostUsd);
    }

    [Fact]
    public async Task TwoToolTurnsPreserveSignaturesAndForceFinalAtTheExactBudget()
    {
        var handler = new ScriptedHandler(
            _ => Call("a", "mushy"), _ => Call("b", "sharp"),
            _ => Json("""{"candidates":[{"content":{"parts":[{"text":"{\"summary\":\"done\"}"}]},"finishReason":"STOP"}]}"""));
        using var http = new HttpClient(handler);
        var calls = new List<string?>();
        var result = await Client(http).GenerateWithToolsAsync(Prompt,
            [new() { Name = "read_score", Description = "Get notation" }], (call, _) =>
            {
                calls.Add(call.Id);
                return Task.FromResult<IReadOnlyList<GeminiPart>>([new() { InlineData = new("image/png", new byte[] { 137, 80 }) }]);
            }, 2, "key", TestContext.Token);
        Assert.Equal(new[] { "a", "b" }, calls);
        Assert.Equal(new int?[] { 1, 2 }, result.ToolCalls.Select(audit => audit.Turn));
        Assert.Equal("{\"summary\":\"done\"}", Assert.Single(result.Response.Parts).Text);
        var request = handler.Requests[2].Json;
        var contents = request.GetProperty("contents");
        Assert.Equal("mushy", contents[1].GetProperty("parts")[0].GetProperty("thoughtSignature").GetString());
        var response = contents[2].GetProperty("parts")[0].GetProperty("functionResponse");
        Assert.Equal("a", response.GetProperty("id").GetString());
        var inline = response.GetProperty("parts")[0].GetProperty("inlineData");
        Assert.Equal("iVA=", inline.GetProperty("data").GetString());
        Assert.Equal(inline.GetProperty("displayName").GetString(),
            response.GetProperty("response").GetProperty("media")[0].GetProperty("$ref").GetString());
        Assert.Equal("NONE", request.GetProperty("toolConfig").GetProperty("functionCallingConfig").GetProperty("mode").GetString());
        var finalSystem = request.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString() ?? "";
        Assert.DoesNotContain("Tool budget", finalSystem, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("internal checks", finalSystem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LessonTeacherReportsMilestonesBeforeEachOperation()
    {
        const string uploaded = """
            {"file":{"name":"files/performance","uri":"https://generativelanguage.googleapis.com/v1beta/files/performance","state":"ACTIVE"}}
            """;
        const string lesson = """{"candidates":[{"content":{"parts":[{"text":"{\"summary\":\"Shape the cadence\",\"lesson\":{},\"comments\":[]}"}]}}]}""";
        var progress = new List<string>();
        var handler = new ScriptedHandler(
            request =>
            {
                Assert.Equal("Uploading performance media…", progress.Last());
                return BeginUpload(request);
            },
            _ => Json(uploaded),
            _ =>
            {
                Assert.Equal("Listening & drafting notes · turn 1", progress.Last());
                return Json("""{"candidates":[{"content":{"parts":[{"functionCall":{"name":"inspect_bar","args":{"measure":13}}}]}}]}""");
            },
            _ =>
            {
                Assert.Equal("Listening & drafting notes · turn 2", progress.Last());
                return Json(lesson);
            },
            request =>
            {
                Assert.Equal("Final audio review…", progress.Last());
                return BeginUpload(request);
            },
            _ => Json(uploaded),
            _ => Json(lesson));
        using var http = new HttpClient(handler);
        var storage = new MemoryStorage();
        var session = TestContext.Session(grounded: true);
        await storage.WriteBytesAsync(StorageKeys.SessionArtifact(session.Session, "artifacts/video_480p.mp4"), new byte[] { 1 }, TestContext.Token);
        await storage.WriteBytesAsync(StorageKeys.SessionArtifact(session.Session, "artifacts/audio_16k.wav"), new byte[] { 2 }, TestContext.Token);
        using var provider = TestContext.Services(storage, Client(http));
        using var scope = provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ITeacherService>()
            .TeachLessonAsync(session, null, "key", TestContext.Token, progress.Add);
        Assert.Equal([
            "Uploading performance media…",
            "Listening & drafting notes · turn 1",
            "Checking rhythm · turn 1",
            "Listening & drafting notes · turn 2",
            "Final audio review…",
            "Finalizing lesson notes…"
        ], progress);
    }

    [Fact]
    public async Task BadRequestIncludesSanitizedAndTruncatedResponseBody()
    {
        var detail = "Invalid function response. Check the media parts. ";
        var handler = new ScriptedHandler(_ => new(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("Invalid function response.\r\nCheck the media parts.\n" + new string('x', 500))
        });
        using var http = new HttpClient(handler);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            Client(http).GenerateJsonAsync<JsonElement>(Prompt, "key", TestContext.Token));

        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Equal("Gemini returned HTTP 400: " + detail + new string('x', 500 - detail.Length), error.Message);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ToolResponseSendsFileDataAsSiblingAndKeepsInlineDataNested(bool includeInline)
    {
        const string fileUri = "https://generativelanguage.googleapis.com/v1beta/files/clip-1";
        var handler = new ScriptedHandler(_ => Call("a", "mushy"),
            _ => Json("""{"candidates":[{"content":{"parts":[{"text":"done"}]}}]}"""));
        using var http = new HttpClient(handler);
        var evidence = new List<GeminiPart>
        {
            new() { Text = """{"startSec":1}""" },
            new() { FileData = new("video/mp4", fileUri) }
        };
        if (includeInline)
            evidence.Add(new() { InlineData = new("image/png", new byte[] { 137, 80 }) });

        await Client(http).GenerateWithToolsAsync(Prompt,
            [new() { Name = "read_score", Description = "Get evidence" }],
            (_, _) => Task.FromResult<IReadOnlyList<GeminiPart>>(evidence), 1, "key", TestContext.Token);

        var parts = handler.Requests[1].Json.GetProperty("contents")[2].GetProperty("parts");
        Assert.Equal(2, parts.GetArrayLength());
        var functionResponse = parts[0].GetProperty("functionResponse");
        var response = functionResponse.GetProperty("response");
        Assert.Equal(1, response.GetProperty("details")[0].GetProperty("startSec").GetInt32());
        var file = parts[1].GetProperty("fileData");
        Assert.Equal("video/mp4", file.GetProperty("mimeType").GetString());
        Assert.Equal(fileUri, file.GetProperty("fileUri").GetString());
        Assert.False(file.TryGetProperty("displayName", out _));

        if (includeInline)
        {
            var inline = Assert.Single(functionResponse.GetProperty("parts").EnumerateArray()).GetProperty("inlineData");
            Assert.Equal("image/png", inline.GetProperty("mimeType").GetString());
            var reference = Assert.Single(response.GetProperty("media").EnumerateArray()).GetProperty("$ref");
            Assert.Equal(inline.GetProperty("displayName").GetString(), reference.GetString());
        }
        else
        {
            Assert.False(functionResponse.TryGetProperty("parts", out _));
            Assert.False(response.TryGetProperty("media", out _));
        }
    }

    [Fact]
    public async Task RetriesUnavailableAndRateLimitedResponsesWithFreshRequests()
    {
        var handler = new ScriptedHandler(
            _ => new(HttpStatusCode.ServiceUnavailable), _ => new(HttpStatusCode.TooManyRequests),
            _ => Json("""{"candidates":[{"content":{"parts":[{"text":"{}"}]}}]}"""));
        using var http = new HttpClient(handler);
        await Client(http).GenerateJsonAsync<JsonElement>(Prompt, "key", TestContext.Token);
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal("key", request.Key));
    }

    [Fact]
    public async Task ReadsMultilineSseAndUsageOnlyEvents()
    {
        var handler = new ScriptedHandler(_ => new(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                : keepalive
                event: message
                data: {"candidates":[
                data: {"content":{"parts":[{"text":"Hello "}]} }]}

                data: {"candidates":[{"content":{"parts":[{"text":"again"}]}}]}

                data: {"usageMetadata":{"promptTokenCount":25,"candidatesTokenCount":2}}

                data: [DONE]
                """, Encoding.UTF8, "text/event-stream")
        });
        using var http = new HttpClient(handler);
        var events = await Client(http).StreamChatAsync(Prompt, "key", TestContext.Token).ToListAsync(TestContext.Token);
        Assert.EndsWith(":streamGenerateContent?alt=sse", Assert.Single(handler.Requests).Path);
        Assert.Equal("Hello again", string.Concat(events.SelectMany(chunk => chunk.Parts).Select(part => part.Text)));
        Assert.Equal(25, events[^1].Usage?.InputTokens);
    }

    [Fact]
    public async Task GroundedChatStreamsToolRoundsWithoutEmittingInvestigationDrafts()
    {
        var handler = new ScriptedHandler(
            _ => Json("""{"candidates":[{"content":{"parts":[{"text":"{\"allowed\":true}"}]}}]}"""),
            _ => Sse(
                """{"candidates":[{"content":{"parts":[{"text":"draft"}]}}]}""",
                """{"candidates":[{"content":{"parts":[{"functionCall":{"name":"inspect_bar","args":{"measure":3}}}]}}]}"""),
            _ => Sse(
                """{"candidates":[{"content":{"parts":[{"text":"Try "}]}}]}""",
                """{"candidates":[{"content":{"parts":[{"text":"the cadence."}]},"finishReason":"STOP"}]}"""));
        using var http = new HttpClient(handler);
        using var provider = TestContext.Services(new(), Client(http));
        using var scope = provider.CreateScope();
        var chat = scope.ServiceProvider.GetRequiredService<IChatService>();
        var events = await chat.SendMessageAsync(TestContext.Session(true), null, "grounded", "How is my phrasing?", "key", TestContext.Token)
            .ToListAsync(TestContext.Token);
        Assert.Equal(["start", "tool_call", "delta", "delta", "done"], events.Select(item => item.Type).ToArray());
        Assert.Equal("Try the cadence.", string.Concat(events.Select(item => item.Text)));
        Assert.Equal("inspect_bar", events[1].ToolCall?.Name);
        Assert.EndsWith(":streamGenerateContent?alt=sse", handler.Requests[2].Path);
    }

    [Fact]
    public async Task InterruptedStreamDoesNotPersistAReply()
    {
        var handler = new ScriptedHandler(
            _ => Json("""{"candidates":[{"content":{"parts":[{"text":"{\"allowed\":true}"}]}}]}"""),
            _ => Sse(
                """{"candidates":[{"content":{"parts":[{"text":"Partial reply"}]}}]}""",
                """{"error":{"code":503,"message":"Interrupted"}}"""));
        using var http = new HttpClient(handler);
        var storage = new MemoryStorage();
        using var provider = TestContext.Services(storage, Client(http));
        using var scope = provider.CreateScope();
        var session = TestContext.Session();
        var events = await scope.ServiceProvider.GetRequiredService<IChatService>()
            .SendMessageAsync(session, null, "failed", "How is my phrasing?", "key", TestContext.Token).ToListAsync(TestContext.Token);
        Assert.Equal(["start", "delta", "error"], events.Select(item => item.Type).ToArray());
        Assert.Null(await new ChatStore(storage).LoadAsync(session.Session, "failed", TestContext.Token));
    }

    [Fact]
    public async Task UploadResumesAndPollsUntilActive()
    {
        var handler = new ScriptedHandler(
            request => BeginUpload(request),
            request =>
            {
                Assert.Equal("upload, finalize", Assert.Single(request.Headers.GetValues("X-Goog-Upload-Command")));
                Assert.Equal(3L, request.Content?.Headers.ContentLength);
                return Json("""{"file":{"name":"files/clip-1","state":"PROCESSING"}}""");
            },
            request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/v1beta/files/clip-1", request.RequestUri?.AbsolutePath);
                return Json("""{"name":"files/clip-1","uri":"https://generativelanguage.googleapis.com/v1beta/files/clip-1","state":"ACTIVE"}""");
            });
        using var http = new HttpClient(handler);
        var path = Path.Combine(AppContext.BaseDirectory, $"{Guid.NewGuid():N}.mp4");
        try
        {
            await File.WriteAllBytesAsync(path, [1, 2, 3], TestContext.Token);
            Assert.Equal("video/mp4", (await Client(http).UploadFileAsync(path, "video/mp4", "key", TestContext.Token)).MimeType);
        }
        finally { File.Delete(path); }
    }

    private static HttpResponseMessage BeginUpload(HttpRequestMessage request)
    {
        Assert.Equal("/upload/v1beta/files", request.RequestUri?.AbsolutePath);
        Assert.Equal("resumable", Assert.Single(request.Headers.GetValues("X-Goog-Upload-Protocol")));
        var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Headers.Add("X-Goog-Upload-URL", "https://generativelanguage.googleapis.com/upload/session/1");
        return response;
    }

    private static GeminiHttpClient Client(HttpClient http) => new(http, Options.Create(new GeminiOptions
    {
        InitialRetryDelay = TimeSpan.Zero, MaxRetryDelay = TimeSpan.Zero, FilePollDelay = TimeSpan.Zero
    }), new GeminiCostEstimator());

    private static HttpResponseMessage Call(string id, string signature) => Json(JsonSerializer.Serialize(new
    {
        candidates = new[] { new { content = new { parts = new[] {
            new { thoughtSignature = signature, functionCall = new { name = "read_score", id, args = new { measure = 13 } } }
        } } } }
    }));

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Sse(params string[] data) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(string.Concat(data.Select(line => $"data: {line}\n\n")), Encoding.UTF8, "text/event-stream")
    };

    private sealed class ScriptedHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] replies) : HttpMessageHandler
    {
        internal List<(string Path, string Key, JsonElement Json)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var index = Requests.Count;
            var json = request.Content?.Headers.ContentType?.MediaType == "application/json"
                ? JsonSerializer.Deserialize<JsonElement>(await request.Content.ReadAsStringAsync(ct)) : default;
            Requests.Add((request.RequestUri!.PathAndQuery, Assert.Single(request.Headers.GetValues("x-goog-api-key")), json));
            return replies[index](request);
        }
    }
}
