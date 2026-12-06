using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;
using Fermata.Core.Stores;

namespace Fermata.Web.Pipeline;

internal sealed class LessonWork(SessionManifest session, MasterclassManifest? masterclass, string apiKey,
    IObjectStorage storage, SessionStore sessions, IStateGate gate, ProgressTracker.Run progress) : IDisposable
{
    public SessionManifest Session { get; private set; } = session;
    public MasterclassManifest? Masterclass { get; } = masterclass;
    public string ApiKey { get; } = apiKey;
    public bool Grounded => Session.HasScore;
    public string Instrument => Session.InstrumentProfile ?? "piano";
    public string DirectoryPath { get; } = Directory.CreateDirectory($".fermata-job-{Guid.NewGuid():N}").FullName;
    public ScorePrepResult? Prep { get; set; }
    public VerifiedScore? Score { get; set; }
    public AlignmentResult? Alignment { get; set; }

    public string PathFor(string name) => Path.Combine(DirectoryPath, Path.GetFileName(name));
    private string Key(string name) => StorageKeys.SessionArtifact(Session.Session, name);

    public Task StageSourceAsync(CancellationToken ct) =>
        storage.ReadToFileAsync(Session.Artifacts[LessonArtifacts.Source], PathFor(LessonArtifacts.Source), ct);

    public async Task StoreFileAsync(string name, CancellationToken ct)
    {
        await storage.WriteFromFileAsync(Key(name), PathFor(name), ct);
        await RegisterAsync(name, ct);
    }

    public async Task StoreAsync<T>(string name, T value, CancellationToken ct)
    {
        await storage.WriteJsonAsync(Key(name), value, ct);
        await RegisterAsync(name, ct);
    }

    public Task RegisterAsync(string name, CancellationToken ct) => UpdateAsync(s => s with
    {
        Artifacts = new Dictionary<string, string>(s.Artifacts) { [name] = Key(name) }
    }, ct);

    public void ReportProgress(string stage, string message) =>
        progress.PublishLocal(new()
        {
            SessionId = Session.Session.SessionId, Stage = stage, Status = StageStatus.Running, Message = message
        });

    public async Task NotifyAsync(string stage, StageStatus status, CancellationToken ct, JobState? state = null)
    {
        await UpdateAsync(s => s with
        {
            State = state ?? s.State, Metadata = new Dictionary<string, System.Text.Json.JsonElement>(s.Metadata)
                { [$"{stage}_state"] = WebHttp.Json(status) }
        }, ct);
        await progress.PublishAsync(new() { SessionId = Session.Session.SessionId, Stage = stage, Status = status }, ct);
    }

    public Task AddUsageAsync(IEnumerable<LlmUsageRecord> usage, CancellationToken ct) =>
        UpdateAsync(s => s with { LlmUsage = [.. s.LlmUsage, .. usage] }, ct);

    private async Task UpdateAsync(Func<SessionManifest, SessionManifest> update, CancellationToken ct)
    {
        var reference = Session.Session;
        await using var lease = await gate.EnterAsync(PipelineJob.SessionGateKey(reference), ct);
        var latest = await sessions.LoadAsync(reference, ct)
            ?? throw new InvalidOperationException("The pipeline session was removed while processing.");
        var next = update(latest);
        await sessions.SaveAsync(next, ct);
        Session = next;
    }

    public void Dispose() => Directory.Delete(DirectoryPath, recursive: true);
}
