using Fermata.Core.Models;

namespace Fermata.Web.Contracts;

internal sealed record LessonProgressSnapshot(
    int ProgressPercent, string? CurrentStage, string? CurrentStageLabel, string StatusBucket, string? ErrorMessage)
{
    private const string Ready = "ready";
    private static readonly (string Label, string[] Keys)[] Stages =
    [
        ("Prepare media and score", [PipelineStageName.MediaIngest, PipelineStageName.ScorePrep]),
        ("Match performance to score", [PipelineStageName.AudioTruth]),
        ("Measure intonation, rhythm and voicing", [PipelineStageName.Intonation, PipelineStageName.Rhythm, PipelineStageName.Voicing]),
        ("Build the score follower", [PipelineStageName.ScoreMap]),
        ("Get teacher feedback", [PipelineStageName.AgenticTeacher]),
        ("Finalize lesson", [Ready])
    ];

    public static LessonProgressSnapshot From(SessionManifest session, bool isLive)
    {
        if (session.State == JobState.Ready)
            return new(100, Ready, Stages[^1].Label, Ready, null);

        var terminal = session.State is JobState.Failed or JobState.Cancelled;
        var bucket = !terminal && isLive ? "processing" : "failed";
        var error = terminal ? session.Errors.LastOrDefault(item => !item.Warning)?.Message
            ?? (session.State == JobState.Cancelled ? "Processing was cancelled. Open to rerun." : "Processing failed. Open to rerun.")
            : !isLive ? "Processing was interrupted. Open to rerun." : null;
        var completed = 0;
        var started = session.State is not (JobState.Created or JobState.Uploaded);
        string? stage = null, label = null;

        foreach (var (stageLabel, keys) in Stages)
        {
            var states = keys.Select(key => session.Text($"{key}_state")).ToArray();
            started |= states.Any(state => state is not (null or "pending"));
            if (states.All(IsDone))
            {
                completed++;
            }
            else if (stage is null)
            {
                var current = Array.FindIndex(states, state => state is "failed" or "cancelled");
                if (current < 0)
                    current = Array.IndexOf(states, "running");
                if (current < 0)
                    current = Array.FindIndex(states, state => !IsDone(state));
                stage = keys[current];
                label = stageLabel;
            }
        }

        return new((int)Math.Round(100d * completed / Stages.Length), started ? stage : null,
            started ? label : null, bucket, error);
    }

    private static bool IsDone(string? state) => state is "completed" or "skipped";
}
