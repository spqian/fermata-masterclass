namespace Fermata.Score;

public sealed class ScoreOptions
{
    public string? HomrPath { get; set; } = Environment.GetEnvironmentVariable("HOMR_PATH");
    public int HomrTimeoutSeconds { get; set; } = 300;
    public int HomrConcurrency { get; set; } = 2;
    public string? AudiverisHome { get; set; }
    public string? JavaHome { get; set; }
    public string PdftoppmPath { get; set; } = "pdftoppm";
    public int RasterDpi { get; set; } = 150;
    public string VerifierModel { get; set; } = "gemini-4-carbon";
}
