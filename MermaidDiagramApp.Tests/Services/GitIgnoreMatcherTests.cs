using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// .gitignore semantics checked against what <c>git check-ignore</c> reports for the same
/// pattern/path pairs (root .gitignore unless stated).
/// </summary>
public class GitIgnoreMatcherTests
{
    public static TheoryData<string, string, bool, bool> GitBehaviour => new()
    {
        // pattern(s), path, isDirectory, ignored
        { "*.log", "debug.log", false, true },
        { "*.log", "logs/debug.log", false, true },
        { "*.log", "debug.log.txt", false, false },
        { "/build", "build", true, true },
        { "/build", "src/build", true, false },
        { "build/", "build", false, false },
        { "build/", "build", true, true },
        { "build/", "src/build", true, true },
        { "build/", "build/out.txt", false, true },
        { "doc/frotz", "doc/frotz", false, true },
        { "doc/frotz", "a/doc/frotz", false, false },
        { "doc/frotz/", "doc/frotz", true, true },
        { "**/foo", "foo", false, true },
        { "**/foo", "a/b/foo", false, true },
        { "**/foo/bar", "x/foo/bar", false, true },
        { "**/foo/bar", "foo/bar", false, true },
        { "abc/**", "abc/x/y", false, true },
        { "abc/**", "abc", true, false }, // Only what is inside; "!abc/keep" can still re-include.
        { "a/**/b", "a/b", false, true },
        { "a/**/b", "a/x/y/b", false, true },
        { "a/**/b", "x/a/b", false, false },
        { "foo?", "food", false, true },
        { "foo?", "foo", false, false },
        { "*.[oa]", "lib.o", false, true },
        { "*.[oa]", "lib.c", false, false },
        { "[!a]bc", "xbc", false, true },
        { "[!a]bc", "abc", false, false },
        { "[a-c]at", "bat", false, true },
        { "[a-c]at", "dat", false, false },
        { "*.log\n!keep.log", "keep.log", false, false },
        { "*.log\n!keep.log", "other.log", false, true },
        { "!keep.log\n*.log", "keep.log", false, true },
        { "logs/\n!logs/keep.log", "logs/keep.log", false, true },
        { "logs/*\n!logs/keep.log", "logs/keep.log", false, false },
        { "\\#notcomment", "#notcomment", false, true },
        { "# comment", "# comment", false, false },
        { "\\!important", "!important", false, true },
        { "foo   ", "foo", false, true },
        { "foo\\ ", "foo ", false, true },
        { "*", "a/b", false, true },
        { "/*.txt", "a.txt", false, true },
        { "/*.txt", "dir/a.txt", false, false },
        { "a*b", "a/xb", false, false },
        { "foo/*", "foo/bar/baz", false, true },
        { "a/b/", "a/b", false, false },
        { "*.LOG", "debug.log", false, false },
        { "node_modules", "pkg/node_modules/x.js", false, true },
        { "/a/b", "a/b/c", false, true },
        { "dir/**/*.cs", "dir/x.cs", false, true },
        { "dir/**/*.cs", "dir/y/z/x.cs", false, true },
        { "dir/**/*.cs", "other/x.cs", false, false },
        { "\\[ab\\]", "[ab]", false, true },
        { "[abc", "[abc", false, false },
        { "\n\n   \n", "anything", false, false },
    };

    [Theory]
    [MemberData(nameof(GitBehaviour))]
    public void MatchesGitBehaviour(string gitignore, string path, bool isDirectory, bool expected)
    {
        var matcher = new GitIgnoreMatcher();
        matcher.Add(string.Empty, gitignore);

        Assert.Equal(expected, matcher.IsIgnored(path, isDirectory));
    }

