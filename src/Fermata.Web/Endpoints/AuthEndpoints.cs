using Fermata.Core.Models;
using Fermata.Core.Stores;
using Fermata.Web.Auth;

namespace Fermata.Web.Endpoints;

internal static class AuthEndpoints
{
    public static void MapFermataAuth(this WebApplication app)
    {
        var group = app.MapGroup("/auth");
        group.MapGet("/login", (HttpContext http, GoogleOAuthClient google, string? return_to) =>
            Results.Redirect(google.Begin(http, return_to)));
        group.MapGet("/callback", CallbackAsync);
        group.MapPost("/logout", (HttpContext http, SessionCookieService cookies) =>
        {
            cookies.Drop(http);
            return Results.NoContent();
        });
        group.MapGet("/me", MeAsync);
        group.MapGet("/config", (AuthOptions options) => Results.Ok(new
        {
            google_enabled = !string.IsNullOrWhiteSpace(options.ClientId) && !string.IsNullOrWhiteSpace(options.ClientSecret),
            dev_login_enabled = options.Development
        }));
        if (app.Environment.IsDevelopment())
            group.MapMethods("/dev-login", ["GET", "POST"], DevLoginAsync);
    }

    private static async Task<IResult> CallbackAsync(HttpContext http, GoogleOAuthClient google,
        SessionCookieService cookies, UserProfileStore profiles, IStateGate gate, string? code, string? state, CancellationToken ct)
    {
        if (google.HasExpiredFlow(http) && cookies.GetUser(http) is not null)
        {
            google.DropFlow(http);
            return Results.Redirect("/");
        }
        var (identity, returnTo) = await google.ExchangeAsync(http, code, state, ct);
        var id = TenantContextResolver.Normalize(identity.Sub);
        await using var lease = await gate.EnterAsync($"profile:{id}", ct);
        var profile = await profiles.LoadAsync(id, ct) ?? NewProfile(id);
        await profiles.SaveAsync(profile with { Email = identity.Email, DisplayName = identity.Name ?? identity.Email,
            LastLoginAt = DateTimeOffset.UtcNow }, ct);
        cookies.SignIn(http, id);
        return Results.Redirect(returnTo);
    }

    private static async Task<IResult> DevLoginAsync(HttpContext http, SessionCookieService cookies,
        UserProfileStore profiles, IStateGate gate, string? user_id, string? return_to, CancellationToken ct)
    {
        var id = TenantContextResolver.Normalize(user_id ?? "dev");
        await using var lease = await gate.EnterAsync($"profile:{id}", ct);
        var profile = await profiles.LoadAsync(id, ct) ?? NewProfile(id);
        await profiles.SaveAsync(profile with { LastLoginAt = DateTimeOffset.UtcNow }, ct);
        cookies.SignIn(http, id);
        return Results.Redirect(GoogleOAuthClient.SafeReturn(return_to));
    }

    private static async Task<IResult> MeAsync(HttpContext http, UserProfileStore profiles, CancellationToken ct)
    {
        var id = http.Tenant().UserId;
        var user = await profiles.LoadAsync(id, ct) ?? NewProfile(id);
        return Results.Ok(ProfileEndpoints.View(user));
    }

    internal static UserProfile NewProfile(string id) =>
        new() { GoogleSub = id, Email = $"{id}@example.invalid", DisplayName = id };
}
