using Fermata.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fermata.Score;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFermataScore(this IServiceCollection services)
    {
        services.AddOptions<ScoreOptions>();
        services.TryAddSingleton<ScoreProcessRunner>();
        services.TryAddSingleton<PdfRasterizer>();
        services.TryAddSingleton<PhotoScoreNormalizer>();
        services.TryAddSingleton<HomrRunner>();
        services.TryAddSingleton<AudiverisRunner>();
        services.TryAddSingleton<MusicXmlScoreReader>();
        services.TryAddSingleton<VisualBarlineDetector>();
        services.TryAddScoped<IScorePrepService, ScorePrepService>();
        services.TryAddScoped<GeminiVisionScoreReader>();
        services.TryAddScoped<IScoreVerifier, ScoreVerifier>();
        services.TryAddScoped<IScoreCropper, ScoreCropper>();
        services.TryAddSingleton<IScoreMapBuilder, ScoreMapBuilder>();
        return services;
    }
}
