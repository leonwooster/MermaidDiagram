using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary><see cref="SubDiagramNavigationService.DeriveTitle"/> precedence and cleanup, and <see cref="SubDiagramNavigationService.Slugify"/>.</summary>
public class SubDiagramTitleAndSlugTests
{
    private static readonly SubDiagramNavigationService Service = new(new CrossFileLinkResolverService(_ => true, _ => null));

    private static string Title(string? text, bool isMarkdown = false, int index = 0, string? file = "/ws/sys/payments.mmd") =>
        Service.DeriveTitle(text, isMarkdown, index, file);

    #region DeriveTitle

    [Fact]
    public void FrontMatterTitle_Wins()
    {
        var text = "---\ntitle: System Overview\n---\n%% title: Comment\nflowchart LR\n  title Statement\n  A-->B\n";
        Assert.Equal("System Overview", Title(text));
    }

    [Theory]
    [InlineData("title: \"Quoted: yes\"", "Quoted: yes")]
    [InlineData("title: 'Single'", "Single")]
    [InlineData("title: Plain # comment", "Plain")]
    [InlineData("title:    spaced   out   ", "spaced out")]
    public void FrontMatterTitle_Forms(string line, string expected)
    {
        Assert.Equal(expected, Title("---\n" + line + "\n---\nflowchart LR\n  A-->B\n"));
    }

    [Fact]
    public void NestedFrontMatterTitle_IsIgnored()
    {
        Assert.Equal("payments", Title("---\nconfig:\n  title: nested\n---\nflowchart LR\n  A-->B\n"));
    }

    [Fact]
    public void CommentTitle_IsSecond()
    {
        Assert.Equal("From Comment", Title("%% title: From Comment\nflowchart LR\n  A-->B\n"));
    }

    [Theory]
    [InlineData("gantt\n  title Release Plan\n  section A\n", "Release Plan")]
    [InlineData("pie title Pets adopted\n  \"Dogs\" : 3\n", "Pets adopted")]
    [InlineData("journey\n  title: My day\n", "My day")]
    public void TitleStatement_IsThird(string text, string expected)
    {
        Assert.Equal(expected, Title(text));
    }

    [Fact]
    public void AccTitle_IsExcluded()
    {
        Assert.Equal("payments", Title("flowchart LR\n  accTitle: Accessible\n  A-->B\n"));
    }

    [Theory]
    [InlineData("/ws/sys/payments.mmd", "payments")]
    [InlineData("C:\\ws\\Ledger Flow.mermaid", "Ledger Flow")]
    [InlineData("notes.md", "notes")]
    public void FileName_IsFourth(string file, string expected)
    {
        Assert.Equal(expected, Title("flowchart LR\n  A-->B\n", file: file));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NoTitleAndNoFile_IsUntitled(string? file)
    {
        Assert.Equal("Untitled diagram", Title("flowchart LR\n  A-->B\n", file: file));
        Assert.Equal("Untitled diagram", Title(null, file: file));
    }

    [Fact]
    public void Markdown_UsesRequestedBlock()
    {
        var text = "# Doc\n```mermaid\n---\ntitle: First\n---\nflowchart LR\n  A-->B\n```\n```mermaid\n---\ntitle: Second\n---\nflowchart LR\n  C-->D\n```\n";
        Assert.Equal("First", Title(text, isMarkdown: true, index: 0));
        Assert.Equal("Second", Title(text, isMarkdown: true, index: 1));
        Assert.Equal("payments", Title(text, isMarkdown: true, index: 5));
    }

    [Fact]
    public void LongTitle_IsCutTo120_AndSingleLine()
    {
        var long1 = Title("---\ntitle: " + new string('x', 200) + "\n---\nflowchart LR\n  A-->B\n");
        Assert.Equal(120, long1.Length);
        var tabs = Title("%% title: a\tb\nflowchart LR\n  A-->B\n");
        Assert.Equal("a b", tabs);
    }

    #endregion

    #region Slugify

    [Theory]
    [InlineData("Payments Service", "payments-service")]
    [InlineData("  --Hello,   World!--  ", "hello-world")]
    [InlineData("Café Déjà Vu", "cafe-deja-vu")]
    [InlineData("API v2.1 (beta)", "api-v2-1-beta")]
    [InlineData("UPPER_snake_Case", "upper-snake-case")]
    [InlineData("日本語", "diagram")]
    [InlineData("", "diagram")]
    [InlineData(null, "diagram")]
    [InlineData("!!!", "diagram")]
    [InlineData("a/b\\c:d", "a-b-c-d")]
    public void Slugify_Rules(string? title, string expected)
    {
        Assert.Equal(expected, SubDiagramNavigationService.Slugify(title));
    }

    [Fact]
    public void Slugify_IsCappedAtSixty_WithoutTrailingDash()
    {
        var slug = SubDiagramNavigationService.Slugify(new string('a', 59) + " bbbbbb");
        Assert.True(slug.Length <= 60);
        Assert.False(slug.EndsWith('-'));
        Assert.Equal(new string('a', 59), slug);
        Assert.Equal(60, SubDiagramNavigationService.Slugify(new string('z', 100)).Length);
    }

    [Fact]
    public void Slugify_OutputIsAValidFileName()
    {
        foreach (var title in new[] { "CON", "a:b", "  x  ", "Ünïcödé" })
        {
            var slug = SubDiagramNavigationService.Slugify(title);
            Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*$", slug);
        }
    }

    #endregion
}
