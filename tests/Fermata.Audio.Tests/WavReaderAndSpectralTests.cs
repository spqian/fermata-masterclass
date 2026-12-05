using Fermata.Audio.Alignment;
using Fermata.Audio.Analysis;
using Fermata.Audio.Dsp;
using Fermata.Audio.Onnx;
using Fermata.Audio.Transcription;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Fermata.Audio.Tests.SyntheticAudio;

namespace Fermata.Audio.Tests;

public sealed class WavReaderAndSpectralTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsStereoPcmOrFloatAndResamples(bool ieee)
    {
        using var wav = Wave([0.75f, -0.25f, 0.5f, 0f, -0.5f, 0.5f, 0.25f, 0.75f], 8000, 2, ieee);
        var decoded = WavReader.Read(wav);
        Assert.Equal(8000, decoded.SampleRate);
        Assert.Equal(new[] { 0.25f, 0.25f, 0f, 0.5f }, decoded.Samples);
        var up = decoded.Resample(16000);
        Assert.Equal(8, up.Samples.Length);
        Assert.Equal(0.125f, up.Samples[3]);
        Assert.Equal(0.25f, up.Samples[5]);
    }

    [Fact]
    public void TemperamentsUseMajorAndMinorKeyTonics()
    {
        Assert.InRange(SpectralMath.TemperamentOffset(66, new ScoreKeySignature(2, "major"), "just"), -13.7, -13.6);
        Assert.InRange(SpectralMath.TemperamentOffset(66, new ScoreKeySignature(2, "major"), "pythagorean"), 7.8, 7.9);
        Assert.Equal(0, SpectralMath.TemperamentOffset(71, new ScoreKeySignature(2, "minor"), "just"));
        Assert.Equal(0, SpectralMath.TemperamentOffset(66, new ScoreKeySignature(2, "minor"), "12_tet"));
    }

    [Fact]
    public void PhaseReassignmentRecoversBetweenBinFrequency()
    {
        const double hz = 443.37;
        var wav = Signal(0.3, t => 0.5 * Sine(hz, t));
        var pair = SpectralMath.Stft(wav, 2048, 256, 4096).Take(2).ToArray();
        int k = (int)Math.Round(hz * 4096 / wav.SampleRate);
        double measured = SpectralMath.InstantaneousFrequency(pair[0].Bins[k], pair[1].Bins[k], k, 4096, 256, wav.SampleRate);
        Assert.InRange(measured, hz - 0.02, hz + 0.02);
    }

    [Fact]
    public void MissingOnnxModelsStillTranscribeAndProvideDrillMetrics()
    {
        using var provider = new ServiceCollection().AddFermataAudio()
            .Configure<AudioOptions>(o => o.ModelsDirectory = Options.Value.ModelsDirectory).BuildServiceProvider();
        var wav = Signal(1.65, t => t % 0.5 < 0.25 && t < 1.5
            ? 0.4 * Sine(440, t) + 0.1 * Sine(880, t) + 0.08 * Sine(1320, t) : 0);
        Assert.Null(provider.GetRequiredService<OnnxModelRegistry>().Get("pti.onnx"));
        var notes = provider.GetRequiredService<TranscriberSelector>().Select("fortepiano_solo").Transcribe(wav);
        Assert.Equal(3, notes.Count);
        Assert.All(notes, n => { Assert.Equal(69, n.PitchMidi); Assert.NotEmpty(n.PitchBends); });
        var result = Assert.IsType<DrillMetricsAnalyzer>(provider.GetRequiredService<IDrillMetricsAnalyzer>()).Analyze(wav);
        Assert.Equal(3, result.PitchHistogram[69]);
        Assert.InRange(result.TempoBpm!.Value, 105, 135);
        Assert.IsType<AudioTruthService>(provider.GetRequiredService<IAudioTruthService>());
        Assert.IsType<Intonation.HybridIntonationAnalyzer>(provider.GetRequiredService<IIntonationAnalyzer>());
    }
}