    [Fact]
    public void NestedGitIgnore_IsScopedToItsDirectory_AndWinsOverParent()
    {
        var matcher = new GitIgnoreMatcher();
        matcher.Add(string.Empty, "*.tmp\n");
        matcher.Add("sub", "!keep.tmp\n/local\n");

        Assert.False(matcher.IsIgnored("sub/keep.tmp", false));
        Assert.True(matcher.IsIgnored("keep.tmp", false));
        Assert.True(matcher.IsIgnored("other/keep.tmp", false));
        Assert.True(matcher.IsIgnored("sub/local", true));
        Assert.False(matcher.IsIgnored("local", true));
        Assert.False(matcher.IsIgnored("sub/deeper/local", true));
    }

    [Fact]
    public void InfoExclude_HasLowestPrecedence()
    {
        var matcher = new GitIgnoreMatcher();
        matcher.AddExclude("*.bak\n");
        matcher.Add(string.Empty, "!x.bak\n");

        Assert.False(matcher.IsIgnored("x.bak", false));
        Assert.True(matcher.IsIgnored("y.bak", false));
    }

    [Fact]
    public void Loader_ReadsEachDirectoryOnce_AndNeverBelowAnIgnoredDirectory()
    {
        var requested = new List<string>();
        var matcher = new GitIgnoreMatcher(dir =>
        {
            requested.Add(dir);
            return dir switch
            {
                "" => "build/\n",
                "src" => "*.gen.cs\n",
                _ => null
            };
        });

        Assert.True(matcher.IsIgnored("build/sub/x.cs", false));
        Assert.True(matcher.IsIgnored("src/a.gen.cs", false));
        Assert.False(matcher.IsIgnored("src/a.cs", false));
        Assert.False(matcher.IsIgnored("a.gen.cs", false));

        Assert.Equal(new[] { "", "src" }, requested);
        Assert.Equal(2, matcher.RuleCount);
    }

    [Fact]
    public void LoaderFailure_FailsOpen()
    {
        var matcher = new GitIgnoreMatcher(_ => throw new IOException("locked"));
        Assert.False(matcher.IsIgnored("a/b.txt", false));
    }

    [Fact]
    public void MalformedPatterns_AreDroppedNotThrown()
    {
        var matcher = new GitIgnoreMatcher();
        matcher.Add(string.Empty, "foo\\\n/\n!\n[]\nok.txt\n");

        Assert.False(matcher.IsIgnored("foo", false));
        Assert.True(matcher.IsIgnored("ok.txt", false));
    }

    [Fact]
    public void IgnoreCase_MatchesRegardlessOfCase()
    {
        var matcher = new GitIgnoreMatcher(ignoreCase: true);
        matcher.Add(string.Empty, "*.LOG\nBuild/\n");

        Assert.True(matcher.IsIgnored("debug.log", false));
        Assert.True(matcher.IsIgnored("build/x", false));
    }

    [Fact]
    public void BackslashPathsAndLeadingDotSlash_AreNormalised()
    {
        var matcher = new GitIgnoreMatcher();
        matcher.Add(string.Empty, "out/\n");

        Assert.True(matcher.IsIgnored(@"src\out\a.txt", false));
        Assert.True(matcher.IsIgnored("./out", true));
        Assert.False(matcher.IsIgnored(string.Empty, true));
    }

    [Fact]
    public void ForFileSource_ReadsRootNestedAndInfoExclude()
    {
        var source = new InMemoryCodebaseFileSource(new Dictionary<string, string>
        {
            [".gitignore"] = "*.log\n",
            ["web/.gitignore"] = "dist-local/\n",
            [".git/info/exclude"] = "secret.txt\n",
        });

        var matcher = GitIgnoreMatcher.ForFileSource(InMemoryCodebaseFileSource.Root, source);

        Assert.True(matcher.IsIgnored("a.log", false));
        Assert.True(matcher.IsIgnored("web/dist-local", true));
        Assert.False(matcher.IsIgnored("dist-local", true));
        Assert.True(matcher.IsIgnored("secret.txt", false));
    }
}
