using System.Text.Json;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Stores;
using Fermata.Web.Pipeline;

namespace Fermata.Web.Endpoints;

internal sealed class TakeUpload(MasterclassStore pieces, SessionStore sessions, IObjectStorage storage,
    PipelineSubmission pipeline, IStateGate gate)
{
    public async Task<SessionManifest> SubmitAsync(TenantContext tenant, IFormCollection form, CancellationToken ct)
    {
        var video = UploadForms.File(form, "video", "file");
        var scores = UploadForms.ScoreFiles(form);
        var quick = UploadForms.QuickTake(form);
        if (quick && scores.Length > 0)
            throw new WebError(400, "A Quick Take cannot include score files.");
        await using var lease = await gate.EnterAsync(UploadForms.Library(tenant), ct);
        var piece = await FindPieceAsync(tenant, form, ct);
        var newPiece = UploadForms.Field(form, "masterclass_id") is null;
        var grounded = !quick && (scores.Length > 0 || ReferenceScore.Attached(piece));
        if (!grounded && !quick)
            throw new WebError(400, "Attach a score or explicitly choose Quick Take.");
        if (scores.Length > 0 && ReferenceScore.Attached(piece))
            throw new WebError(409, "This piece already has a score. Reuse it or create a new piece.");
        var session = NewSession(tenant, piece, form, grounded);
        try
        {
            var updated = await SaveScoreAsync(piece, scores, ct);
            await pieces.SaveAsync(updated with { Lessons = [.. updated.Lessons, session.Session.SessionId] }, ct);
            session = await pipeline.UploadAsync(session, video, ct);
            await pipeline.EnqueueAsync(session, null, ct);
            return session;
        }
        catch
        {
            await RollBackAsync(piece, session, newPiece, scores, CancellationToken.None);
            throw;
        }
    }

    private async Task<MasterclassManifest> FindPieceAsync(TenantContext tenant, IFormCollection form, CancellationToken ct)
    {
        var id = UploadForms.Field(form, "masterclass_id");
        return id is not null ? WebHttp.Found(await pieces.LoadAsync(tenant, id, ct)) : new MasterclassManifest
        {
            Masterclass = new(tenant.TenantId, tenant.UserId, Guid.NewGuid().ToString("N")),
            PieceName = UploadForms.Field(form, "piece_name") ?? throw new WebError(400, "Enter a piece name."),
            Movement = UploadForms.Field(form, "movement"), InstrumentProfile = UploadForms.Field(form, "instrument_profile")
        };
    }

    private static SessionManifest NewSession(TenantContext tenant, MasterclassManifest piece, IFormCollection form, bool grounded)
    {
        var metadata = new Dictionary<string, JsonElement> { ["quick_take"] = WebHttp.Json(!grounded) };
        LessonMeasureRange.Update(metadata, form[LessonMeasureRange.First].ToString(), form[LessonMeasureRange.Last].ToString());
        return new()
        {
            Session = new(tenant.TenantId, tenant.UserId, Guid.NewGuid().ToString("N")),
            MasterclassId = piece.Masterclass.MasterclassId, HasScore = grounded,
            Repertoire = piece.PieceName, Movement = piece.Movement, Instrument = piece.Instrument,
            InstrumentProfile = UploadForms.Field(form, "instrument_profile") ?? piece.InstrumentProfile ?? "piano",
            Notes = UploadForms.Field(form, "notes", 4000),
            Metadata = metadata
        };
    }

    private async Task<MasterclassManifest> SaveScoreAsync(MasterclassManifest piece, IFormFile[] scores, CancellationToken ct)
    {
        var artifacts = new Dictionary<string, string>(piece.Artifacts);
        for (var i = 0; i < scores.Length; i++)
        {
            var name = UploadForms.ScorePath(scores[i], i);
            var key = ReferenceScore.Key(piece, name);
            await using var stream = scores[i].OpenReadStream();
            await storage.WriteStreamAsync(key, stream, ct);
            artifacts[name] = key;
        }
        return piece with { Artifacts = artifacts };
    }

    private async Task RollBackAsync(MasterclassManifest piece, SessionManifest session, bool newPiece, IFormFile[] scores, CancellationToken ct)
    {
        await sessions.DeleteAsync(session.Session, ct);
        if (newPiece)
        {
            await pieces.DeleteAsync(piece.Masterclass, ct);
            return;
        }
        foreach (var key in scores.Select((file, i) => ReferenceScore.Key(piece, UploadForms.ScorePath(file, i))))
            await storage.DeleteAsync(key, ct);
        await pieces.SaveAsync(piece, ct);
    }
}

internal static class UploadForms
{
    public static string Library(TenantContext tenant) => $"library:{tenant.TenantId}:{tenant.UserId}";

    public static async Task<IFormCollection> ReadAsync(HttpRequest request, CancellationToken ct) =>
        request.HasFormContentType ? await request.ReadFormAsync(ct) : throw new WebError(415, "Send a multipart upload.");

    public static IFormFile File(IFormCollection form, params string[] names) =>
        names.Select(name => form.Files.GetFile(name)).FirstOrDefault(file => file?.Length > 0)
        ?? throw new WebError(400, "Choose a non-empty recording.");

    public static string? Field(IFormCollection form, string name, int maximum = 200)
    {
        var value = form[name].ToString().Trim();
        return value.Length > maximum ? throw new WebError(400, $"The {name} field is too long.")
            : value.Length == 0 ? null : value;
    }

    public static bool QuickTake(IFormCollection form) => Field(form, "quick_take")?.ToLowerInvariant() switch
    {
        "true" or "1" or "on" => true,
        "false" or "0" or null => false,
        _ => throw new WebError(400, "quick_take must be a boolean.")
    };

    public static IFormFile[] ScoreFiles(IFormCollection form)
    {
        var files = form.Files.Where(file => file.Name is "score" or "score_pdf" or "score_photos" or "score_photos[]"
            or "score_files" or "score_pages" or "score_photo").ToArray();
        if (files.Length > 40 || files.Any(file => file.Length == 0 || Extension(file) is not (".pdf" or ".jpg" or ".jpeg" or ".png")))
            throw new WebError(400, "Upload one PDF or up to 40 JPG/PNG score photos.");
        if (files.Length > 1 && files.Any(file => Extension(file) == ".pdf"))
            throw new WebError(400, "Choose either one PDF or score photos, not both.");
        return files;
    }

    public static string ScorePath(IFormFile file, int index) => Extension(file) == ".pdf" ? ReferenceScore.Pdf
        : FormattableString.Invariant($"{ReferenceScore.Photos}page-{index + 1:000}{Extension(file)}");

    private static string Extension(IFormFile file) => Path.GetExtension(file.FileName).ToLowerInvariant();
}
