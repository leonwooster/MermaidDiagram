using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Snapshot passphrase sealing: PBKDF2-SHA256 + AES-GCM, Web Crypto compatible envelope (spec §3.5.6, C29).
/// Most tests use the internal low-iteration overload for speed; one uses the 600,000 default.
/// </summary>
public class SnapshotCryptoTests
{
    private const string Pass = "correct horse battery staple";
    private const int Fast = 1_000;

    // Known-answer vector shared with the Chrome QA. Computed independently with Node's WebCrypto
    // (crypto.subtle PBKDF2 → AES-GCM, AAD "mdd-snapshot-v1", tagLength 128): passphrase
    // "correct horse battery staple", salt 00..0F, IV A0..AB, 100,000 iterations.
    internal const string KatPlaintext = "{\"schema\":1,\"kat\":\"MermaidDiagram snapshot known-answer vector\"}";
    internal const string KatCipherTextBase64 =
        "UnEINi0jkla1tPY6gbUC41wsh1fHrH2PncxBWEgbbOFUD00BfEe3LKGU0qgXmNOwgrsdmg5CGu4sMZb/jEi+/ttd1Dvxus9ZMNxRq+jA4CA=";
    internal const string KatCipherTextHex =
        "527108362d239256b5b4f63a81b502e35c2c8757c7ac7d8f9dcc4158481b6ce1540f4d017c47b72ca194d2a81798d3b082bb1d9a0e421aee2c3196ff8c48befedb5dd43bf1bacf5930dc51abe8c0e020";
    internal const string KatEnvelope =
        "{\"v\":1,\"alg\":\"AES-GCM\",\"kdf\":\"PBKDF2-SHA256\",\"iter\":100000,\"salt\":\"AAECAwQFBgcICQoLDA0ODw==\",\"iv\":\"oKGio6Slpqeoqaqr\",\"ct\":\"" + KatCipherTextBase64 + "\"}";

    internal static byte[] KatSalt => Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
    internal static byte[] KatIv => Enumerable.Range(0, 12).Select(i => (byte)(0xA0 + i)).ToArray();

    private static byte[] Salt(byte seed) => Enumerable.Range(0, 16).Select(i => (byte)(seed + i)).ToArray();
    private static byte[] Iv(byte seed) => Enumerable.Range(0, 12).Select(i => (byte)(seed + i)).ToArray();

    private static string SealFast(string plaintext, string passphrase = Pass) =>
        SnapshotCrypto.Seal(plaintext, passphrase, Fast, Salt(1), Iv(50));

    private static bool OpenFast(string envelope, string passphrase, out string? plaintext, out string? error) =>
        SnapshotCrypto.TryOpen(envelope, passphrase, 1, out plaintext, out error);

    private static string Mutate(string envelope, Action<JsonObject> change)
    {
        var node = JsonNode.Parse(envelope)!.AsObject();
        change(node);
        return node.ToJsonString();
    }

    private static string FlipByte(string b64, int index)
    {
        var bytes = Convert.FromBase64String(b64);
        var i = index < 0 ? bytes.Length + index : index;
        bytes[i] ^= 0x01;
        return Convert.ToBase64String(bytes);
    }

    [Fact]
    public void KnownAnswerVector_MatchesWebCryptoOutput()
    {
        var envelope = SnapshotCrypto.Seal(KatPlaintext, Pass, 100_000, KatSalt, KatIv);
        Assert.Equal(KatEnvelope, envelope);
        var ct = JsonDocument.Parse(envelope).RootElement.GetProperty("ct").GetString()!;
        Assert.Equal(KatCipherTextHex, Convert.ToHexString(Convert.FromBase64String(ct)).ToLowerInvariant());
    }

    [Fact]
    public void KnownAnswerVector_OpensOnPublicPath()
    {
        Assert.True(SnapshotCrypto.TryOpen(KatEnvelope, Pass, out var plaintext, out var error));
        Assert.Null(error);
        Assert.Equal(KatPlaintext, plaintext);
        Assert.Equal(KatPlaintext, SnapshotCrypto.Open(KatEnvelope, Pass));
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("")]
    [InlineData("{\"svg\":\"<svg></svg>\",\"note\":\"</script><script>alert(1)</script>\"}")]
    public void RoundTrip_ReturnsPlaintext(string plaintext)
    {
        var envelope = SealFast(plaintext);
        Assert.True(OpenFast(envelope, Pass, out var opened, out var error));
        Assert.Null(error);
        Assert.Equal(plaintext, opened);
    }

