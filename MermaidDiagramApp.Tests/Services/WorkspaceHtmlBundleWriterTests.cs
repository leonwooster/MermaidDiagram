using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 §3.4 HTML bundle pages: CSP literal, no inline script, shared assets, link rewriting and broken-link marking.</summary>
public class WorkspaceHtmlBundleWriterTests
{
    private static (WorkspaceLinkGraph Graph, Dictionary<string, string> Pages) Setup(V210TempWorkspace ws)
    {
        var graph = ws.Build();
        var plan = WorkspaceExportPlanner.Plan(graph, new WorkspaceExportRequest(ws.Root, ws.Path_("../out-" + Path.GetFileName(ws.Root)), WorkspaceExportFormats.HtmlBundle), File.ReadAllText);
        return (graph, plan.HtmlPaths.ToDictionary(p => p.Key, p => p.Value));
    }

    [Fact]
    public void Csp_IsTheStrictLiteral()
    {
        Assert.Equal("default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:", WorkspaceHtmlBundleWriter.ContentSecurityPolicy);
    }

    [Fact]
    public void Page_HasCsp_SharedAssets_AndNoInlineScript()
    {
        using var ws = new V210TempWorkspace();
        var text = "# Title\n\n```mermaid\ngraph TD\nA-->B\n```\n";
        ws.Write("docs/deep/a.md", text);
        var (graph, pages) = Setup(ws);
        var html = WorkspaceHtmlBundleWriter.RenderDocument(graph, "docs/deep/a.md", text, pages, "Title");

        Assert.Contains("<meta http-equiv=\"Content-Security-Policy\" content=\"" + WorkspaceHtmlBundleWriter.ContentSecurityPolicy.Replace("'", "'") + "\">", html);
        Assert.Contains("<script src=\"../../assets/mermaid.min.js\"></script>", html);
        Assert.Contains("<script src=\"../../assets/bundle.js\"></script>", html);
        Assert.Contains("<a href=\"../../index.html\">Index</a>", html);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(html, "<script").Count);
        Assert.DoesNotMatch("<script>(?!</script>)", html);
        Assert.DoesNotContain("onclick", html);
        Assert.Contains("<pre class=\"mermaid\">graph TD\nA--&gt;B\n</pre>", html);
        Assert.Contains("<html lang=\"en\">", html);
    }

    [Fact]
    public void Links_AreRewritten()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("arch/payments.md", "# P\n\n```mermaid\n%% @id checkout-flow\ngraph TD\nA\n```\n");
        ws.Write("flows/order.mmd", "graph TD\nA\n");
        var text = "# Index\n\n[pay](arch/payments.md#checkout-flow) [order](flows/order.mmd) [[payments#checkout-flow|Checkout]] " +
                   "[ext](https://example.com/x) [top](#index) [gone](missing.md) [[nobody]] [js](javascript:alert(1))\n";
        ws.Write("index.md", text);
        var (graph, pages) = Setup(ws);
        var html = WorkspaceHtmlBundleWriter.RenderDocument(graph, "index.md", text, pages);

        Assert.Contains("<a href=\"arch/payments.html#checkout-flow\">pay</a>", html);
        Assert.Contains("<a href=\"flows/order.html\">order</a>", html);
        Assert.Contains("<a href=\"arch/payments.html#checkout-flow\">Checkout</a>", html);
        Assert.Contains("<a href=\"https://example.com/x\" rel=\"noopener noreferrer\">ext</a>", html);
        Assert.Contains("<a href=\"#index\">top</a>", html);
        Assert.Contains("class=\"mdd-broken-link\" title=\"File not found: missing.md\">gone</a>", html);
        Assert.Contains("class=\"mdd-broken-link\" title=\"File not found: nobody\">nobody</a>", html);
        Assert.Contains("class=\"mdd-broken-link\"", html);
        Assert.DoesNotContain("href=\"javascript:", html);
        Assert.DoesNotContain("wiki:", html);
    }

    [Fact]
    public void Links_FromASubfolderUseRelativeUrls()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("a/one.md", "# One\n");
        var text = "[[../../a/one]] [two](../two.md)\n";
        ws.Write("b/sub/x.md", text);
        ws.Write("b/two.md", "# Two\n");
        var (graph, pages) = Setup(ws);
        var html = WorkspaceHtmlBundleWriter.RenderDocument(graph, "b/sub/x.md", text, pages);
        Assert.Contains("href=\"../../a/one.html\"", html);
        Assert.Contains("href=\"../two.html\"", html);
    }

    [Fact]
    public void RawHtmlIsNotPassedThrough()
    {
        using var ws = new V210TempWorkspace();
        var text = "<script>alert(1)</script>\n\nhello";
        ws.Write("a.md", text);
        var (graph, pages) = Setup(ws);
        var html = WorkspaceHtmlBundleWriter.RenderDocument(graph, "a.md", text, pages);
        Assert.DoesNotContain("<script>alert", html);
    }

    [Fact]
    public void MermaidFile_IsOneEscapedBlock()
    {
        using var ws = new V210TempWorkspace();
        var text = "graph TD\nA[\"<b>x</b>\"]-->B\n";
        ws.Write("flow.mmd", text);
        var (graph, pages) = Setup(ws);
        var html = WorkspaceHtmlBundleWriter.RenderDocument(graph, "flow.mmd", text, pages);
        Assert.Contains("<pre class=\"mermaid\">graph TD\nA[&quot;&lt;b&gt;x&lt;/b&gt;&quot;]--&gt;B\n</pre>", html);
    }

    [Fact]
    public void WikiLinksInCodeStayLiteral()
    {
        var replaced = WorkspaceHtmlBundleWriter.ReplaceWikiLinks("`[[a]]` and [[b|B*]] [[c#d]]\n```\n[[e]]\n```");
        Assert.Equal("`[[a]]` and [B\\*](<wiki:b>) [c › d](<wiki:c%23d>)\n```\n[[e]]\n```", replaced);
    }

    [Fact]
    public void Index_ListsDocumentsAndProblems()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("docs/a.md", "# Alpha\n[x](gone.md)\n");
        var (graph, pages) = Setup(ws);
        var html = WorkspaceHtmlBundleWriter.RenderIndex(graph, pages);
        Assert.Contains("<a href=\"docs/a.html\">Alpha</a>", html);
        Assert.Contains("LINK001 docs/a.md:2", html);
        Assert.Contains(WorkspaceHtmlBundleWriter.ContentSecurityPolicy, html);
        Assert.Contains("<script src=\"assets/bundle.js\"></script>", html);
    }

    [Theory]
    [InlineData("a.html", "b.html", "b.html")]
    [InlineData("x/a.html", "b.html", "../b.html")]
    [InlineData("x/a.html", "x/y/b.html", "y/b.html")]
    [InlineData("x/y/a.html", "z/b c.html", "../../z/b%20c.html")]
    public void RelativeUrl(string from, string to, string expected) => Assert.Equal(expected, WorkspaceHtmlBundleWriter.RelativeUrl(from, to));

    [Fact]
    public void BundleScript_UsesStrictSecurityAndNoNetwork()
    {
        Assert.Contains("securityLevel: 'strict'", WorkspaceHtmlBundleWriter.BundleScript);
        Assert.DoesNotContain("http", WorkspaceHtmlBundleWriter.BundleScript);
        Assert.DoesNotContain("eval", WorkspaceHtmlBundleWriter.BundleScript);
    }
}
