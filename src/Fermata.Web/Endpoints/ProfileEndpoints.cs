using System.Text.Json;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Stores;

namespace Fermata.Web.Endpoints;

internal static class ProfileEndpoints
{
    public static void MapProfile(this WebApplication app)
    {
        var group = app.MapGroup("/api/me/profile");
        group.MapGet("", GetAsync);
        group.MapPatch("", PatchAsync);
    }

    private static async Task<IResult> GetAsync(HttpContext http, UserProfileStore profiles, CancellationToken ct) =>
        Results.Ok(View(await LoadAsync(http.Tenant().UserId, profiles, ct)));

    private static async Task<IResult> PatchAsync(HttpContext http, JsonElement body, UserProfileStore profiles,
        IUserKeyCipher cipher, IStateGate gate, CancellationToken ct)
    {
        var id = http.Tenant().UserId;
        await using var lease = await gate.EnterAsync($"profile:{id}", ct);
        var profile = await LoadAsync(id, profiles, ct);
        if (body.ValueKind != JsonValueKind.Object)
            throw new WebError(400, "Expected a profile object.");
        if (body.TryGetProperty("clear_gemini_key", out var clear) && clear.ValueKind == JsonValueKind.True)
            profile = profile with { EncryptedGeminiKey = null, GeminiKeySetAt = null };
        if (body.TryGetProperty("gemini_api_key", out var key) || body.TryGetProperty("gemini_key", out key))
            profile = WithKey(profile, key, cipher);
        if (body.TryGetProperty("preferred_model", out var model))
            profile = profile with { PreferredModel = Model(model) };
        await profiles.SaveAsync(profile, ct);
        return Results.Ok(View(profile));
    }

    private static UserProfile WithKey(UserProfile profile, JsonElement key, IUserKeyCipher cipher)
    {
        if (key.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            throw new WebError(400, "The Gemini API key must be text or null.");
        var value = key.GetString()?.Trim();
        if (value is { Length: > 512 } || value?.Any(char.IsControl) == true)
            throw new WebError(400, "Invalid Gemini API key.");
        return string.IsNullOrEmpty(value) ? profile with { EncryptedGeminiKey = null, GeminiKeySetAt = null }
            : profile with { EncryptedGeminiKey = cipher.Encrypt(value, profile.GoogleSub), GeminiKeySetAt = DateTimeOffset.UtcNow };
    }

    private static string Model(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 7 and <= 80 } model
            && model.StartsWith("gemini-", StringComparison.Ordinal)
            && model.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.')
            ? model : throw new WebError(400, "Invalid Gemini model name.");

    private static async Task<UserProfile> LoadAsync(string id, UserProfileStore profiles, CancellationToken ct) =>
        await profiles.LoadAsync(id, ct) ?? AuthEndpoints.NewProfile(id);

    internal static object View(UserProfile p) => new
    {
        user_id = p.GoogleSub, p.GoogleSub, p.Email, p.DisplayName, name = p.DisplayName, p.PreferredModel, p.GeminiKeySetAt,
        has_gemini_key = p.EncryptedGeminiKey is not null,
        gemini_key_masked = p.EncryptedGeminiKey is null ? null : "••••••••"
    };
}
