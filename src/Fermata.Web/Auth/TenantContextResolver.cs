using Fermata.Core.Models;

namespace Fermata.Web.Auth;

public sealed class TenantContextResolver(SessionCookieService cookies, AuthOptions options)
{
    public TenantContext Resolve(HttpContext http) =>
        TryResolve(http) ?? throw new WebError(401, "Sign in to continue.");

    public TenantContext? TryResolve(HttpContext http)
    {
        var user = cookies.GetUser(http) ?? Fallback(http);
        return user is null ? null : new(user, user);
    }

    internal static string Normalize(string id)
    {
        var value = id.Trim().ToLowerInvariant();
        if (value.Length is < 1 or > 100 || value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
            throw new WebError(400, "Invalid user ID.");
        return new TenantContext(value, value).UserId;
    }

    private string? Fallback(HttpContext http)
    {
        if (!options.AllowIdentityFallback || http.Request.Cookies.ContainsKey(SessionCookieService.CookieName))
            return null;
        var id = http.Request.Headers["X-User-Id"].FirstOrDefault() ?? http.Request.Query["user_id"].FirstOrDefault();
        return id is null ? null : Normalize(id);
    }
}
