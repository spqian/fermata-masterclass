using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Fermata.Agent.Gemini;
using Fermata.Agent.Tools;
using Fermata.Core.Abstractions;
using Fermata.Core.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fermata.Web.Tests;

internal sealed class FermataFactory(bool enableTools = true) : WebApplicationFactory<Program>
{
    private readonly string root = Path.GetFullPath($".fermata-web-tests-{Guid.NewGuid():N}");
    public TestGemini Gemini { get; } = new();
    public TestAudioTruth Audio { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IObjectStorage>();
            services.AddSingleton<IObjectStorage>(new LocalObjectStorage(root));
            services.RemoveAll<IGeminiClient>();
            services.AddSingleton<IGeminiClient>(Gemini);
            services.AddSingleton<IFfmpegRunner, TestFfmpeg>();
            services.AddScoped<IScorePrepService, TestScorePrep>();
            services.AddSingleton<IAudioTruthService>(Audio);
            services.Configure<GeminiOptions>(options => options.WorkingDirectory = Path.Combine(root, "agent-media"));
            if (!enableTools)
                services.RemoveAll<IAgentTool>();
        });
    }

    public async Task<HttpClient> SignInAsync(string id, CancellationToken ct)
    {
        var client = CreateClient(new() { AllowAutoRedirect = false });
        using var response = await client.GetAsync($"/auth/dev-login?user_id={id}", ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), value =>
            value.StartsWith("fermata_session=", StringComparison.Ordinal) && value.Contains("httponly", StringComparison.OrdinalIgnoreCase));
        return client;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        TryDeleteRoot();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            TryDeleteRoot();
    }

    private void TryDeleteRoot()
    {
        for (var attempt = 0; attempt < 5 && Directory.Exists(root); attempt++)
        {
            try { Directory.Delete(root, recursive: true); return; }
            catch (IOException) { Thread.Sleep(40); }
        }
    }

    public static async Task<JsonElement> GetJsonAsync(HttpClient client, string path, CancellationToken ct) =>
        await client.GetFromJsonAsync<JsonElement>(path, ct);

    public static async Task SetKeyAsync(HttpClient client, string key, CancellationToken ct)
    {
        using var response = await client.PatchAsJsonAsync("/api/me/profile", new { gemini_api_key = key }, ct);
        response.EnsureSuccessStatusCode();
    }

    public static async Task<Take> UploadAsync(HttpClient client, bool quick, CancellationToken ct, string? piece = null,
        string? firstMeasure = null, string? lastMeasure = null)
    {
        using var data = new MultipartFormDataContent();
        data.Add(new ByteArrayContent("FAKE VIDEO"u8.ToArray()), "video", "clip.mp4");
        data.Add(new StringContent(quick ? "true" : "false"), "quick_take");
        data.Add(new StringContent(piece ?? "Prelude"), piece is null ? "piece_name" : "masterclass_id");
        data.Add(new StringContent("violin_solo"), "instrument_profile");
        if (firstMeasure is not null) data.Add(new StringContent(firstMeasure), "first_measure");
        if (lastMeasure is not null) data.Add(new StringContent(lastMeasure), "last_measure");
        if (!quick && piece is null)
            data.Add(new ByteArrayContent("%PDF-fake"u8.ToArray()), "score_pdf", "score.pdf");
        using var response = await client.PostAsync("/api/takes", data, ct);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        return new(result.GetProperty("masterclass_id").GetString()!, result.GetProperty("session_id").GetString()!,
            result.GetProperty("events_url").GetString()!);
    }

    public static async Task<string> EventsAsync(HttpClient client, Take take, CancellationToken ct)
    {
        using var response = await client.GetAsync(take.Events, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        var events = await response.Content.ReadAsStringAsync(ct);
        Assert.Contains("\"stage\":\"ready\",\"status\":\"completed\"", events);
        return events;
    }

    internal sealed record Take(string Piece, string Id, string Events)
    {
        public string Lesson => $"/lessons/{Id}";
    }
}