    [Fact]
    public void RoundTrip_NonAsciiPlaintext()
    {
        var text = "Caf" + (char)0x00E9 + " " + char.ConvertFromUtf32(0x1F9DC) + " " + (char)0x65E5 + (char)0x672C;
        Assert.True(OpenFast(SealFast(text), Pass, out var opened, out _));
        Assert.Equal(text, opened);
    }

    [Fact]
    public void PublicSeal_DefaultIterations_RoundTrips()
    {
        var envelope = SnapshotCrypto.Seal("default cost", Pass);
        Assert.Equal(600_000, JsonDocument.Parse(envelope).RootElement.GetProperty("iter").GetInt32());
        Assert.Equal("default cost", SnapshotCrypto.Open(envelope, Pass));
    }

    [Fact]
    public void PublicSeal_UsesFreshSaltAndIvEachTime()
    {
        var a = JsonDocument.Parse(SnapshotCrypto.Seal("x", Pass, SnapshotCrypto.MinIterations)).RootElement;
        var b = JsonDocument.Parse(SnapshotCrypto.Seal("x", Pass, SnapshotCrypto.MinIterations)).RootElement;
        Assert.NotEqual(a.GetProperty("salt").GetString(), b.GetProperty("salt").GetString());
        Assert.NotEqual(a.GetProperty("iv").GetString(), b.GetProperty("iv").GetString());
    }

    [Fact]
    public void WrongPassphrase_FailsWithFriendlyMessage()
    {
        var envelope = SealFast("secret");
        Assert.False(OpenFast(envelope, "correct horse battery stapler", out var opened, out var error));
        Assert.Null(opened);
        Assert.Equal("That passphrase didn't unlock this snapshot.", error);
    }

