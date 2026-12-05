using System.Text;
using Fermata.Agent.Services;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Stores;

namespace Fermata.Agent.Prompts;

public sealed class PriorTakeContinuityBuilder(IObjectStorage storage)
{
    public async Task<string> BuildAsync(SessionManifest session, MasterclassManifest? masterclass, CancellationToken ct)
    {
        if (masterclass is null)
            return "";
        if (!ArtifactReader.SameOwner(session.Session, masterclass.Masterclass))
            throw new ArgumentException("The masterclass does not belong to this lesson.", nameof(masterclass));
        var candidates = await EarlierTakesAsync(session, masterclass, ct);
        var result = new StringBuilder();
        var count = 0;
        foreach (var reference in candidates)
        {
            var prior = await ArtifactReader.ReadSessionAsync<TeacherLessonOutput>(storage, reference, "lesson/comments_enriched.json", ct);
            if (prior is null)
                continue;
            AppendTake(result, reference.SessionId, prior);
            if (++count == 3)
                break;
        }
        return count == 0 ? "" : """
            ## Prior takes (most recent first)
            In progress_notes, compare overlapping passages as improved / unchanged / new. Revisit assigned practice;
            do not assume the student followed it, or compare passages absent from this take.

            """ + result;
    }

    private async Task<IReadOnlyList<SessionRef>> EarlierTakesAsync(SessionManifest session, MasterclassManifest masterclass,
        CancellationToken ct)
    {
        var current = session.Session;
        var tenant = new TenantContext(current.TenantId, current.UserId);
        var store = new SessionStore(storage);
        if (masterclass.Lessons.Count == 0)
            return (await store.ListAsync(tenant, ct)).Where(take => take.Kind == SessionKind.Lesson &&
                take.MasterclassId == masterclass.Masterclass.MasterclassId && take.Session != current && take.CreatedAt < session.CreatedAt)
                .OrderByDescending(take => take.CreatedAt).Select(take => take.Session).ToArray();
        var listedBefore = masterclass.Lessons.TakeWhile(id => id != current.SessionId).ToHashSet(StringComparer.Ordinal);
        var candidates = new List<(SessionRef Reference, DateTimeOffset Created, int Order)>();
        foreach (var id in masterclass.Lessons.Distinct(StringComparer.Ordinal).Where(id => id != current.SessionId))
        {
            var reference = new SessionRef(tenant.TenantId, tenant.UserId, id);
            var manifest = await store.LoadAsync(reference, ct);
            if (manifest is null ? listedBefore.Contains(id) : manifest.Kind == SessionKind.Lesson && manifest.CreatedAt < session.CreatedAt)
                candidates.Add((reference, manifest?.CreatedAt ?? DateTimeOffset.MinValue, candidates.Count));
        }
        return candidates.OrderByDescending(candidate => candidate.Created).ThenByDescending(candidate => candidate.Order)
            .Select(candidate => candidate.Reference).ToArray();
    }

    private static void AppendTake(StringBuilder text, string id, TeacherLessonOutput prior)
    {
        text.AppendLine($"### Take {id} — bars {string.Join(", ", prior.PlayedMeasures.Take(16))}");
        text.AppendLine($"- Summary: {prior.Summary}\n- Next-take target: {prior.Lesson.NextTake}");
        foreach (var strength in prior.Lesson.WhatWorks.Take(3))
            text.AppendLine($"- Strength: {strength}");
        foreach (var area in prior.Lesson.AreasToDevelop.Take(4))
            text.AppendLine($"- [{area.Priority}] {area.Focus}: {area.Exercise}");
        foreach (var practice in prior.Lesson.ThisWeekPractice.Take(3))
            text.AppendLine($"- Assigned practice: {practice}");
        foreach (var comment in prior.Comments.Take(5))
            text.AppendLine($"- m.{comment.Measure}: {comment.Summary}");
    }
}
