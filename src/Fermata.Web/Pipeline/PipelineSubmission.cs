using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;
using Fermata.Core.Stores;

namespace Fermata.Web.Pipeline;

internal sealed class PipelineSubmission(PipelineJobQueue queue, SseHub hub, SessionStore sessions, IObjectStorage storage)
{
    public async Task EnqueueAsync(SessionManifest next, SessionManifest? previous, CancellationToken ct)
    {
        if (!hub.Begin(next.Session))
            throw new WebError(409, "This recording is already processing.");
        var queued = false;
        try
        {
            await sessions.SaveAsync(next with { State = JobState.Uploaded }, ct);
            queued = queue.TryEnqueue(next.Kind == SessionKind.Lesson ? new LessonJob(next.Session) : new DrillJob(next.Session));
            if (queued)
                return;
            await RestoreAsync(next, previous, CancellationToken.None);
            throw new WebError(503, "The processing queue is full. Try again shortly.");
        }
        finally
        {
            if (!queued)
                hub.Complete(next.Session);
        }
    }

    private Task RestoreAsync(SessionManifest current, SessionManifest? previous, CancellationToken ct) =>
        previous is null ? sessions.DeleteAsync(current.Session, ct) : sessions.SaveAsync(previous, ct);

    public async Task<SessionManifest> UploadAsync(SessionManifest session, IFormFile file, CancellationToken ct)
    {
        var key = StorageKeys.SessionArtifact(session.Session, LessonArtifacts.Source);
        await using var stream = file.OpenReadStream();
        await storage.WriteStreamAsync(key, stream, ct);
        return session with { SourceFilename = Path.GetFileName(file.FileName),
            Artifacts = new Dictionary<string, string>(session.Artifacts) { [LessonArtifacts.Source] = key } };
    }
}
