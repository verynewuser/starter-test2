using System.Security.Cryptography;
using CardControl.Core.Domain;
using CardControl.Core.Domain.Errors;
using CardControl.Infrastructure.Crypto;
using CardControl.TestSupport;

namespace CardControl.Infrastructure.Tests;

public class JweDecryptorTests : IDisposable
{
    private const string Pan = "4111111111111111";
    private readonly RSA _key = RSA.Create(2048);
    private readonly JweDecryptor _sut;

    public JweDecryptorTests() => _sut = new JweDecryptor(new FixedKeys("test-key", _key));

    public void Dispose() => _key.Dispose();

    [Fact]
    public void Decrypts_a_valid_jwe()
    {
        var pan = _sut.Decrypt(TestJwe.Encrypt(Pan, _key));
        Assert.Equal(Pan, pan.Reveal());
    }

    [Theory]
    [InlineData(1)] // wrapped key
    [InlineData(2)] // iv
    [InlineData(3)] // ciphertext
    [InlineData(4)] // tag
    public void Rejects_a_tampered_segment(int segment) =>
        AssertInvalid(TestJwe.Tamper(TestJwe.Encrypt(Pan, _key), segment));

    [Fact]
    public void Rejects_a_header_swapped_in_from_another_jwe_because_it_is_the_gcm_associated_data()
    {
        var victim = TestJwe.Encrypt(Pan, _key).Split('.');
        var otherHeader = TestJwe.Encrypt(Pan, _key, extraHeaderMembers: ",\"x\":1").Split('.')[0];
        AssertInvalid(string.Join('.', otherHeader, victim[1], victim[2], victim[3], victim[4]));
    }

    [Theory]
    [InlineData("RSA1_5", "A256GCM")]       // legacy padding: must not be accepted
    [InlineData("RSA-OAEP", "A256GCM")]
    [InlineData("RSA-OAEP-256", "A128GCM")]
    [InlineData("dir", "A256GCM")]
    [InlineData("none", "A256GCM")]
    public void Rejects_algorithms_other_than_the_pinned_pair(string alg, string enc) =>
        AssertInvalid(TestJwe.Encrypt(Pan, _key, alg: alg, enc: enc));

    [Fact]
    public void Rejects_compression_and_critical_headers()
    {
        AssertInvalid(TestJwe.Encrypt(Pan, _key, extraHeaderMembers: ",\"zip\":\"DEF\""));
        AssertInvalid(TestJwe.Encrypt(Pan, _key, extraHeaderMembers: ",\"crit\":[\"x\"]"));
    }

    [Fact]
    public void Rejects_an_unknown_kid() => AssertInvalid(TestJwe.Encrypt(Pan, _key, kid: "someone-elses-key"));

    [Fact]
    public void Rejects_a_jwe_encrypted_to_a_different_key()
    {
        using var other = RSA.Create(2048);
        AssertInvalid(TestJwe.Encrypt(Pan, other));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-jwe")]
    [InlineData("a.b.c.d")]
    [InlineData("a.b.c.d.e.f")]
    [InlineData("!!!.@@@.###.$$$.%%%")]
    public void Rejects_malformed_input(string jwe) => AssertInvalid(jwe);

    [Fact]
    public void Rejects_an_oversized_jwe() => AssertInvalid(new string('a', 100_000));

    [Fact]
    public void A_decryptable_jwe_that_is_not_a_pan_is_rejected_as_InvalidPan_without_echoing_it()
    {
        var ex = Assert.Throws<CardControlException>(() => _sut.Decrypt(TestJwe.Encrypt("not-a-pan-1234", _key)));
        Assert.Equal(ErrorCodes.InvalidPan, ex.Code);
        Assert.DoesNotContain("1234", ex.Message);
    }

    private void AssertInvalid(string jwe)
    {
        var ex = Assert.Throws<CardControlException>(() => _sut.Decrypt(jwe));
        Assert.Equal((ErrorKind.Validation, ErrorCodes.InvalidEncryptedPan), (ex.Kind, ex.Code));
        Assert.DoesNotContain(Pan, ex.Message);
    }

    private sealed class FixedKeys(string kid, RSA key) : IBankKeyProvider
    {
        public bool TryGetPrivateKey(string requested, out RSA result)
        {
            result = key;
            return requested == kid;
        }
    }
}

