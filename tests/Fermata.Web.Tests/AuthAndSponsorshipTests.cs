using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Fermata.Core.Models;
using Fermata.Core.Security;
using Fermata.Core.Stores;
using Fermata.Web.Auth;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static Fermata.Web.Tests.FermataFactory;

namespace Fermata.Web.Tests;

public sealed class AuthAndSponsorshipTests
{
    [Fact]
    public async Task KeyEncryptedWithAnOldSecretIsTreatedAsMissing()
    {
        await using var factory = new FermataFactory();
        await using var app = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["ALLOW_SERVER_DEFAULT_KEY"] = "false" })));
        const string userId = "teacher";
        using var oldCipher = AesGcmUserKeyCipher.FromBase64Key(AesGcmUserKeyCipher.GenerateBase64Key());
        var profiles = app.Services.GetRequiredService<UserProfileStore>();
        await profiles.SaveAsync(new UserProfile
        {
            GoogleSub = userId, Email = "teacher@example.com", DisplayName = "Teacher",
            EncryptedGeminiKey = oldCipher.Encrypt("old-gemini-key", userId)
        });

        var resolver = app.Services.GetRequiredService<IGeminiKeyResolver>();
        Assert.Null(await resolver.ResolveAsync(userId, CancellationToken.None));
    }

    [Fact]
    public async Task CookieWinsOverFallbackAndRejectsTampering()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var app = new FermataFactory();
        using var client = await app.SignInAsync("teacher", ct);
        client.DefaultRequestHeaders.Add("X-User-Id", "student");
        var identity = await GetJsonAsync(client, "/auth/me?user_id=other", ct);
        Assert.Equal("teacher", identity.GetProperty("user_id").GetString());
        using var unsigned = app.CreateClient(new() { HandleCookies = false });
        unsigned.DefaultRequestHeaders.Add("Cookie", "fermata_session=invalid.signature");
        using var denied = await unsigned.GetAsync("/auth/me?user_id=teacher", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    [Fact]
    public async Task SponsorKeyIsEncryptedBorrowedAndRevocableWithoutDisclosure()
    {
        const string teacherKey = "super-secret-teacher-key";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        await using var app = new FermataFactory();
        using var teacher = await app.SignInAsync("teacher", ct);
        using var student = await app.SignInAsync("student", ct);
        await SaveAndCheckProfileAsync(app, teacher, teacherKey, ct);
        var (inviteId, token) = await InviteAsync(teacher, ct);
        await RedeemAsync(student, token, teacherKey, ct);
        var resolver = app.Services.GetRequiredService<IGeminiKeyResolver>();
        Assert.Equal(teacherKey, await resolver.ResolveAsync("student", ct));
        await SetKeyAsync(student, "own-student-key", ct);
        Assert.Equal("own-student-key", await resolver.ResolveAsync("student", ct));
        using var clear = await student.PatchAsJsonAsync("/api/me/profile", new { gemini_api_key = (string?)null }, ct);
        clear.EnsureSuccessStatusCode();
        var take = await UploadAsync(student, true, ct);
        await EventsAsync(student, take, ct);
        Assert.Equal(teacherKey, app.Gemini.LessonKey);
        using var capped = await student.PostAsJsonAsync("/api/takes", new { }, ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, capped.StatusCode);
        Assert.Equal(teacherKey, await resolver.ResolveForChatAsync("student", ct));
        using var revoke = await teacher.PostAsync($"/api/sponsorships/invites/{inviteId}/revoke", null, ct);
        revoke.EnsureSuccessStatusCode();
        Assert.Null(await resolver.ResolveAsync("student", ct));
        var mine = await GetJsonAsync(student, "/api/sponsorships/me", ct);
        Assert.False(mine.GetProperty("sponsored").GetBoolean());
    }

    private static async Task SaveAndCheckProfileAsync(FermataFactory app, HttpClient teacher, string key, CancellationToken ct)
    {
        using var saved = await teacher.PatchAsJsonAsync("/api/me/profile",
            new { gemini_api_key = key, preferred_model = "gemini-2.5-flash" }, ct);
        saved.EnsureSuccessStatusCode();
        var profile = await GetJsonAsync(teacher, "/api/me/profile", ct);
        Assert.True(profile.GetProperty("has_gemini_key").GetBoolean());
        Assert.Equal("gemini-2.5-flash", profile.GetProperty("preferred_model").GetString());
        Assert.DoesNotContain(key, profile.GetRawText());
        var stored = await app.Services.GetRequiredService<UserProfileStore>().LoadAsync("teacher", ct);
        Assert.NotNull(stored?.EncryptedGeminiKey);
        Assert.DoesNotContain(key, stored.EncryptedGeminiKey);
    }

    private static async Task<(string Id, string Token)> InviteAsync(HttpClient client, CancellationToken ct)
    {
        using var response = await client.PostAsJsonAsync("/api/sponsorships/invites", new { daily_lesson_cap = 1 }, ct);
        response.EnsureSuccessStatusCode();
        var created = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        var url = new Uri(client.BaseAddress!, created.GetProperty("url").GetString()!);
        return (created.GetProperty("invite").GetProperty("invite_id").GetString()!, QueryHelpers.ParseQuery(url.Query)["invite"].ToString());
    }

    private static async Task RedeemAsync(HttpClient client, string token, string key, CancellationToken ct)
    {
        var preview = await GetJsonAsync(client, $"/api/sponsorships/redeem/preview?invite={Uri.EscapeDataString(token)}", ct);
        Assert.Equal("teacher", preview.GetProperty("teacher_name").GetString());
        using var response = await client.PostAsJsonAsync("/api/sponsorships/redeem", new { invite = token }, ct);
        response.EnsureSuccessStatusCode();
        Assert.DoesNotContain(key, await response.Content.ReadAsStringAsync(ct));
    }
}
