using Fermata.Audio.Alignment;
using Fermata.Audio.Analysis;
using Fermata.Audio.Intonation;
using Fermata.Audio.Onnx;
using Fermata.Audio.Pitch;
using Fermata.Audio.Transcription;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fermata.Audio;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFermataAudio(this IServiceCollection services)
    {
        services.AddOptions<AudioOptions>();
        services.TryAddSingleton<OnnxModelRegistry>();
        services.TryAddSingleton<BasicPitchTranscriber>();
        services.TryAddSingleton<PianoTranscriber>();
        services.TryAddSingleton<INoteTranscriber>(p => p.GetRequiredService<BasicPitchTranscriber>());
        services.TryAddSingleton<TranscriberSelector>();
        services.TryAddSingleton<YinF0Tracker>();
        services.TryAddSingleton<SwiftF0Tracker>();
        services.TryAddSingleton<IF0Tracker>(p => p.GetRequiredService<SwiftF0Tracker>());
        services.TryAddSingleton<MonophonicPitchEstimator>();
        services.TryAddSingleton<PolyphonicHarmonicEstimator>();
        services.TryAddKeyedSingleton<IPitchEstimatorStrategy>(IntonationMethod.Swiftf0, (p, _) => p.GetRequiredService<MonophonicPitchEstimator>());
        services.TryAddKeyedSingleton<IPitchEstimatorStrategy>(IntonationMethod.PhaseHarmonic, (p, _) => p.GetRequiredService<PolyphonicHarmonicEstimator>());
        services.TryAddSingleton<ScoreAligner>();
        services.TryAddSingleton<IAudioTruthService, AudioTruthService>();
        services.TryAddSingleton<IIntonationAnalyzer, HybridIntonationAnalyzer>();
        services.TryAddSingleton<IRhythmAnalyzer, RhythmAnalyzer>();
        services.TryAddSingleton<VoicingAnalyzer>();
        services.TryAddSingleton<IVoicingAnalyzer>(p => p.GetRequiredService<VoicingAnalyzer>());
        services.TryAddSingleton<IDrillMetricsAnalyzer, DrillMetricsAnalyzer>();
        return services;
    }
}
