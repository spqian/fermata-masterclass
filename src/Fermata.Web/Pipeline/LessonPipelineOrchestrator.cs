using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Stores;
using Fermata.Web.Auth;

namespace Fermata.Web.Pipeline;

internal interface ILessonPipelineStage
{
    string Name { get; }
    int Order { get; }
    bool RequiresScore => false;
    JobState? RunningState => null;
    JobState? CompletedState => null;
    Task RunAsync(LessonWork work, CancellationToken ct);
}

internal sealed class LessonPipelineOrchestrator(IEnumerable<ILessonPipelineStage> stages, SessionStore sessions,
    MasterclassStore pieces, IObjectStorage storage, IStateGate gate, IGeminiKeyResolver keys, ModelPreference model)
{
    public async Task RunAsync(SessionManifest session, ProgressTracker.Run run, CancellationToken ct)
    {
        var tenant = new TenantContext(session.Session.TenantId, session.Session.UserId);
        var piece = session.MasterclassId is { } id ? await pieces.LoadAsync(tenant, id, ct) : null;
        await model.LoadAsync(tenant.UserId, ct);
        var key = await keys.ReserveLessonAsync(tenant.UserId, ct)
            ?? throw new WebError(402, "Add a Gemini key or redeem a sponsorship in Settings.");
        using var work = new LessonWork(session, piece, key, storage, sessions, gate, run);
        foreach (var group in stages.GroupBy(stage => stage.Order).OrderBy(group => group.Key))
            await Task.WhenAll(group.Select(stage => Task.Run(() => RunStageAsync(stage, work, ct), ct)));
    }

    private static async Task RunStageAsync(ILessonPipelineStage stage, LessonWork work, CancellationToken ct)
    {
        if (stage.RequiresScore && !work.Grounded)
        {
            await work.NotifyAsync(stage.Name, StageStatus.Skipped, ct);
            return;
        }
        try
        {
            await work.NotifyAsync(stage.Name, StageStatus.Running, ct, stage.RunningState);
            await stage.RunAsync(work, ct);
            await work.NotifyAsync(stage.Name, StageStatus.Completed, ct, stage.CompletedState);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            await work.NotifyAsync(stage.Name, StageStatus.Failed, ct);
            throw;
        }
    }

}
