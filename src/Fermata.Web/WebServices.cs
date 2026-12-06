using System.Security.Cryptography;
using System.Text;
using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;
using Fermata.Agent;
using Fermata.Agent.Gemini;
using Fermata.Audio;
using Fermata.Core.Abstractions;
using Fermata.Core.Security;
using Fermata.Core.Serialization;
using Fermata.Core.Storage;
using Fermata.Core.Stores;
using Fermata.Core.Toolchain;
using Fermata.Score;
using Fermata.Web.Auth;
using Fermata.Web.Endpoints;
using Fermata.Web.Pipeline;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace Fermata.Web;

internal static class WebServices
{
    public static void AddFermataWeb(this WebApplicationBuilder builder)
    {
        builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
        var services = builder.Services;
        var config = builder.Configuration;
        services.AddSingleton<IObjectStorage>(sp => Storage(sp.GetRequiredService<IConfiguration>()));
        services.AddSingleton<IUserKeyCipher>(Cipher);
        services.AddSingleton<IFfmpegRunner>(sp => CreateFfmpegRunner(sp.GetRequiredService<IConfiguration>()));
        services.AddSingleton<SessionStore>().AddSingleton<MasterclassStore>().AddSingleton<ChatStore>();
        services.AddSingleton<UserProfileStore>().AddSingleton<SponsorshipStore>();
        services.AddSingleton<ICommunityIndex>(sp =>
        {
            var configuration = sp.GetRequiredService<IConfiguration>();
            return (configuration["MASTERCLASS_COMMUNITY_INDEX_BACKEND"] ?? "object").ToLowerInvariant() switch
            {
                "object" => new ObjectStorageCommunityIndex(sp.GetRequiredService<IObjectStorage>()),
                "table" => new AzureTableCommunityIndex(new Uri(
                    !string.IsNullOrWhiteSpace(configuration["MASTERCLASS_TABLE_STORAGE_URL"])
                        ? configuration["MASTERCLASS_TABLE_STORAGE_URL"]!
                        : throw new InvalidOperationException("Configure MASTERCLASS_TABLE_STORAGE_URL.")),
                    configuration["MASTERCLASS_COMMUNITY_TABLE_NAME"] ?? "communityindex"),
                _ => throw new InvalidOperationException("Unknown MASTERCLASS_COMMUNITY_INDEX_BACKEND.")
            };
        }).AddSingleton<PeerCommentStore>();
        services.AddFermataScore().AddFermataAudio().AddFermataAgent();
        services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = FermataJson.Options.PropertyNamingPolicy;
            o.SerializerOptions.DefaultIgnoreCondition = FermataJson.Options.DefaultIgnoreCondition;
            foreach (var converter in FermataJson.Options.Converters)
                o.SerializerOptions.Converters.Add(converter);
        });
        const long uploadLimit = 512L * 1024 * 1024;
        builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = uploadLimit);
        services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = uploadLimit);
        services.Configure<ScoreOptions>(o => ConfigureScoreOptions(o, config));
        services.Configure<AudioOptions>(o => o.ModelsDirectory = config["FERMATA_MODELS_DIR"] ?? o.ModelsDirectory);
        services.AddSingleton(AuthOptions.Create(config, builder.Environment));
        AddWebServices(services);
        services.AddSingleton<IPipelineJobQueue>(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            return (config["MASTERCLASS_JOB_QUEUE_BACKEND"] ?? "memory").Trim().ToLowerInvariant() switch
            {
                "memory" => new ChannelPipelineJobQueue(),
                "queue" => new AzureStoragePipelineJobQueue(
                    new QueueServiceClient(StorageUrl(config, "MASTERCLASS_QUEUE_STORAGE_URL", "queue"),
                        new DefaultAzureCredential(), new QueueClientOptions { MessageEncoding = QueueMessageEncoding.Base64 })
                        .GetQueueClient(NonEmpty(config["MASTERCLASS_JOB_QUEUE_NAME"]) ?? "pipeline-jobs"),
                    sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<AzureStoragePipelineJobQueue>>()),
                _ => throw new InvalidOperationException("Unknown MASTERCLASS_JOB_QUEUE_BACKEND.")
            };
        });
        services.AddSingleton<ProgressTracker>();
        services.AddLessonPipeline();
    }

    private static FfmpegRunner CreateFfmpegRunner(IConfiguration config) =>
        new(ConfigPath(config, "Toolchain:FfmpegPath", "FFMPEG_PATH") ?? "ffmpeg",
            ConfigPath(config, "Toolchain:FfprobePath", "FFPROBE_PATH") ?? "ffprobe");

    private static void ConfigureScoreOptions(ScoreOptions options, IConfiguration config)
    {
        options.PdftoppmPath = ConfigPath(config, "Toolchain:PdftoppmPath", "PDFTOPPM_PATH") ?? options.PdftoppmPath;
        options.HomrPath = ConfigPath(config, "Toolchain:HomrPath", "HOMR_PATH") ?? options.HomrPath;
        options.AudiverisHome = ConfigPath(config, "Toolchain:AudiverisHome", "AUDIVERIS_HOME") ?? options.AudiverisHome;
    }

    private static string? ConfigPath(IConfiguration config, string sectionKey, string envKey) =>
        NonEmpty(config[sectionKey]) ?? NonEmpty(config[envKey]);

    private static string? NonEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void AddWebServices(IServiceCollection services)
    {
        services.AddSingleton<SessionCookieService>().AddSingleton<TenantContextResolver>();
        services.AddHttpClient<GoogleOAuthClient>();
        services.AddSingleton<IStateGate>(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            return (config["MASTERCLASS_STATE_GATE_BACKEND"] ?? "memory").Trim().ToLowerInvariant() switch
            {
                "memory" => new StateGate(),
                "blob" => new BlobLeaseStateGate(
                    new BlobServiceClient(StorageUrl(config, "MASTERCLASS_BLOB_STORAGE_URL", "blob"),
                        new DefaultAzureCredential()).GetBlobContainerClient("locks"),
                    sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<BlobLeaseStateGate>>()),
                _ => throw new InvalidOperationException("Unknown MASTERCLASS_STATE_GATE_BACKEND.")
            };
        }).AddSingleton<SponsorshipService>();
        services.AddSingleton<UserGeminiKey>().AddSingleton<SponsoredGeminiKey>().AddSingleton<DefaultGeminiKey>();
        services.AddSingleton<IGeminiKeyResolver, GeminiKeyResolver>();
        services.AddScoped<ModelPreference>().AddScoped<IOptions<GeminiOptions>, UserGeminiOptions>();
        services.AddSingleton<TakeUpload>();
    }

    private static IObjectStorage Storage(IConfiguration config) =>
        (config["MASTERCLASS_STORAGE_BACKEND"] ?? "local").ToLowerInvariant() switch
        {
            "local" => new LocalObjectStorage(config["MASTERCLASS_LOCAL_ADLS_ROOT"] ?? "local_adls"),
            "adls" => new AdlsObjectStorage(new Uri(Required(config, "MASTERCLASS_ADLS_ACCOUNT_URL")),
                Required(config, "MASTERCLASS_ADLS_FILE_SYSTEM")),
            _ => throw new InvalidOperationException("Unknown MASTERCLASS_STORAGE_BACKEND.")
        };

    private static IUserKeyCipher Cipher(IServiceProvider services)
    {
        var config = services.GetRequiredService<IConfiguration>();
        var auth = services.GetRequiredService<AuthOptions>();
        var key = config["MASTERCLASS_USER_KEY_ENCRYPTION_KEY"];
        return key is not null ? AesGcmUserKeyCipher.FromBase64Key(key)
            : new AesGcmUserKeyCipher(HMACSHA256.HashData(auth.Secret, Encoding.UTF8.GetBytes("fermata/user-key/v1")));
    }

    private static string Required(IConfiguration config, string key) =>
        config[key] ?? throw new InvalidOperationException($"Configure {key}.");

    private static Uri StorageUrl(IConfiguration config, string key, string service)
    {
        if (NonEmpty(config[key]) is { } url)
            return new Uri(url);
        var adls = new Uri(Required(config, "MASTERCLASS_ADLS_ACCOUNT_URL"));
        return new Uri($"https://{adls.Host.Split('.')[0]}.{service}.core.windows.net");
    }
}
