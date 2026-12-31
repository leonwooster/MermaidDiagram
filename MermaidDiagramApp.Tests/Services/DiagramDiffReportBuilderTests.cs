using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Diagram History "Export Diff HTML": script-free, CSP-locked, everything encoded.</summary>
public class DiagramDiffReportBuilderTests
{
    private const string Before = "graph TD\n  A[Start] --> B\n  B --> C\n";
    private const string After = "graph TD\n  A[Begin] --> B\n  B --> D\n";
    private const string Svg = "<svg viewBox=\"0 0 10 10\"><g class=\"node mdd-diff-added\"><rect width=\"5\" height=\"5\"/></g></svg>";
    private static readonly DateTimeOffset Generated = new(2026, 12, 31, 9, 5, 0, TimeSpan.Zero);

    private static DiagramDiffReportInput Input(DiagramDiffResult diff, string? beforeSvg = Svg, string? afterSvg = Svg, bool dark = false,
        string name = "flow.md") =>
        new(name, "abc1234 (2026-12-01)", "Working tree", diff, beforeSvg, afterSvg, dark, Generated);

    [Fact]
    public void Report_HasCspAndNoScript()
    {
        var html = DiagramDiffReportBuilder.Build(Input(MermaidDiagramDiffService.Compare(Before, After),
            beforeSvg: "<svg><script>alert(1)</script><g onclick=\"x()\"></g></svg>"));

        Assert.Contains("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; img-src data:\">", html);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", html, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("<!DOCTYPE html>", html);
    }

    [Fact]
    public void Report_HeaderBadgesFiguresAndTable()
    {
        var html = DiagramDiffReportBuilder.Build(Input(MermaidDiagramDiffService.Compare(Before, After)));

        Assert.Contains("<h1>flow.md</h1>", html);
        Assert.Contains("abc1234 (2026-12-01) → Working tree", html);
        Assert.Contains("2026-12-31 09:05", html);
        Assert.Contains("+1 node, +1 edge", html);
        Assert.Contains("−1 node, −1 edge", html);
        Assert.Contains("~1 node", html);
        Assert.Contains("mdd-diff-added", html); // SVG classes kept
        Assert.Equal(2, CountOf(html, "<figure"));
        Assert.Contains("<th>Kind</th><th>Element</th><th>Detail</th><th>Before</th><th>After</th>", html);
        Assert.Contains("Node A", html);
        Assert.Contains("<td>label</td>", html);
        Assert.Contains("Edge B → C", html);
        Assert.DoesNotContain("Node B<", html); // unchanged rows are omitted
    }

    [Fact]
    public void Report_DefinesDiffTokensInRoot_ForBothThemes()
    {
        var diff = MermaidDiagramDiffService.Compare(Before, After);
        var light = DiagramDiffReportBuilder.Build(Input(diff));
        var dark = DiagramDiffReportBuilder.Build(Input(diff, dark: true));

        Assert.Contains("--mdd-diff-added: #1a7f37", light);
        Assert.Contains("--mdd-diff-added: #3fb950", dark);
        Assert.Contains("--mdd-diff-removed-fill", dark);
        Assert.Contains("class=\"dark-theme\"", dark);
    }

    [Fact]
    public void Report_EncodesAllText()
    {
        var before = "graph TD\n  A[\"<b>x</b>\"] --> B\n";
        var after = "graph TD\n  A[\"<i>y</i>\"] --> B\n";
        var diff = MermaidDiagramDiffService.Compare(before, after);
        var html = DiagramDiffReportBuilder.Build(new DiagramDiffReportInput("<img src=x onerror=alert(1)>.md", "<b>old</b>", "new & \"after\"", diff,
            null, null, false, Generated));

        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("<b>", html);
        Assert.DoesNotContain("<i>", html);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt;.md", html);
        Assert.Contains("new &amp; &quot;after&quot;", html);
        Assert.Contains("&lt;b&gt;x&lt;/b&gt;", html);
    }

    [Fact]
    public void NullSvg_ShowsNotRenderedAndEscapedSource()
    {
        var diff = MermaidDiagramDiffService.Compare("graph TD\n  A[\"</pre><script>\"] --> B\n", After);
        var html = DiagramDiffReportBuilder.Build(Input(diff, beforeSvg: null, afterSvg: "not svg"));

        Assert.Equal(2, CountOf(html, "Not rendered"));
        Assert.Contains("<pre class=\"rpt-source\">graph TD\n  A[&quot;&lt;/pre&gt;&lt;script&gt;&quot;] --&gt; B</pre>", html);
        Assert.Contains("<pre class=\"rpt-source\">graph TD\n  A[Begin] --&gt; B\n  B --&gt; D</pre>", html);
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public void NonStructural_EmbedsTextDiff()
    {
        var diff = MermaidDiagramDiffService.Compare("pie\n  \"Cats\" : 3\n", "pie\n  \"Cats\" : 5\n");
        var html = DiagramDiffReportBuilder.Build(Input(diff));

        Assert.Contains("Visual highlights aren&#39;t available for pie diagrams. Showing a text diff.", html);
        Assert.Contains("diff-table side-by-side", html);
        Assert.Contains("+1 / −1 lines", html);
        Assert.DoesNotContain("<th>Kind</th>", html);
        Assert.Equal(1, CountOf(html, "<html"));
        Assert.Equal(1, CountOf(html, "<body"));
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public void NoChanges_ShowsNeutralBadge()
    {
        var diff = MermaidDiagramDiffService.Compare(Before, Before);
        var html = DiagramDiffReportBuilder.Build(Input(diff));

        Assert.Contains("rpt-badge-neutral\">No diagram changes<", html);
        Assert.DoesNotContain("<table", html);
    }

    [Fact]
    public void DuplicateEdgeOccurrences_AreNumbered()
    {
        var diff = MermaidDiagramDiffService.Compare("graph TD\n  A --> B\n", "graph TD\n  A --> B\n  A --> B\n");
        Assert.Contains("Edge A → B (#2)", DiagramDiffReportBuilder.Build(Input(diff)));
    }

    [Fact]
    public void BlankLabels_GetDefaults_AndNullInputThrows()
    {
        var diff = MermaidDiagramDiffService.Compare(Before, After);
        var html = DiagramDiffReportBuilder.Build(new DiagramDiffReportInput("", "", " ", diff, Svg, Svg));
        Assert.Contains("<h1>Untitled</h1>", html);
        Assert.Contains("Before → After", html);
        Assert.Throws<ArgumentNullException>(() => DiagramDiffReportBuilder.Build(null!));
    }

    private static int CountOf(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal)) count++;
        return count;
    }
}
