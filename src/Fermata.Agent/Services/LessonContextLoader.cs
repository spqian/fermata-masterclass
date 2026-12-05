using System.Text.Json;
using Fermata.Agent.Gemini;
using Fermata.Agent.Prompts;
using Fermata.Agent.Tools;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Serialization;
using Fermata.Core.Stores;

namespace Fermata.Agent.Services;

public sealed class LessonContextLoader(IObjectStorage storage, InstrumentProfileCatalog profiles, MediaArtifacts media)
{
    public async Task<AgentToolContext> LoadAsync(SessionManifest session, MasterclassManifest? masterclass,
        string apiKey, CancellationToken ct)
    {
        if (masterclass is null && session.MasterclassId is { } id)
            masterclass = await new MasterclassStore(storage).LoadAsync(
                new TenantContext(session.Session.TenantId, session.Session.UserId), id, ct);
        if (masterclass is not null && (!ArtifactReader.SameOwner(session.Session, masterclass.Masterclass) ||
            session.MasterclassId is not null && session.MasterclassId != masterclass.Masterclass.MasterclassId))
            throw new ArgumentException("The masterclass does not belong to this lesson.", nameof(masterclass));
        var profile = profiles.Get(session.InstrumentProfile ?? masterclass?.InstrumentProfile ?? session.Instrument ?? masterclass?.Instrument);
        var context = new AgentToolContext(session, profile, apiKey)
        {
            Masterclass = masterclass,
            Grounded = session.HasScore,
            VideoKey = await media.FindVideoAsync(session, ct),
            AudioKey = await media.FindAudioAsync(session, ct)
        };
        return context.Grounded ? await WithEvidenceAsync(context, ct) : context;
    }

    private async Task<AgentToolContext> WithEvidenceAsync(AgentToolContext context, CancellationToken ct)
    {
        var artifacts = new ArtifactReader(storage, context.Session, context.Masterclass);
        return context with
        {
            ScorePrep = await artifacts.ReadScoreAsync<ScorePrepResult>("reference/score_prep.json", "score_prep", ct),
            VerifiedScore = await artifacts.ReadScoreAsync<VerifiedScore>("reference/verified_score.json", "verified_score", ct),
            ScoreMap = await artifacts.ReadAsync<ScoreMap>("score/score_map.json", ct, "score_map"),
            Alignment = await ReadAlignmentAsync(artifacts, ct),
            Intonation = context.Profile.HasIntonation
                ? await artifacts.ReadAsync<IntonationResult>("analysis/polyphonic_intonation.json", ct, "polyphonic_intonation") : null,
            Rhythm = await artifacts.ReadAsync<RhythmResult>("analysis/polyphonic_rhythm.json", ct, "polyphonic_rhythm"),
            Voicing = context.Profile.HasKeyboardVoicing
                ? await artifacts.ReadAsync<VoicingResult>("analysis/piano_voicing.json", ct, "piano_voicing") : null,
            Onsets = await ReadOnsetsAsync(artifacts, ct)
        };
    }

    private static async Task<AlignmentResult?> ReadAlignmentAsync(ArtifactReader artifacts, CancellationToken ct)
    {
        var data = await artifacts.ReadAsync<JsonElement>("analysis/audio_truth_matched_notes.json", ct, "aligned_notes");
        return data.ValueKind switch
        {
            JsonValueKind.Object when data.TryGetProperty("notes", out _) => data.Deserialize<AlignmentResult>(FermataJson.Options),
            JsonValueKind.Array => new AlignmentResult { Notes = data.Deserialize<AlignedNote[]>(FermataJson.Options) ?? [] },
            _ => await artifacts.ReadAsync<AlignmentResult>("analysis/alignment.json", ct)
        };
    }

    private static async Task<IReadOnlyList<double>> ReadOnsetsAsync(ArtifactReader artifacts, CancellationToken ct)
    {
        var data = await artifacts.ReadAsync<JsonElement>("analysis/rich_onsets.json", ct, "rich_onsets");
        var onsets = data.ValueKind == JsonValueKind.Array ? data : GeminiWire.Get(data, "onsets");
        return onsets.ValueKind == JsonValueKind.Array ? onsets.EnumerateArray().Select(OnsetTime).OfType<double>()
            .Where(time => double.IsFinite(time) && time >= 0).ToArray() : [];
    }

    private static double? OnsetTime(JsonElement item) =>
        (item.ValueKind == JsonValueKind.Number ? item : GeminiWire.Get(item, "time")) is { ValueKind: JsonValueKind.Number } time
            && time.TryGetDouble(out var value) ? value : ToolData.Number(item, "time_sec");
}
