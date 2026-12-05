using System.Buffers.Text;
using System.Security.Cryptography;
using Fermata.Core.Models;
using Fermata.Core.Security;

namespace Fermata.Core.Tests;

public sealed class SecurityTests
{
    [Fact]
    public void Cipher_round_trips_using_persisted_key_and_random_nonce()
    {
        var configuredKey = AesGcmUserKeyCipher.GenerateBase64Key();
        using var writer = AesGcmUserKeyCipher.FromBase64Key(configuredKey);
        using var reader = AesGcmUserKeyCipher.FromBase64Key(configuredKey);
        const string plaintext = "api-key-♯";

        var ciphertext = writer.Encrypt(plaintext, "student-a");
        Assert.NotEqual(ciphertext, writer.Encrypt(plaintext, "student-a"));
        Assert.Equal(plaintext, reader.Decrypt(ciphertext, "student-a"));
    }

    [Fact]
    public void Cipher_accepts_url_safe_base64_fernet_key()
    {
        var raw = new byte[32];
        for (var i = 0; i < raw.Length; i++)
            raw[i] = (byte)(i * 7 + 0xf8);
        var fernetKey = $"{Base64Url.EncodeToString(raw)}=";
        Assert.True(fernetKey.Contains('-') || fernetKey.Contains('_'));

        using var cipher = AesGcmUserKeyCipher.FromBase64Key(fernetKey);
        var ciphertext = cipher.Encrypt("fernet-key-secret", "user-1");
        Assert.Equal("fernet-key-secret", cipher.Decrypt(ciphertext, "user-1"));
    }

    [Fact]
    public void Cipher_rejects_wrong_owner_and_modified_tag()
    {
        using var cipher = AesGcmUserKeyCipher.FromBase64Key(AesGcmUserKeyCipher.GenerateBase64Key());
        var ciphertext = cipher.Encrypt("key", "student-a");
        var payload = Base64Url.DecodeFromChars(ciphertext);
        payload[12] ^= 0x80;

        Assert.ThrowsAny<CryptographicException>(() => cipher.Decrypt(ciphertext, "student-b"));
        Assert.ThrowsAny<CryptographicException>(() => cipher.Decrypt(Base64Url.EncodeToString(payload), "student-a"));
        Assert.Throws<FormatException>(() => AesGcmUserKeyCipher.FromBase64Key("YQ=="));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("..")]
    [InlineData("C:")]
    [InlineData("COM1")]
    [InlineData("user.")]
    public void Tenant_and_user_ids_must_each_be_safe(string invalid)
    {
        Assert.Throws<ArgumentException>(() => new TenantContext(invalid, "user"));
        Assert.Throws<ArgumentException>(() => new TenantContext("tenant", invalid));
    }

    [Fact]
    public void Valid_ids_are_preserved_exactly()
    {
        var tenant = new TenantContext("tenant-1", "google_0192");
        Assert.Equal("tenant-1", tenant.TenantId);
        Assert.Equal("google_0192", tenant.UserId);
    }
}
