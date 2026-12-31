using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Font Awesome syntax lint rules and the per-(code, version) result cache.
/// </summary>
public class MermaidLinterTests
{
    private static readonly Version Modern = new(10, 9, 0);
    private static readonly Version Legacy = new(9, 4, 3);

    [Fact]
    public void ModernMermaid_FlagsLegacyIconSyntax_AndFixesIt()
    {
        var linter = new MermaidLinter();
        const string code = "graph TD\n  A[fa(fa-home) Home] --> B";

        var issue = Assert.Single(linter.Lint(code, Modern));

        Assert.Contains("legacy Font Awesome", issue.Description);
        Assert.Equal("graph TD\n  A[`fa:fa-home` Home] --> B", issue.ProposeFix(code));
    }

    [Fact]
    public void LegacyMermaid_FlagsModernIconSyntax_AndFixesIt()
    {
        var linter = new MermaidLinter();
        const string code = "graph TD\n  A[`fa:fa-home` Home] --> B";

        var issue = Assert.Single(linter.Lint(code, Legacy));

        Assert.Contains("modern Font Awesome", issue.Description);
        Assert.Equal("graph TD\n  A[fa(home) Home] --> B", issue.ProposeFix(code));
    }

    [Fact]
    public void CleanCode_HasNoIssues()
    {
        var linter = new MermaidLinter();

        Assert.Empty(linter.Lint("graph TD\nA-->B", Modern));
        Assert.Empty(linter.Lint("graph TD\nA-->B", Legacy));
    }

    [Fact]
    public void RepeatedLint_ReturnsEquivalentIndependentLists()
    {
        var linter = new MermaidLinter();
        const string code = "graph TD\n  A[fa(fa-home)]";

        var first = linter.Lint(code, Modern);
        first.Clear(); // callers may mutate the returned list
        var second = linter.Lint(code, Modern);

        Assert.Single(second);
    }

    [Fact]
    public void CacheIsKeyedByVersion()
    {
        var linter = new MermaidLinter();
        const string code = "graph TD\n  A[fa(fa-home)]";

        Assert.Single(linter.Lint(code, Modern));
        Assert.Empty(linter.Lint(code, Legacy));
        Assert.Single(linter.Lint(code, Modern));
    }

    [Fact]
    public void CacheIsKeyedByContent()
    {
        var linter = new MermaidLinter();

        Assert.Single(linter.Lint("A[fa(fa-home)]", Modern));
        Assert.Empty(linter.Lint("A[Home]", Modern));
    }
}
