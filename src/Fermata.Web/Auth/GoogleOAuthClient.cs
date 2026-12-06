using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebUtilities;

namespace Fermata.Web.Auth;

public sealed class GoogleOAuthClient(HttpClient client, AuthOptions options, SessionCookieService cookies)
{
    private const string FlowCookie = "fermata_oauth";
    private const string AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public string Begin(HttpContext http, string? returnTo)
    {
        EnsureConfigured();
        if (options.CallbackUri is { } callbackUri &&
            !string.Equals(http.Request.Host.Host, callbackUri.Host, StringComparison.OrdinalIgnoreCase))
        {
            var login = $"{callbackUri.GetLeftPart(UriPartial.Authority)}/auth/login";
            return returnTo is null ? login : QueryHelpers.AddQueryString(login, "return_to", SafeReturn(returnTo));
        }
        var flow = new OAuthFlow(RandomToken(), RandomToken(), SafeReturn(returnTo), DateTimeOffset.UtcNow.Add(Lifetime));
        cookies.Write(http, FlowCookie, flow, Lifetime);
        return QueryHelpers.AddQueryString(AuthorizeUrl, new Dictionary<string, string?>
        {
            ["client_id"] = options.ClientId, ["redirect_uri"] = Callback(http), ["response_type"] = "code",
            ["scope"] = "openid email profile", ["state"] = flow.State, ["code_challenge_method"] = "S256",
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(flow.Verifier)))
        });
    }

    public async Task<(GoogleIdentity Identity, string ReturnTo)> ExchangeAsync(HttpContext http, string? code,
        string? state, CancellationToken ct)
    {
        EnsureConfigured();
        var flow = ReadFlow(http);
        cookies.Drop(http, FlowCookie);
        if (flow is null || flow.Expires <= DateTimeOffset.UtcNow || state != flow.State || string.IsNullOrEmpty(code))
            throw new WebError(400, "Invalid or expired sign-in request.");
        var token = await GetTokenAsync(http, code, flow.Verifier, ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://openidconnect.googleapis.com/v1/userinfo");
        request.Headers.Authorization = new("Bearer", token);
        using var response = await client.SendAsync(request, ct);
        var identity = await ReadAsync<GoogleIdentity>(response, ct);
        if (!identity.EmailVerified || string.IsNullOrWhiteSpace(identity.Sub) || string.IsNullOrWhiteSpace(identity.Email))
            throw new WebError(401, "Google did not verify this identity.");
        return (identity, flow.ReturnTo);
    }

    internal bool HasExpiredFlow(HttpContext http) =>
        ReadFlow(http) is not { } flow || flow.Expires <= DateTimeOffset.UtcNow;

    internal void DropFlow(HttpContext http) => cookies.Drop(http, FlowCookie);

    private OAuthFlow? ReadFlow(HttpContext http) =>
        cookies.Read<OAuthFlow>(http.Request.Cookies[FlowCookie], FlowCookie);

    private async Task<string> GetTokenAsync(HttpContext http, string code, string verifier, CancellationToken ct)
    {
        using var body = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = options.ClientId!, ["client_secret"] = options.ClientSecret!, ["code"] = code,
            ["redirect_uri"] = Callback(http), ["grant_type"] = "authorization_code", ["code_verifier"] = verifier
        });
        using var response = await client.PostAsync("https://oauth2.googleapis.com/token", body, ct);
        return (await ReadAsync<OAuthToken>(response, ct)).AccessToken ?? throw new WebError(502, "Google sign-in failed.");
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct) =>
        response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<T>(ct) ?? throw new WebError(502, "Google sign-in failed.")
            : throw new WebError(502, "Google sign-in failed.");

    internal static string SafeReturn(string? value) =>
        value is { Length: > 0 } && value[0] == '/' && !value.StartsWith("//", StringComparison.Ordinal)
            && !value.Contains('\\') && !value.Any(char.IsControl) ? value : "/";

    private string Callback(HttpContext http) => options.CallbackUrl ??
        $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}/auth/callback";

    private void EnsureConfigured()
    {
        if (string.IsNullOrEmpty(options.ClientId) || string.IsNullOrEmpty(options.ClientSecret))
            throw new WebError(503, "Google sign-in is not configured.");
    }

    internal static string RandomToken() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    private sealed record OAuthFlow(string State, string Verifier, string ReturnTo, DateTimeOffset Expires);
    private sealed record OAuthToken([property: JsonPropertyName("access_token")] string? AccessToken);
    public sealed record GoogleIdentity(string Sub, string Email, string? Name,
        [property: JsonPropertyName("email_verified")] bool EmailVerified);
}
