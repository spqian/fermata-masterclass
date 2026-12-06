using System.Security.Cryptography;
using System.Text;

namespace Fermata.Web.Auth;

public sealed record AuthOptions(byte[] Secret, bool Development, bool AllowIdentityFallback,
    string? ClientId, string? ClientSecret, string? CallbackUrl)
{
    internal Uri? CallbackUri => Uri.TryCreate(CallbackUrl, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? uri : null;

    internal static AuthOptions Create(IConfiguration config, IWebHostEnvironment env)
    {
        var development = env.IsDevelopment();
        var secret = config["MASTERCLASS_SESSION_SECRET"];
        if (!development && (secret is null || Encoding.UTF8.GetByteCount(secret) < 32))
            throw new InvalidOperationException("Set MASTERCLASS_SESSION_SECRET to a secret of at least 32 bytes.");
        return new(secret is null ? SHA256.HashData("fermata-v3-local-development-secret"u8) : Encoding.UTF8.GetBytes(secret),
            development, development || config.GetValue<bool>("FERMATA_TRUST_IDENTITY_FALLBACK"),
            config["GOOGLE_CLIENT_ID"], config["GOOGLE_CLIENT_SECRET"], config["GOOGLE_REDIRECT_URI"]);
    }
}
