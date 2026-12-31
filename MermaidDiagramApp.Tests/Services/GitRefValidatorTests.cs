using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>GitRefValidator: safe ref names (§3.5.3) and resolved hashes.</summary>
public class GitRefValidatorTests
{
    [Theory]
    [InlineData("main")]
    [InlineData("master")]
    [InlineData("origin/main")]
    [InlineData("feature/new-login")]
    [InlineData("v1.6.0")]
    [InlineData("v1.6.0^")]
    [InlineData("HEAD")]
    [InlineData("@")]
    [InlineData("HEAD~3")]
    [InlineData("HEAD~")]
    [InlineData("HEAD^")]
    [InlineData("main^2")]
    [InlineData("main~2^1")]
    [InlineData("release_2027.01")]
    [InlineData("3f2a9c1")]
    [InlineData("refs/heads/main")]
    [InlineData("user@example")]
    [InlineData("a")]
    public void SafeRefs_AreAccepted(string value) => Assert.True(GitRefValidator.IsSafeRefName(value));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("--output=x")]
    [InlineData("-c")]
    [InlineData("-")]
    [InlineData("--upload-pack=evil")]
    [InlineData("/main")]
    [InlineData("main..feature")]
    [InlineData("main...feature")]
    [InlineData("a//b")]
    [InlineData("main@{1}")]
    [InlineData("@{upstream}")]
    [InlineData("main.lock")]
    [InlineData("refs/heads/x.lock")]
    [InlineData(".hidden")]
    [InlineData("origin/.hidden")]
    [InlineData("main/")]
    [InlineData("main.")]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    [InlineData("HEAD:file.md")]
    [InlineData("ma?n")]
    [InlineData("ma*n")]
    [InlineData("ma[n")]
    [InlineData("has space")]
    [InlineData("tab\tref")]
    [InlineData("line\nbreak")]
    [InlineData("nul\0ref")]
    [InlineData("ünïcode")]
    [InlineData("main~x")]
    [InlineData("ma~1in")]
    [InlineData("ma^in")]
    [InlineData("main^{tree}")]
    [InlineData("{commit}")]
    [InlineData("~1")]
    [InlineData("^")]
    [InlineData("$(whoami)")]
    [InlineData("main;rm")]
    [InlineData("a|b")]
    [InlineData("`x`")]
    public void UnsafeRefs_AreRejected(string? value) => Assert.False(GitRefValidator.IsSafeRefName(value));

    [Fact]
    public void Length_IsLimitedTo256()
    {
        Assert.True(GitRefValidator.IsSafeRefName(new string('a', 256)));
        Assert.False(GitRefValidator.IsSafeRefName(new string('a', 257)));
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef01234567", true)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789ABCDEF0123456789abcdef01234567", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456", false)]
    [InlineData("0123456789abcdef0123456789abcdef012345678", false)]
    [InlineData("3f2a9c1", false)]
    [InlineData("HEAD", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("0123456789abcdef0123456789abcdef01234567\n", false)]
    [InlineData("g123456789abcdef0123456789abcdef01234567", false)]
    public void IsResolvedHash_AcceptsOnlyFullLowercaseHex(string? value, bool expected) =>
        Assert.Equal(expected, GitRefValidator.IsResolvedHash(value));
}
