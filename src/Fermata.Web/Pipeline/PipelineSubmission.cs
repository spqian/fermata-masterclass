using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;
using Fermata.Core.Stores;

namespace Fermata.Web.Pipeline;

internal sealed class PipelineSubmission(IPipelineJobQueue queue, IStateGate gate, SseHub hub, SessionStore sessions,
    IObjectStorage storage)
{
    public async Task EnqueueAsync(SessionManifest next, SessionManifest? previous, CancellationToken ct)
    {
        await using var lease = await gate.EnterAsync(PipelineJob.SessionGateKey(next.Session), ct);
        var current = await sessions.LoadAsync(next.Session, ct);
        if (current?.UpdatedAt != previous?.UpdatedAt || hub.IsActive(next.Session) ||
            queue.IsDurable && current is not null && !PipelineJob.IsTerminal(current.State)
                && current.Text(PipelineJob.RunIdKey) is not null)
            throw new WebError(409, "This recording is already processing.");
        PipelineJob job = next.Kind == SessionKind.Lesson ? new LessonJob(next.Session) : new DrillJob(next.Session);
        if (!queue.IsDurable)
            hub.Begin(next.Session);
        var committed = false;
        try
        {
            // The worker checks this generation under the same gate before it starts.
            if (!await queue.TryEnqueueAsync(job, ct))
                throw new WebError(503, "The processing queue is full. Try again shortly.");
            var metadata = new Dictionary<string, System.Text.Json.JsonElement>(next.Metadata)
                { [PipelineJob.RunIdKey] = WebHttp.Json(job.RunId) };
            await sessions.SaveAsync(next with { State = JobState.Uploaded, Metadata = metadata }, ct);
            committed = true;
        }
        finally
        {
            if (!committed && !queue.IsDurable)
                hub.Complete(next.Session);
        }
    }

    public async Task<SessionManifest> UploadAsync(SessionManifest session, IFormFile file, CancellationToken ct)
    {
        var key = StorageKeys.SessionArtifact(session.Session, LessonArtifacts.Source);
        await using var stream = file.OpenReadStream();
        await storage.WriteStreamAsync(key, stream, ct);
        return session with { SourceFilename = Path.GetFileName(file.FileName),
            Artifacts = new Dictionary<string, string>(session.Artifacts) { [LessonArtifacts.Source] = key } };
    }
}
