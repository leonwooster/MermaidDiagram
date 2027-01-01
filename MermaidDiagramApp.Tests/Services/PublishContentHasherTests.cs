using System.Security.Cryptography;
using System.Text;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class PublishContentHasherTests
{
    [Fact]
    public void Hash_Is64LowerHex_OfNormalizedSource()
    {
        var hash = PublishContentHasher.Hash("graph TD\n A-->B");
        Assert.Matches("^[0-9a-f]{64}$", hash);
        var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("graph TD\n A-->B"))).ToLowerInvariant();
        Assert.Equal(expected, hash);
    }

    [Theory]
    [InlineData("graph TD\r\n A-->B")]
    [InlineData("graph TD\r A-->B")]
    [InlineData("graph TD   \n A-->B\t")]
    [InlineData("\n\n  \ngraph TD\n A-->B\n\n")]
    public void CosmeticWhitespace_DoesNotChangeHash(string variant) =>
        Assert.Equal(PublishContentHasher.Hash("graph TD\n A-->B"), PublishContentHasher.Hash(variant));

    [Fact]
    public void LeadingIndentation_IsSignificant() =>
        Assert.NotEqual(PublishContentHasher.Hash("graph TD\n A-->B"), PublishContentHasher.Hash("graph TD\nA-->B"));

    [Fact]
    public void ContentChange_ChangesHash() =>
        Assert.NotEqual(PublishContentHasher.Hash("graph TD\n A-->B"), PublishContentHasher.Hash("graph TD\n A-->C"));

    [Fact]
    public void NullAndEmpty_HashTheEmptyString()
    {
        var empty = Convert.ToHexString(SHA256.HashData(Array.Empty<byte>())).ToLowerInvariant();
        Assert.Equal(empty, PublishContentHasher.Hash(null));
        Assert.Equal(empty, PublishContentHasher.Hash("  \n\r\n "));
    }

    [Fact]
    public void Short_IsFirst12()
    {
        Assert.Equal("0123456789ab", PublishContentHasher.Short("0123456789abcdef"));
        Assert.Equal("abc", PublishContentHasher.Short("abc"));
        Assert.Equal("", PublishContentHasher.Short(null));
    }

    [Fact]
    public void Normalize_KeepsInnerBlankLines()
    {
        Assert.Equal("a\n\nb", PublishContentHasher.Normalize("a  \r\n\r\nb\r\n"));
    }
}
