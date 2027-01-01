using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public class CoEditRoomCodeAndPinTests
{
    [Fact]
    public void Generate_SixCharsFromAlphabet_Varies()
    {
        var codes = Enumerable.Range(0, 200).Select(_ => CoEditRoomCode.Generate()).ToList();
        Assert.All(codes, c => Assert.True(CoEditRoomCode.IsValid(c), c));
        Assert.All(codes, c => Assert.DoesNotMatch("[IO01]", c));
        Assert.True(codes.Distinct().Count() > 190);
    }

    [Theory]
    [InlineData("K7MQ2P", true)]
    [InlineData("ABCDEF", true)]
    [InlineData("k7mq2p", false)]
    [InlineData("K7M-Q2P", false)]
    [InlineData("K7MQ2", false)]
    [InlineData("K7MQ2PX", false)]
    [InlineData("K7MQ2O", false)]
    [InlineData("K7MQ21", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValid(string? code, bool expected)
    {
        Assert.Equal(expected, CoEditRoomCode.IsValid(code));
    }

    [Theory]
    [InlineData("k7m-q2p", "K7MQ2P")]
    [InlineData(" K7M Q2P ", "K7MQ2P")]
    [InlineData(null, "")]
    public void Normalize(string? input, string expected)
    {
        Assert.Equal(expected, CoEditRoomCode.Normalize(input));
    }

    [Fact]
    public void Format_AddsMiddleDash()
    {
        Assert.Equal("K7M-Q2P", CoEditRoomCode.Format("k7mq2p"));
        Assert.Equal("nope", CoEditRoomCode.Format("nope"));
    }

    [Theory]
    [InlineData("1234", true)]
    [InlineData("12345678", true)]
    [InlineData("123", false)]
    [InlineData("123456789", false)]
    [InlineData("12a4", false)]
    [InlineData("١٢٣٤", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidPin(string? pin, bool expected)
    {
        Assert.Equal(expected, CoEditPinHasher.IsValidPin(pin));
    }

    [Fact]
    public void Hash_VerifiesCorrectPinOnly()
    {
        var hash = CoEditPinHasher.Hash("482913");
        Assert.True(CoEditPinHasher.Verify(hash, "482913"));
        Assert.False(CoEditPinHasher.Verify(hash, "482914"));
        Assert.False(CoEditPinHasher.Verify(hash, null));
        Assert.False(CoEditPinHasher.Verify(hash, ""));
        Assert.False(CoEditPinHasher.Verify(null, "482913"));
    }

    [Fact]
    public void Hash_UsesFreshSalt_AndSpecParameters()
    {
        var a = CoEditPinHasher.Hash("1234");
        var b = CoEditPinHasher.Hash("1234");
        Assert.Equal(16, a.Salt.Length);
        Assert.Equal(32, a.Hash.Length);
        Assert.NotEqual(Convert.ToBase64String(a.Salt), Convert.ToBase64String(b.Salt));
        Assert.NotEqual(Convert.ToBase64String(a.Hash), Convert.ToBase64String(b.Hash));
        Assert.Equal(50_000, CoEditPinHasher.Iterations);
    }

    [Fact]
    public void Hash_MatchesPbkdf2Sha256()
    {
        var hash = CoEditPinHasher.Hash("9876");
        var expected = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            System.Text.Encoding.UTF8.GetBytes("9876"), hash.Salt, 50_000, System.Security.Cryptography.HashAlgorithmName.SHA256, 32);
        Assert.Equal(expected, hash.Hash);
    }

    [Fact]
    public void Hash_InvalidPin_Throws()
    {
        Assert.Throws<ArgumentException>(() => CoEditPinHasher.Hash("12"));
    }

    [Fact]
    public void Hash_ToString_IsRedacted()
    {
        Assert.DoesNotContain("1234", CoEditPinHasher.Hash("1234").ToString());
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(7, 8)]
    [InlineData(8, 1)]
    [InlineData(-1, 8)]
    public void PeerColors_ForIndex_Cycles(int n, int slot)
    {
        Assert.Equal(slot, CoEditPeerColors.ForIndex(n));
    }

    [Fact]
    public void PeerColors_PaletteHasEightHexColors()
    {
        Assert.Equal(8, CoEditPeerColors.Palette.Count);
        Assert.All(CoEditPeerColors.Palette, c => Assert.Matches("^#[0-9A-F]{6}$", c));
        Assert.Equal(CoEditPeerColors.Palette[0], CoEditPeerColors.Hex(9));
    }
}
