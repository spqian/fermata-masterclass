namespace Fermata.Audio;

public sealed class AudioOptions
{
    public string ModelsDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "models");
    public int TranscriptionSampleRate { get; set; } = 16000;
    public int AnalysisSampleRate { get; set; } = 22050;
    public double MinimumNoteSeconds { get; set; } = 0.058;
    public double OnsetThreshold { get; set; } = 0.5;
    public double FrameThreshold { get; set; } = 0.3;
    public double SilenceRms { get; set; } = 0.003;
    public double YinThreshold { get; set; } = 0.15;
    public double VoicingThreshold { get; set; } = 0.5;
    public double OffPulseMilliseconds { get; set; } = 80;
}

internal static class InstrumentProfiles
{
    private static readonly string[] Keyboards = ["piano", "harpsichord", "organ", "keyboard", "clavichord", "celesta"];
    public static bool IsKeyboard(string profile) =>
        Keyboards.Any(name => profile.Contains(name, StringComparison.OrdinalIgnoreCase));

    public static bool IsFixedPitch(string profile) => IsKeyboard(profile)
        || profile.Contains("fixed_pitch", StringComparison.OrdinalIgnoreCase)
        || profile.Contains("fixed-pitch", StringComparison.OrdinalIgnoreCase);
}
