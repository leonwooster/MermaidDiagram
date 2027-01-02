using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class PathGlobTests
{
    [Theory]
    [InlineData("docs/legacy/**", "docs/legacy/a.md", true)]
    [InlineData("docs/legacy/**", "docs/legacy/x/y/z.md", true)]
    [InlineData("docs/legacy/**", "docs/legacy", true)]
    [InlineData("docs/legacy/**", "docs/legacyx/a.md", false)]
    [InlineData("**/*.generated.md", "a/b/c.generated.md", true)]
    [InlineData("**/*.generated.md", "c.generated.md", true)]
    [InlineData("**/*.generated.md", "c.generated.mmd", false)]
    [InlineData("*.mmd", "deep/folder/x.mmd", true)]
    [InlineData("/*.mmd", "deep/x.mmd", false)]
    [InlineData("/*.mmd", "x.mmd", true)]
    [InlineData("docs/*.md", "docs/a.md", true)]
    [InlineData("docs/*.md", "docs/sub/a.md", false)]
    [InlineData("docs/?.md", "docs/a.md", true)]
    [InlineData("docs/?.md", "docs/ab.md", false)]
    [InlineData("docs/[ab].md", "docs/b.md", true)]
    [InlineData("docs/[ab].md", "docs/c.md", false)]
    [InlineData("docs/[!ab].md", "docs/c.md", true)]
    [InlineData("docs/[a-c]x.md", "docs/bx.md", true)]
    [InlineData("a/**/b.md", "a/b.md", true)]
    [InlineData("a/**/b.md", "a/x/y/b.md", true)]
    [InlineData("build", "x/build/out.md", true)]
    public void Matches(string pattern, string path, bool expected)
    {
        Assert.Equal(expected, PathGlob.Parse(pattern, ignoreCase: false).IsMatch(path));
    }

    [Fact]
    public void BackslashesAndDotSlash_AreNormalized()
    {
        Assert.True(PathGlob.Parse("docs/*.md", false).IsMatch("docs\\a.md"));
        Assert.True(PathGlob.Parse("./docs/*.md", false).IsMatch("./docs/a.md"));
    }

    [Fact]
    public void CaseRules()
    {
        Assert.False(PathGlob.Parse("Docs/*.MD", ignoreCase: false).IsMatch("docs/a.md"));
        Assert.True(PathGlob.Parse("Docs/*.MD", ignoreCase: true).IsMatch("docs/a.md"));
        Assert.Equal(OperatingSystem.IsWindows(), PathGlob.DefaultIgnoreCase);
    }

    [Fact]
    public void Negation_InASet_ReIncludes()
    {
        var set = new PathGlobSet(new[] { "docs/legacy/**", "!docs/legacy/keep.md" }, ignoreCase: false);
        Assert.True(set.IsMatch("docs/legacy/old.md"));
        Assert.False(set.IsMatch("docs/legacy/keep.md"));
        Assert.False(set.IsMatch("docs/new.md"));
        Assert.True(PathGlob.Parse("!x.md", false).IsNegated);
    }

    [Theory]
    [InlineData("docs/[ab.md")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("docs/].md")]
    [InlineData("docs/[].md")]
    public void InvalidPatterns_AreRejected(string pattern)
    {
        Assert.False(PathGlob.IsValid(pattern, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void RegexMetacharacters_AreLiteral()
    {
        Assert.True(PathGlob.Parse("a+b (1).md", false).IsMatch("a+b (1).md"));
        Assert.False(PathGlob.Parse("a.md", false).IsMatch("axmd"));
    }

    [Fact]
    public void Timeout_IsOneHundredMilliseconds_AndLongPathsStillAnswer()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(100), PathGlob.MatchTimeout);
        var glob = PathGlob.Parse("**/**/**/**/**/*x*y*z*.md", false);
        var path = string.Join("/", Enumerable.Repeat("aaaaaaaaaa", 200)) + ".md";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(glob.IsMatch(path));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void EmptyPath_NeverMatches()
    {
        Assert.False(PathGlob.Parse("**", false).IsMatch(""));
        Assert.False(PathGlob.Parse("**", false).IsMatch(null));
    }
}
