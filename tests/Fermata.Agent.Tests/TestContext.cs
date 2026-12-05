using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Fermata.Agent.Gemini;
using Fermata.Agent.Services.Guardrails;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Serialization;
using Fermata.Core.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Fermata.Agent.Tests;

internal static class TestContext
{
    internal static CancellationToken Token => CancellationToken.None;

    internal static SessionManifest Session(bool grounded = false) => new()
    {
        Session = new("tenant", "user", "current"),
        HasScore = grounded, InstrumentProfile = "violin_solo", MasterclassId = "piece"
    };

    internal static ServiceProvider Services(MemoryStorage storage, IGeminiClient gemini,
        Action<ChatGuardrailOptions>? guard = null, Action<GeminiOptions>? geminiOptions = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IObjectStorage>(storage);
        services.AddSingleton<IScoreCropper, FakeCropper>();
        services.AddSingleton<IFfmpegRunner, FakeFfmpeg>();
        services.AddFermataAgent();
        services.AddSingleton<IGeminiClient>(gemini);
        services.Configure<GeminiOptions>(options =>
        {
            options.WorkingDirectory = Path.Combine(AppContext.BaseDirectory, "media-work");
            geminiOptions?.Invoke(options);
        });
        if (guard is not null)
            services.Configure(guard);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    internal static JsonElement Json(string value) => JsonSerializer.Deserialize<JsonElement>(value);
}

internal sealed class MemoryStorage : ObjectStorage
{
    private readonly ConcurrentDictionary<string, byte[]> data = new(StringComparer.Ordinal);

    public override Task<Stream> OpenReadAsync(string key, CancellationToken ct = default) =>
        data.TryGetValue(key, out var bytes) ? Task.FromResult<Stream>(new MemoryStream(bytes, writable: false))
            : Task.FromException<Stream>(new FileNotFoundException("No such object.", key));

    public override async Task WriteStreamAsync(string key, Stream source, CancellationToken ct = default)
    {
        using var output = new MemoryStream();
        await source.CopyToAsync(output, ct);
        data[key] = output.ToArray();
    }

    public override Task<bool> ExistsAsync(string key, CancellationToken ct = default) => Task.FromResult(data.ContainsKey(key));

    public override Task<IReadOnlyList<string>> ListKeysAsync(string prefix = "", CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>(data.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToArray());

    public override Task DeleteAsync(string key, CancellationToken ct = default)
    {
        data.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}

internal sealed class FakeGemini : IGeminiClient
{
    internal List<GeminiRequest> JsonRequests { get; } = [];
    internal List<GeminiRequest> Streams { get; } = [];
    internal List<string> Uploads { get; } = [];
    internal string JsonReply { get; set; } = """{"allowed":true}""";
    internal string[] StreamReply { get; set; } = ["Try a slower ", "repetition."];
    internal Func<GeminiRequest, IReadOnlyList<GeminiToolDeclaration>, GeminiToolHandler, int,
        CancellationToken, Task<GeminiToolLoopResult>>? ToolLoop { get; set; }

    public async Task<GeminiUploadedFile> UploadFileAsync(string path, string mimeType, string apiKey, CancellationToken ct)
    {
        Assert.NotEmpty(await File.ReadAllBytesAsync(path, ct));
        Uploads.Add(mimeType);
        return new($"files/{Uploads.Count}", $"https://example.test/files/{Uploads.Count}", mimeType);
    }

    public Task<(T Value, LlmUsageRecord? Usage)> GenerateJsonAsync<T>(GeminiRequest request, string apiKey, CancellationToken ct)
    {
        JsonRequests.Add(request);
        return Task.FromResult((JsonSerializer.Deserialize<T>(JsonReply, FermataJson.Options)!, (LlmUsageRecord?)null));
    }

    public Task<GeminiToolLoopResult> GenerateWithToolsAsync(GeminiRequest request, IReadOnlyList<GeminiToolDeclaration> tools,
        GeminiToolHandler handleToolAsync, int maxToolCalls, string apiKey, CancellationToken ct,
        Action<int, IReadOnlyList<string>>? onProgress = null) =>
        (ToolLoop ?? throw new InvalidOperationException("Unexpected tool loop."))(request, tools, handleToolAsync, maxToolCalls, ct);

    public async IAsyncEnumerable<GeminiResponse> StreamChatAsync(GeminiRequest request, string apiKey,
        [EnumeratorCancellation] CancellationToken ct)
    {
        Streams.Add(request);
        foreach (var text in StreamReply)
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            yield return new() { Parts = [new() { Text = text }] };
        }
    }
}

internal sealed class FakeCropper : IScoreCropper
{
    internal (int? Measure, int? Page, int? System)? LastCrop { get; private set; }
    internal static byte[] Png => [137, 80, 78, 71];

    public Task<byte[]> CropMeasureOrSystemAsync(MasterclassManifest mc, ScorePrepResult prep,
        int? measure, int? page, int? systemIndex, CancellationToken ct)
    {
        LastCrop = (measure, page, systemIndex);
        return Task.FromResult(Png);
    }
}

internal sealed class FakeFfmpeg : IFfmpegRunner
{
    public Task ExtractAudioAsync(string sourcePath, string wavPath, int sampleRate, CancellationToken ct) =>
        throw new NotSupportedException();
    public Task TranscodePreviewVideoAsync(string sourcePath, string outputPath, CancellationToken ct) =>
        File.WriteAllBytesAsync(outputPath, [1], ct);
    public Task ExtractVideoClipAsync(string sourcePath, string outputPath, double startSec, double endSec, CancellationToken ct) =>
        File.WriteAllBytesAsync(outputPath, [2], ct);
    public Task<IReadOnlyList<string>> ExtractFramesAsync(string sourcePath, string outputDirectory, double everySeconds, CancellationToken ct) =>
        throw new NotSupportedException();
    public Task<double> ProbeDurationSecAsync(string sourcePath, CancellationToken ct) => Task.FromResult(20d);
}
