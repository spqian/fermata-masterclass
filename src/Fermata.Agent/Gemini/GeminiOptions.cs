namespace Fermata.Agent.Gemini;

public sealed class GeminiOptions
{
    public Uri BaseAddress { get; set; } = new("https://generativelanguage.googleapis.com/");
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromMinutes(10);
    public string TeacherModel { get; set; } = "gemini-4-carbon";
    public string? TeacherReviewModel { get; set; } = "gemini-4-neon";
    public string ChatModel { get; set; } = "gemini-4-hydrogen";
    public string TopicModel { get; set; } = "gemini-4-hydrogen";
    public string DrillModel { get; set; } = "gemini-4-carbon";
    public int TeacherToolLimit { get; set; } = 12;
    public int MaxRetries { get; set; } = 4;
    public TimeSpan InitialRetryDelay { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromSeconds(30);
    public int MaxFilePolls { get; set; } = 120;
    public TimeSpan FilePollDelay { get; set; } = TimeSpan.FromSeconds(2);
    public string WorkingDirectory { get; set; } = ".fermata-media";
}
