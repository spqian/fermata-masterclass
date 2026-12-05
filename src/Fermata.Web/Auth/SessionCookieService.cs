using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace Fermata.Web.Auth;

public sealed class SessionCookieService(AuthOptions options)
{
    public const string CookieName = "fermata_session";
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(14);

    public string? GetUser(HttpContext http) =>
        Read<SessionTicket>(http.Request.Cookies[CookieName], CookieName)?.UserId;

    public void SignIn(HttpContext http, string userId) =>
        Write(http, CookieName, new SessionTicket(userId, DateTimeOffset.UtcNow.Add(Lifetime)), Lifetime);

    public void Drop(HttpContext http, string name = CookieName) => http.Response.Cookies.Delete(name, Settings(http));

    internal void Write<T>(HttpContext http, string name, T value, TimeSpan lifetime) =>
        http.Response.Cookies.Append(name, Sign(value, name), Settings(http, lifetime));

    internal string Sign<T>(T value, string purpose)
    {
        var content = WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(value));
        return $"{content}.{WebEncoders.Base64UrlEncode(Mac(purpose, content))}";
    }

    internal T? Read<T>(string? token, string purpose) where T : class
    {
        if (token is null || token.Length > 4096 || token.IndexOf('.') is not (> 0 and var split))
            return null;
        try
        {
            var content = token[..split];
            return CryptographicOperations.FixedTimeEquals(Mac(purpose, content), WebEncoders.Base64UrlDecode(token[(split + 1)..]))
                ? Valid(JsonSerializer.Deserialize<T>(WebEncoders.Base64UrlDecode(content))) : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException) { return null; }
    }

    private static T? Valid<T>(T? value) => value is SessionTicket ticket && ticket.Expires <= DateTimeOffset.UtcNow ? default : value;

    private byte[] Mac(string purpose, string content) =>
        HMACSHA256.HashData(options.Secret, Encoding.UTF8.GetBytes($"{purpose}:{content}"));

    private CookieOptions Settings(HttpContext http, TimeSpan? lifetime = null) =>
        new() { HttpOnly = true, Secure = !options.Development || http.Request.IsHttps,
            SameSite = SameSiteMode.Lax, Path = "/", MaxAge = lifetime, IsEssential = true };

    private sealed record SessionTicket(string UserId, DateTimeOffset Expires);
}
