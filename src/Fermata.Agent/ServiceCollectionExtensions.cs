using Fermata.Agent.Gemini;
using Fermata.Agent.Prompts;
using Fermata.Agent.Services;
using Fermata.Agent.Services.Guardrails;
using Fermata.Agent.Tools;
using Fermata.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Fermata.Agent;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFermataAgent(this IServiceCollection services)
    {
        services.AddOptions<GeminiOptions>().Validate(options => options.MaxRetries >= 0 &&
            options.InitialRetryDelay >= TimeSpan.Zero && options.MaxRetryDelay >= TimeSpan.Zero &&
            options.FilePollDelay >= TimeSpan.Zero && options.MaxFilePolls >= 0 && options.TeacherToolLimit >= 0,
            "Gemini limits and delays must be nonnegative.");
        services.AddOptions<ChatGuardrailOptions>().Validate(options =>
            options.MaxMessageBytes >= 0 && options.MaxConversationTurns >= 0 && options.MaxDailyTurns >= 0,
            "Chat limits must be nonnegative.");
        services.AddHttpClient<IGeminiClient, GeminiHttpClient>((provider, client) =>
        {
            var options = provider.GetRequiredService<IOptionsFactory<GeminiOptions>>().Create(Options.DefaultName);
            client.BaseAddress = options.BaseAddress;
            client.Timeout = options.RequestTimeout;
        })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<GeminiCostEstimator>();
        services.TryAddSingleton<InstrumentProfileCatalog>();
        services.TryAddSingleton<EvidenceDigestBuilder>();
        services.TryAddScoped<PriorTakeContinuityBuilder>();
        services.TryAddScoped<MediaArtifacts>();
        services.TryAddScoped<LessonContextLoader>();
        services.TryAddScoped<LessonPromptBuilder>();
        services.TryAddScoped<AgentToolRegistry>();
        AddTools(services);
        AddGuardrails(services);
        services.TryAddScoped<ITeacherService, LessonTeacherService>();
        services.TryAddScoped<IChatService, LessonChatService>();
        services.TryAddScoped<IDrillEvaluator, DrillEvaluatorService>();
        return services;
    }

    private static void AddTools(IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAgentTool, ReadScoreTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAgentTool, InspectBarTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAgentTool, InspectNoteTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAgentTool, InspectChordTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAgentTool, MeasureDynamicsTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAgentTool, MeasureTrillTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAgentTool, WatchClipTool>());
    }

    private static void AddGuardrails(IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IChatGuardrail, MessageLengthGuardrail>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IChatGuardrail, ConversationTurnLimitGuardrail>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IChatGuardrail, DailyTurnLimitGuardrail>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IChatGuardrail, TopicGuardrail>());
    }
}
