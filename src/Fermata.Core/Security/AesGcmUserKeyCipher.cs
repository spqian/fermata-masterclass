using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Fermata.Core.Abstractions;

namespace Fermata.Core.Security;

public sealed class AesGcmUserKeyCipher : IUserKeyCipher, IDisposable
{
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int HeaderSize = NonceSize + TagSize;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private readonly AesGcm cipher;

    public AesGcmUserKeyCipher(ReadOnlySpan<byte> key)
    {
        if (key.Length != KeySize)
            throw new ArgumentException("AES-256-GCM requires a 32-byte key.", nameof(key));
        cipher = new AesGcm(key, TagSize);
    }

    public static AesGcmUserKeyCipher FromBase64Key(string base64Key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(base64Key);
        Span<byte> key = stackalloc byte[KeySize];
        try
        {
            if (!TryDecodeKey(base64Key.Trim(), key))
                throw new FormatException("The encryption key must be 32 bytes encoded as base64.");
            return new AesGcmUserKeyCipher(key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static bool TryDecodeKey(string text, Span<byte> destination)
    {
        if (Convert.TryFromBase64String(text, destination, out var length) && length == KeySize)
            return true;
        var unpadded = text.TrimEnd('=');
        return Base64Url.TryDecodeFromChars(unpadded, destination, out length) && length == KeySize;
    }

    public static string GenerateBase64Key()
    {
        Span<byte> key = stackalloc byte[KeySize];
        RandomNumberGenerator.Fill(key);
        try { return Convert.ToBase64String(key); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public string Encrypt(string plaintext, string associatedData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(associatedData);
        ArgumentNullException.ThrowIfNull(plaintext);
        var clear = Utf8.GetBytes(plaintext);
        try
        {
            var payload = new byte[HeaderSize + clear.Length];
            var nonce = payload.AsSpan(0, NonceSize);
            RandomNumberGenerator.Fill(nonce);
            cipher.Encrypt(nonce, clear, payload.AsSpan(HeaderSize), payload.AsSpan(NonceSize, TagSize),
                Utf8.GetBytes(associatedData));
            return Base64Url.EncodeToString(payload);
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    public string Decrypt(string ciphertext, string associatedData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(associatedData);
        ArgumentNullException.ThrowIfNull(ciphertext);
        var payload = Base64Url.DecodeFromChars(ciphertext);
        if (payload.Length < HeaderSize)
            throw new CryptographicException("Invalid encrypted key payload.");
        var clear = new byte[payload.Length - HeaderSize];
        try
        {
            cipher.Decrypt(payload.AsSpan(0, NonceSize), payload.AsSpan(HeaderSize),
                payload.AsSpan(NonceSize, TagSize), clear, Utf8.GetBytes(associatedData));
            return Utf8.GetString(clear);
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    public void Dispose() => cipher.Dispose();
}
