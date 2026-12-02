using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace CardControl.TestSupport;

/// <summary>Plays the partner: builds compact JWEs the same way tools/jwe-tool.cs does, with knobs to break them.</summary>
public static class TestJwe
{
    public static string Encrypt(
        string plaintext, RSA publicKey, string kid = "test-key",
        string alg = "RSA-OAEP-256", string enc = "A256GCM", string? extraHeaderMembers = null)
    {
        var header = $$"""{"alg":"{{alg}}","enc":"{{enc}}","kid":"{{kid}}"{{extraHeaderMembers}}}""";
        var encodedHeader = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(header));

        var cek = RandomNumberGenerator.GetBytes(32);
        var iv = RandomNumberGenerator.GetBytes(12);
        var data = Encoding.UTF8.GetBytes(plaintext);
        var ciphertext = new byte[data.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(cek, 16))
            aes.Encrypt(iv, data, ciphertext, tag, Encoding.ASCII.GetBytes(encodedHeader));

        var encryptedKey = publicKey.Encrypt(cek, RSAEncryptionPadding.OaepSHA256);
        return string.Join('.', encodedHeader, Base64Url.EncodeToString(encryptedKey), Base64Url.EncodeToString(iv),
            Base64Url.EncodeToString(ciphertext), Base64Url.EncodeToString(tag));
    }

    /// <summary>Flips one character in the given compact-JWE segment (0 header, 1 key, 2 iv, 3 ciphertext, 4 tag).</summary>
    public static string Tamper(string jwe, int segment)
    {
        var parts = jwe.Split('.');
        var s = parts[segment];
        parts[segment] = (s[0] == 'A' ? 'B' : 'A') + s[1..];
        return string.Join('.', parts);
    }
}
