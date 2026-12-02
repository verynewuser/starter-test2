using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CardControl.Core.Abstractions;
using CardControl.Core.Domain;
using CardControl.Core.Domain.Errors;

namespace CardControl.Infrastructure.Crypto;

/// <summary>
/// Decrypts a compact JWE (RFC 7516) with alg RSA-OAEP-256 and enc A256GCM. Algorithms are pinned: anything else is rejected,
/// and every failure surfaces as the same generic error so it can't be used as a decryption oracle.
/// </summary>
public sealed class JweDecryptor(IBankKeyProvider keys) : IPanDecryptor
{
    private const int MaxJweLength = 8 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public Pan Decrypt(string compactJwe)
    {
        try
        {
            return DecryptCore(compactJwe);
        }
        catch (CardControlException)
        {
            throw; // e.g. decrypted fine but not a valid PAN
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException or ArgumentException)
        {
            throw Invalid();
        }
    }

    private Pan DecryptCore(string jwe)
    {
        if (string.IsNullOrEmpty(jwe) || jwe.Length > MaxJweLength) throw Invalid();

        var parts = jwe.Split('.');
        if (parts.Length != 5) throw Invalid();

        var headerBytes = Base64Url.DecodeFromChars(parts[0]);
        using var header = JsonDocument.Parse(headerBytes);
        var root = header.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw Invalid();

        if (Get(root, "alg") != "RSA-OAEP-256" || Get(root, "enc") != "A256GCM") throw Invalid();
        if (root.TryGetProperty("zip", out _) || root.TryGetProperty("crit", out _)) throw Invalid();

        var kid = Get(root, "kid");
        if (kid is null || !keys.TryGetPrivateKey(kid, out var rsa)) throw Invalid();

        var encryptedKey = Base64Url.DecodeFromChars(parts[1]);
        var iv = Base64Url.DecodeFromChars(parts[2]);
        var ciphertext = Base64Url.DecodeFromChars(parts[3]);
        var tag = Base64Url.DecodeFromChars(parts[4]);
        if (iv.Length != 12 || tag.Length != 16) throw Invalid();

        var cek = rsa.Decrypt(encryptedKey, RSAEncryptionPadding.OaepSHA256);
        var plaintext = new byte[ciphertext.Length];
        try
        {
            if (cek.Length != 32) throw Invalid();

            // The protected header (as transmitted) is the GCM associated data.
            using var aes = new AesGcm(cek, tagSizeInBytes: 16);
            aes.Decrypt(iv, ciphertext, tag, plaintext, Encoding.ASCII.GetBytes(parts[0]));

            return Pan.Parse(StrictUtf8.GetString(plaintext));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(cek);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static string? Get(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static CardControlException Invalid() =>
        CardControlException.Validation("The encrypted PAN could not be decrypted.", ErrorCodes.InvalidEncryptedPan);
}
