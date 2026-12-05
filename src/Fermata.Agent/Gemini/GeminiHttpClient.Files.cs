using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Fermata.Core.Models;

namespace Fermata.Agent.Gemini;

public sealed partial class GeminiHttpClient
{
    public async Task<GeminiUploadedFile> UploadFileAsync(string path, string mimeType, string apiKey, CancellationToken ct)
    {
        var length = new FileInfo(path).Length;
        var upload = await StartUploadAsync(path, mimeType, length, apiKey, ct);
        using var response = await SendAsync(() => UploadRequest(upload, path, length, apiKey), ct);
        var file = GeminiWire.Get(await ReadJsonAsync(response, ct), "file");
        return await WaitForFileAsync(file, mimeType, apiKey, ct);
    }

    private async Task<Uri> StartUploadAsync(string path, string mimeType, long length, string apiKey, CancellationToken ct)
    {
        using var response = await SendAsync(() =>
        {
            var request = Request(HttpMethod.Post, new Uri(Settings.BaseAddress, "upload/v1beta/files"), apiKey,
                JsonContent.Create(new { file = new { displayName = Path.GetFileName(path) } }));
            request.Headers.Add("X-Goog-Upload-Protocol", "resumable");
            request.Headers.Add("X-Goog-Upload-Command", "start");
            request.Headers.Add("X-Goog-Upload-Header-Content-Length", length.ToString(System.Globalization.CultureInfo.InvariantCulture));
            request.Headers.Add("X-Goog-Upload-Header-Content-Type", mimeType);
            return request;
        }, ct);
        var url = response.Headers.TryGetValues("X-Goog-Upload-URL", out var values) ? values.FirstOrDefault() : null;
        return Uri.TryCreate(Settings.BaseAddress, url, out var uri) && url is not null &&
            uri.GetLeftPart(UriPartial.Authority) == Settings.BaseAddress.GetLeftPart(UriPartial.Authority)
            ? uri : throw new InvalidDataException("Gemini did not return a valid same-origin upload URL.");
    }

    private static HttpRequestMessage UploadRequest(Uri upload, string path, long length, string apiKey)
    {
        var content = new StreamContent(File.OpenRead(path));
        content.Headers.ContentLength = length;
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var request = Request(HttpMethod.Post, upload, apiKey, content);
        request.Headers.Add("X-Goog-Upload-Offset", "0");
        request.Headers.Add("X-Goog-Upload-Command", "upload, finalize");
        return request;
    }

    private async Task<GeminiUploadedFile> WaitForFileAsync(JsonElement file, string mime, string apiKey, CancellationToken ct)
    {
        var name = GeminiWire.Text(file, "name") ?? throw new InvalidDataException("Gemini upload returned no file name.");
        var id = name.StartsWith("files/", StringComparison.Ordinal) ? name[6..] : "";
        if (id.Length == 0 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new InvalidDataException("Gemini returned an invalid file name.");
        var uri = new Uri(Settings.BaseAddress, $"v1beta/files/{id}");
        for (var poll = 0; GeminiWire.Text(file, "state") == "PROCESSING" && poll < Settings.MaxFilePolls; poll++)
        {
            await Task.Delay(Settings.FilePollDelay, ct);
            using var response = await SendAsync(() => Request(HttpMethod.Get, uri, apiKey), ct);
            file = await ReadJsonAsync(response, ct);
        }
        if (GeminiWire.Text(file, "state") != "ACTIVE")
            throw new InvalidDataException("Gemini uploaded file did not become active.");
        return new(name, GeminiWire.Text(file, "uri") ?? throw new InvalidDataException("Gemini file has no URI."),
            GeminiWire.Text(file, "mimeType") ?? mime);
    }
}
