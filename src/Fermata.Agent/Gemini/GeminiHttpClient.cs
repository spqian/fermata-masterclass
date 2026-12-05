using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Fermata.Agent.Prompts;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Serialization;
using Microsoft.Extensions.Options;

namespace Fermata.Agent.Gemini;

public sealed partial class GeminiHttpClient(HttpClient http, IOptions<GeminiOptions> options, GeminiCostEstimator cost)
    : IGeminiClient
{
    private GeminiOptions Settings => options.Value;

    public async Task<(T Value, LlmUsageRecord? Usage)> GenerateJsonAsync<T>(
        GeminiRequest request, string apiKey, CancellationToken ct)
    {
        var response = await GenerateAsync(request, [], apiKey, json: true, forceFinal: false, ct);
        var value = JsonBlockExtractor.Extract(ResponseText(response)).Deserialize<T>(FermataJson.Options)
            ?? throw new JsonException("Gemini returned null instead of the requested JSON.");
        return (value, response.Usage);
    }

    public IAsyncEnumerable<GeminiResponse> StreamChatAsync(GeminiRequest request, string apiKey, CancellationToken ct) =>
        StreamAsync(request, [], apiKey, forceFinal: false, ct);

    private async IAsyncEnumerable<GeminiResponse> StreamAsync(GeminiRequest request,
        IReadOnlyList<GeminiToolDeclaration> tools, string apiKey, bool forceFinal, [EnumeratorCancellation] CancellationToken ct)
    {
        var uri = ModelUri(request.Model, "streamGenerateContent?alt=sse");
        using var response = await SendAsync(() => Request(HttpMethod.Post, uri, apiKey,
            GeminiWire.Body(request, tools, json: false, forceFinal)), ct);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        await foreach (var data in ReadEventsAsync(reader, ct))
        {
            if (data == "[DONE]")
                yield break;
            using var json = JsonDocument.Parse(data);
            if (GeminiWire.Get(json.RootElement, "error").ValueKind == JsonValueKind.Object)
                throw new HttpRequestException("Gemini interrupted the response stream.");
            yield return GeminiWire.Read(json.RootElement, request.Model, cost);
        }
    }

    private static async IAsyncEnumerable<string> ReadEventsAsync(StreamReader reader,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var data = new StringBuilder();
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.StartsWith("data:", StringComparison.Ordinal))
                data.Append(line.AsSpan(line.StartsWith("data: ", StringComparison.Ordinal) ? 6 : 5)).AppendLine();
            if (line.Length != 0 || data.Length == 0)
                continue;
            yield return data.ToString().Trim();
            data.Clear();
        }
        if (data.Length > 0)
            yield return data.ToString().Trim();
    }

    private async Task<GeminiResponse> GenerateAsync(GeminiRequest request, IReadOnlyList<GeminiToolDeclaration> tools,
        string apiKey, bool json, bool forceFinal, CancellationToken ct)
    {
        var uri = ModelUri(request.Model, "generateContent");
        using var response = await SendAsync(() => Request(HttpMethod.Post, uri, apiKey,
            GeminiWire.Body(request, tools, json, forceFinal)), ct);
        return GeminiWire.Read(await ReadJsonAsync(response, ct), request.Model, cost);
    }

    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> create, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = create();
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.IsSuccessStatusCode)
                return response;
            using (response)
            {
                if (attempt >= Settings.MaxRetries || response.StatusCode is not
                    (HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable))
                {
                    var body = (await response.Content.ReadAsStringAsync(ct)).ReplaceLineEndings(" ").Trim();
                    var snippet = body[..Math.Min(body.Length, 500)];
                    var message = $"Gemini returned HTTP {(int)response.StatusCode}";
                    throw new HttpRequestException(message + (snippet.Length == 0 ? "." : $": {snippet}"),
                        null, response.StatusCode);
                }
                await Task.Delay(RetryDelay(response, attempt), ct);
            }
        }
    }

    private TimeSpan RetryDelay(HttpResponseMessage response, int attempt)
    {
        var retry = response.Headers.RetryAfter;
        var requested = retry?.Delta ?? retry?.Date - DateTimeOffset.UtcNow;
        var exponential = Settings.InitialRetryDelay.TotalMilliseconds * Math.Pow(2, Math.Min(attempt, 30));
        return TimeSpan.FromMilliseconds(Math.Clamp(requested?.TotalMilliseconds ?? exponential,
            0, Settings.MaxRetryDelay.TotalMilliseconds));
    }

    private Uri ModelUri(string model, string action) =>
        new(Settings.BaseAddress, $"v1beta/models/{Uri.EscapeDataString(model)}:{action}");

    private static HttpRequestMessage Request(HttpMethod method, Uri uri, string apiKey, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, uri) { Content = content };
        request.Headers.Add("x-goog-api-key", apiKey);
        return request;
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);

    internal static string ResponseText(GeminiResponse response) =>
        string.Concat(response.Parts.Where(part => part.Thought != true).Select(part => part.Text));
}
