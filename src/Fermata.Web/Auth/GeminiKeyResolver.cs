using System.Security.Cryptography;
using Fermata.Core.Abstractions;
using Fermata.Core.Stores;

namespace Fermata.Web.Auth;

public interface IGeminiKeyResolver
{
    Task<string?> ResolveAsync(string userId, CancellationToken ct);
    Task<string?> ReserveLessonAsync(string userId, CancellationToken ct);
    Task<string?> ResolveForChatAsync(string userId, CancellationToken ct);
}

internal enum SponsoredUsage { CheckLessonCap, ReserveLesson, Chat }

internal sealed class GeminiKeyResolver(UserGeminiKey user, SponsoredGeminiKey sponsor, DefaultGeminiKey server)
    : IGeminiKeyResolver
{
    public Task<string?> ResolveAsync(string userId, CancellationToken ct) =>
        ResolveAsync(userId, SponsoredUsage.CheckLessonCap, ct);

    public Task<string?> ReserveLessonAsync(string userId, CancellationToken ct) =>
        ResolveAsync(userId, SponsoredUsage.ReserveLesson, ct);

    public Task<string?> ResolveForChatAsync(string userId, CancellationToken ct) =>
        ResolveAsync(userId, SponsoredUsage.Chat, ct);

    private async Task<string?> ResolveAsync(string userId, SponsoredUsage usage, CancellationToken ct) =>
        await user.GetAsync(userId, ct) ?? await sponsor.GetAsync(userId, usage, ct) ?? server.Get();
}

internal sealed class UserGeminiKey(UserProfileStore profiles, IUserKeyCipher cipher)
{
    public async Task<string?> GetAsync(string userId, CancellationToken ct)
    {
        if ((await profiles.LoadAsync(userId, ct))?.EncryptedGeminiKey is not { } stored)
            return null;
        try { return cipher.Decrypt(stored, userId); }
        catch (CryptographicException) { return null; }
    }
}

internal sealed class SponsoredGeminiKey(SponsorshipService sponsorships, SponsorshipStore store,
    UserGeminiKey keys, StateGate gate, TimeProvider time)
{
    public async Task<string?> GetAsync(string userId, SponsoredUsage usage, CancellationToken ct)
    {
        using var lease = await gate.EnterAsync(SponsorshipService.GateKey, ct);
        var record = await sponsorships.ActiveAsync(userId, ct);
        if (record is null || await keys.GetAsync(record.TeacherId, ct) is not { } key)
            return null;
        if (usage == SponsoredUsage.Chat)
            return key;
        var date = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var ledger = await store.LoadUsageAsync(userId, date, ct) ?? new() { StudentId = userId, DateUtc = date };
        if (ledger.Lessons >= record.DailyLessonCap)
            throw new WebError(429, "Your sponsored daily lesson limit has been reached.");
        if (usage == SponsoredUsage.ReserveLesson)
            await store.SaveUsageAsync(ledger with { Lessons = ledger.Lessons + 1 }, ct);
        return key;
    }
}

internal sealed class DefaultGeminiKey(IConfiguration config)
{
    public string? Get() => IsTruthy(config["ALLOW_SERVER_DEFAULT_KEY"])
        && !string.IsNullOrWhiteSpace(config["GEMINI_API_KEY"]) ? config["GEMINI_API_KEY"]!.Trim() : null;

    private static bool IsTruthy(string? value) =>
        value?.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "on";
}
