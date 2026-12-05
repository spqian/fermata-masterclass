using System.Text.Json;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Serialization;
using Fermata.Web.Auth;

namespace Fermata.Web;

internal sealed class WebError(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

internal static class WebHttp
{
    public static TenantContext Tenant(this HttpContext http)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        return http.RequestServices.GetRequiredService<TenantContextResolver>().Resolve(http);
    }

    public static async Task HandleErrorsAsync(HttpContext http, RequestDelegate next, CancellationToken ct)
    {
        try
        {
            if (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method)
                && http.Request.Headers["Sec-Fetch-Site"].ToString() is "cross-site" or "same-site")
                throw new WebError(403, "Cross-site writes are not allowed.");
            await next(http);
        }
        catch (Exception ex) when (!http.Response.HasStarted && Classify(ex) is not null)
        {
            ct.ThrowIfCancellationRequested();
            var (status, message) = Classify(ex)!.Value;
            await Results.Problem(statusCode: status, detail: message).ExecuteAsync(http);
        }
    }

    private static (int, string)? Classify(Exception error) => error switch
    {
        WebError ex => (ex.Status, ex.Message),
        FileNotFoundException => (404, "Not found."),
        HttpRequestException => (502, "An upstream service could not complete the request."),
        ArgumentException or InvalidDataException => (400, "Invalid request."),
        _ => null
    };

    public static IResult Page(IWebHostEnvironment env, string name) =>
        Results.File(Path.Combine(env.WebRootPath, $"{name}.html"), "text/html; charset=utf-8");

    public static async Task<IResult> FileAsync(IObjectStorage storage, string? key, string type, CancellationToken ct)
    {
        if (key is null || !await storage.ExistsAsync(key, ct))
            return Results.NotFound();
        var stream = await storage.OpenReadAsync(key, ct);
        return Results.File(stream, type, enableRangeProcessing: stream.CanSeek);
    }

    public static Task<IResult> JsonFileAsync(IObjectStorage storage, string? key, CancellationToken ct) =>
        FileAsync(storage, key, "application/json", ct);

    public static void StartSse(HttpResponse response)
    {
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "private, no-store";
        response.Headers["X-Accel-Buffering"] = "no";
    }

    public static async Task SendSseAsync<T>(HttpResponse response, string name, T value, CancellationToken ct)
    {
        await response.WriteAsync($"event: {name}\ndata: {JsonSerializer.Serialize(value, FermataJson.Options)}\n\n", ct);
        await response.Body.FlushAsync(ct);
    }

    public static T Found<T>(T? value) where T : class => value ?? throw new WebError(404, "Not found.");

    public static string? Text(this SessionManifest session, string key) =>
        session.Metadata.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public static JsonElement Json<T>(T value) => JsonSerializer.SerializeToElement(value, FermataJson.Options);
}
