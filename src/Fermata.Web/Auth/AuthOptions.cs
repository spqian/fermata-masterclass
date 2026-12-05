using System.Security.Cryptography;
using System.Text;

namespace Fermata.Web.Auth;

public sealed record AuthOptions(byte[] Secret, bool Development, bool AllowIdentityFallback,
    string? ClientId, string? ClientSecret, string? CallbackUrl)
{
    internal static AuthOptions Create(IConfiguration config, IWebHostEnvironment env)
    {
        var development = env.IsDevelopment();
        var secret = NonEmpty(config["MASTERCLASS_SESSION_SECRET"])
            ?? NonEmpty(config["MASTERCLASS_KEY_ENCRYPTION_KEY"]);
        if (!development && (secret is null || Encoding.UTF8.GetByteCount(secret) < 32))
            throw new InvalidOperationException("Set MASTERCLASS_SESSION_SECRET or MASTERCLASS_KEY_ENCRYPTION_KEY to a secret of at least 32 bytes.");
        return new(secret is null ? SHA256.HashData("fermata-v3-local-development-secret"u8) : Encoding.UTF8.GetBytes(secret),
            development, development || config.GetValue<bool>("FERMATA_TRUST_IDENTITY_FALLBACK"),
            NonEmpty(config["GOOGLE_CLIENT_ID"]) ?? NonEmpty(config["GOOGLE_OAUTH_CLIENT_ID"]),
            NonEmpty(config["GOOGLE_CLIENT_SECRET"]) ?? NonEmpty(config["GOOGLE_OAUTH_CLIENT_SECRET"]),
            NonEmpty(config["GOOGLE_REDIRECT_URI"]) ?? NonEmpty(config["GOOGLE_OAUTH_REDIRECT_URI"]));
    }

    private static string? NonEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