    [Fact]
    public void Open_WrongPassphrase_ThrowsCryptographicException()
    {
        var ex = Assert.Throws<CryptographicException>(() => SnapshotCrypto.Open(KatEnvelope, "nope nope nope"));
        Assert.Equal(SnapshotCrypto.WrongPassphraseMessage, ex.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(-1)]
    public void TamperedCiphertextOrTag_IsRejected(int byteIndex)
    {
        var envelope = SealFast("tamper me please");
        var tampered = Mutate(envelope, o => o["ct"] = FlipByte(o["ct"]!.GetValue<string>(), byteIndex));
        Assert.False(OpenFast(tampered, Pass, out _, out var error));
        Assert.Equal(SnapshotCrypto.WrongPassphraseMessage, error);
    }

    [Fact]
    public void TamperedIvOrSalt_IsRejected()
    {
        var envelope = SealFast("tamper me please");
        Assert.False(OpenFast(Mutate(envelope, o => o["iv"] = FlipByte(o["iv"]!.GetValue<string>(), 0)), Pass, out _, out _));
        Assert.False(OpenFast(Mutate(envelope, o => o["salt"] = FlipByte(o["salt"]!.GetValue<string>(), 3)), Pass, out _, out _));
    }

    [Fact]
    public void DifferentAad_IsRejected()
    {
        // Seal the same plaintext with the same key/IV but another AAD: the snapshot AAD must not open it.
        var salt = Salt(7);
        var iv = Iv(9);
        var key = SnapshotCrypto.DeriveKey(Pass, salt, Fast);
        var plain = Encoding.UTF8.GetBytes("aad check");
        var output = new byte[plain.Length + 16];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Encrypt(iv, plain, output.AsSpan(0, plain.Length), output.AsSpan(plain.Length), Encoding.UTF8.GetBytes("mdd-snapshot-v2"));
        }
        var forged = Mutate(SnapshotCrypto.Seal("aad check", Pass, Fast, salt, iv), o => o["ct"] = Convert.ToBase64String(output));
        Assert.False(OpenFast(forged, Pass, out _, out var error));
        Assert.Equal(SnapshotCrypto.WrongPassphraseMessage, error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(99_999)]
    [InlineData(2_000_001)]
    public void PublicSeal_IterationsOutsideRange_Throw(int iterations)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SnapshotCrypto.Seal("x", Pass, iterations));
    }

    [Theory]
    [InlineData(99_999)]
    [InlineData(2_000_001)]
    [InlineData(50_000_000)]
    public void Open_EnvelopeIterationsOutsideRange_IsDamaged(int iterations)
    {
        var envelope = Mutate(KatEnvelope, o => o["iter"] = iterations);
        Assert.False(SnapshotCrypto.TryOpen(envelope, Pass, out _, out var error));
        Assert.Equal("This snapshot is damaged.", error);
        Assert.Throws<FormatException>(() => SnapshotCrypto.Open(envelope, Pass));
    }

    [Fact]
    public void LowIterationEnvelope_RejectedOnPublicPath_AcceptedByTestOverload()
    {
        var envelope = SealFast("low");
        Assert.False(SnapshotCrypto.TryOpen(envelope, Pass, out _, out var error));
        Assert.Equal(SnapshotCrypto.DamagedMessage, error);
        Assert.True(OpenFast(envelope, Pass, out var plaintext, out _));
        Assert.Equal("low", plaintext);
    }

    [Fact]
    public void Envelope_HasExactFieldsOrderAndSizes()
    {
        var envelope = SnapshotCrypto.Seal("12345", Pass, Fast, Salt(1), Iv(2));
        Assert.StartsWith("{\"v\":1,\"alg\":\"AES-GCM\",\"kdf\":\"PBKDF2-SHA256\",\"iter\":1000,\"salt\":\"", envelope);
        var root = JsonDocument.Parse(envelope).RootElement;
        Assert.Equal(new[] { "v", "alg", "kdf", "iter", "salt", "iv", "ct" }, root.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(16, Convert.FromBase64String(root.GetProperty("salt").GetString()!).Length);
        Assert.Equal(12, Convert.FromBase64String(root.GetProperty("iv").GetString()!).Length);
        Assert.Equal(5 + 16, Convert.FromBase64String(root.GetProperty("ct").GetString()!).Length);
        Assert.DoesNotContain("\\u", envelope);
        Assert.True(SnapshotCrypto.IsWellFormedEnvelope(KatEnvelope));
    }

    [Fact]
    public void Passphrase_IsNfcNormalized()
    {
        var composed = "caf" + (char)0x00E9 + " passphrase";
        var decomposed = "cafe" + (char)0x0301 + " passphrase";
        Assert.NotEqual(composed, decomposed);
        var envelope = SealFast("nfc", composed);
        Assert.True(OpenFast(envelope, decomposed, out var plaintext, out _));
        Assert.Equal("nfc", plaintext);
        Assert.Equal(SnapshotCrypto.DeriveKey(composed, Salt(1), Fast), SnapshotCrypto.DeriveKey(decomposed, Salt(1), Fast));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"v\":2,\"alg\":\"AES-GCM\",\"kdf\":\"PBKDF2-SHA256\",\"iter\":100000,\"salt\":\"AAECAwQFBgcICQoLDA0ODw==\",\"iv\":\"oKGio6Slpqeoqaqr\",\"ct\":\"AAAAAAAAAAAAAAAAAAAAAA==\"}")]
    [InlineData("{\"v\":1,\"alg\":\"AES-CBC\",\"kdf\":\"PBKDF2-SHA256\",\"iter\":100000,\"salt\":\"AAECAwQFBgcICQoLDA0ODw==\",\"iv\":\"oKGio6Slpqeoqaqr\",\"ct\":\"AAAAAAAAAAAAAAAAAAAAAA==\"}")]
    [InlineData("{\"v\":1,\"alg\":\"AES-GCM\",\"kdf\":\"scrypt\",\"iter\":100000,\"salt\":\"AAECAwQFBgcICQoLDA0ODw==\",\"iv\":\"oKGio6Slpqeoqaqr\",\"ct\":\"AAAAAAAAAAAAAAAAAAAAAA==\"}")]
    [InlineData("{\"v\":1,\"alg\":\"AES-GCM\",\"kdf\":\"PBKDF2-SHA256\",\"iter\":\"100000\",\"salt\":\"AAECAwQFBgcICQoLDA0ODw==\",\"iv\":\"oKGio6Slpqeoqaqr\",\"ct\":\"AAAAAAAAAAAAAAAAAAAAAA==\"}")]
    [InlineData("{\"v\":1,\"alg\":\"AES-GCM\",\"kdf\":\"PBKDF2-SHA256\",\"iter\":100000,\"salt\":\"not*base64!!\",\"iv\":\"oKGio6Slpqeoqaqr\",\"ct\":\"AAAAAAAAAAAAAAAAAAAAAA==\"}")]
    [InlineData("{\"v\":1,\"alg\":\"AES-GCM\",\"kdf\":\"PBKDF2-SHA256\",\"iter\":100000,\"salt\":\"AAECAwQFBgcICQoL\",\"iv\":\"oKGio6Slpqeoqaqr\",\"ct\":\"AAAAAAAAAAAAAAAAAAAAAA==\"}")]
    [InlineData("{\"v\":1,\"alg\":\"AES-GCM\",\"kdf\":\"PBKDF2-SHA256\",\"iter\":100000,\"salt\":\"AAECAwQFBgcICQoLDA0ODw==\",\"iv\":\"oKGio6Sl\",\"ct\":\"AAAAAAAAAAAAAAAAAAAAAA==\"}")]
    [InlineData("{\"v\":1,\"alg\":\"AES-GCM\",\"kdf\":\"PBKDF2-SHA256\",\"iter\":100000,\"salt\":\"AAECAwQFBgcICQoLDA0ODw==\",\"iv\":\"oKGio6Slpqeoqaqr\",\"ct\":\"AAAA\"}")]
    [InlineData("{\"v\":1,\"alg\":\"AES-GCM\",\"kdf\":\"PBKDF2-SHA256\",\"iter\":100000,\"salt\":\"AAECAwQFBgcICQoLDA0ODw==\",\"iv\":\"oKGio6Slpqeoqaqr\"}")]
    public void MalformedEnvelope_IsDamaged_WithoutThrowing(string envelope)
    {
        Assert.False(SnapshotCrypto.TryOpen(envelope, Pass, out var plaintext, out var error));
        Assert.Null(plaintext);
        Assert.Equal(SnapshotCrypto.DamagedMessage, error);
        Assert.False(SnapshotCrypto.IsWellFormedEnvelope(envelope));
    }

    [Fact]
    public void NullOrEmptyInputs_DoNotThrow()
    {
        Assert.False(SnapshotCrypto.TryOpen(null, Pass, out _, out var e1));
        Assert.Equal(SnapshotCrypto.DamagedMessage, e1);
        Assert.False(SnapshotCrypto.TryOpen(KatEnvelope, null, out _, out var e2));
        Assert.Equal(SnapshotCrypto.WrongPassphraseMessage, e2);
        Assert.False(SnapshotCrypto.TryOpen(KatEnvelope, string.Empty, out _, out _));
    }

    [Fact]
    public void Seal_EmptyPassphrase_Throws()
    {
        Assert.Throws<ArgumentException>(() => SnapshotCrypto.Seal("x", string.Empty, SnapshotCrypto.MinIterations));
        Assert.Throws<ArgumentException>(() => SnapshotCrypto.Seal("x", Pass, Fast, new byte[8], Iv(1)));
        Assert.Throws<ArgumentException>(() => SnapshotCrypto.Seal("x", Pass, Fast, Salt(1), new byte[16]));
    }

    [Fact]
    public void Constants_MatchSpec()
    {
        Assert.Equal(600_000, SnapshotCrypto.DefaultIterations);
        Assert.Equal(100_000, SnapshotCrypto.MinIterations);
        Assert.Equal(2_000_000, SnapshotCrypto.MaxIterations);
        Assert.Equal((16, 12, 16, 32), (SnapshotCrypto.SaltSize, SnapshotCrypto.IvSize, SnapshotCrypto.TagSize, SnapshotCrypto.KeySize));
        Assert.Equal("mdd-snapshot-v1", SnapshotCrypto.AssociatedDataText);
        Assert.Equal(32, SnapshotCrypto.DeriveKey(Pass, Salt(1), Fast).Length);
    }

    [Fact]
    public void SameInputs_AreDeterministicThroughInternalOverload()
    {
        Assert.Equal(SealFast("same"), SealFast("same"));
        Assert.NotEqual(SealFast("same"), SnapshotCrypto.Seal("same", Pass, Fast, Salt(1), Iv(51)));
    }
}
