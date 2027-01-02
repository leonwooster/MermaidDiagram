using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 §3.4 workspace export planning: output mapping, collisions, IsUnder guard, diagrams-only and the output-folder exclusion.</summary>
public class WorkspaceExportPlannerTests
{
    private const string TwoDiagrams = "# Doc\n\n```mermaid\ngraph TD\nA-->B\n```\n\n```mermaid\nsequenceDiagram\nA->>B: hi\n```\n";

    private static (WorkspaceLinkGraph Graph, WorkspaceExportPlan Plan) PlanFor(V210TempWorkspace ws, WorkspaceExportFormats formats, bool diagramsOnly = false, string? output = null)
    {
        var graph = ws.Build();
        var request = new WorkspaceExportRequest(ws.Root, output ?? Path.Combine(Path.GetTempPath(), "mdd-out-" + Guid.NewGuid().ToString("N")), formats, diagramsOnly);
        return (graph, WorkspaceExportPlanner.Plan(graph, request, File.ReadAllText));
    }

    [Fact]
    public void Svg_MarkdownGetsDiagramSuffix_MermaidFileKeepsStem()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("a/b.md", TwoDiagrams);
        ws.Write("c.mmd", "graph TD\nX\n");
        var (_, plan) = PlanFor(ws, WorkspaceExportFormats.Svg | WorkspaceExportFormats.Png);

        Assert.Equal(new[] { "a/b-diagram-1.svg", "a/b-diagram-2.svg", "c.svg", "a/b-diagram-1.png", "a/b-diagram-2.png", "c.png" },
            plan.Tasks.Select(t => t.OutputRelativePath));
        var first = plan.Tasks[0];
        Assert.Equal(WorkspaceExportTaskKind.Svg, first.Kind);
        Assert.Equal(1, first.DiagramIndex);
        Assert.Equal("graph TD\nA-->B", first.MermaidCode);
        Assert.Equal("a/b-diagram-1.svg", plan.ImagePaths["a/b.md#diagram-1"]);
        Assert.Empty(plan.Rejected);
    }

    [Fact]
    public void Html_PerDocumentPlusAssetsAndIndex_InOrder()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("docs/readme.md", "# R\n");
        ws.Write("docs/flow.mmd", "graph TD\nA\n");
        var (_, plan) = PlanFor(ws, WorkspaceExportFormats.HtmlBundle | WorkspaceExportFormats.MarkdownIndex);

        Assert.Equal(new[]
        {
            WorkspaceHtmlBundleWriter.MermaidAssetPath, WorkspaceHtmlBundleWriter.BundleAssetPath,
            "docs/flow.html", "docs/readme.html", "index.html", "INDEX.md"
        }, plan.Tasks.Select(t => t.OutputRelativePath));
        Assert.Equal("docs/readme.html", plan.HtmlPaths["docs/readme.md"]);
    }

    [Fact]
    public void Collisions_GetTheSourceExtension()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("x.md", "# X\n");
        ws.Write("x.mmd", "graph TD\nA\n");
        var (_, plan) = PlanFor(ws, WorkspaceExportFormats.HtmlBundle);
        Assert.Equal("x.html", plan.HtmlPaths["x.md"]);
        Assert.Equal("x.mmd.html", plan.HtmlPaths["x.mmd"]);
    }

    [Fact]
    public void DiagramsOnly_SkipsProseDocuments()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("prose.md", "# Just text\n");
        ws.Write("diagram.md", TwoDiagrams);
        var (_, plan) = PlanFor(ws, WorkspaceExportFormats.HtmlBundle | WorkspaceExportFormats.Pptx, diagramsOnly: true);
        Assert.DoesNotContain(plan.Tasks, t => t.SourceRelativePath == "prose.md");
        Assert.Contains(plan.Tasks, t => t.OutputRelativePath == "diagram.pptx");
        Assert.Contains(plan.Tasks, t => t.OutputRelativePath == "diagram.html");
    }

    [Fact]
    public void Pptx_OnlyForDocumentsWithDiagrams()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("prose.md", "# Just text\n");
        ws.Write("diagram.md", TwoDiagrams);
        var (_, plan) = PlanFor(ws, WorkspaceExportFormats.Pptx);
        Assert.Equal(new[] { "diagram.pptx" }, plan.Tasks.Select(t => t.OutputRelativePath));
    }

    [Fact]
    public void OutputInsideTheWorkspace_IsNotExported()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("doc.md", "# D\n");
        ws.Write("site/doc.md", "# Old export copy\n");
        var (_, plan) = PlanFor(ws, WorkspaceExportFormats.HtmlBundle, output: ws.Path_("site"));
        Assert.DoesNotContain(plan.Tasks, t => t.SourceRelativePath == "site/doc.md");
        Assert.Contains(plan.Tasks, t => t.SourceRelativePath == "doc.md");
    }

    [Theory]
    [InlineData("a/b.svg", true)]
    [InlineData("../evil.svg", false)]
    [InlineData("a/../../evil.svg", false)]
    [InlineData("", false)]
    public void IsUnder_Guard(string relative, bool expected)
    {
        var root = Path.Combine(Path.GetTempPath(), "mdd-root");
        Assert.Equal(expected, WorkspaceExportPlanner.IsUnder(root, Path.Combine(root, relative)));
    }

    [Fact]
    public void IsUnder_SiblingWithSamePrefixIsOutside()
    {
        var root = Path.Combine(Path.GetTempPath(), "out");
        Assert.False(WorkspaceExportPlanner.IsUnder(root, Path.Combine(Path.GetTempPath(), "out-evil", "x.svg")));
        Assert.False(WorkspaceExportPlanner.IsUnder(root, root));
    }

    [Fact]
    public void UnreadableFile_IsRejectedAsSkipped()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("a.md", "# A\n");
        var graph = ws.Build();
        var plan = WorkspaceExportPlanner.Plan(graph, new WorkspaceExportRequest(ws.Root, ws.Path_("../out"), WorkspaceExportFormats.HtmlBundle), _ => null);
        var rejected = Assert.Single(plan.Rejected);
        Assert.True(rejected.Skipped);
        Assert.Equal("a.md", rejected.SourceRelativePath);
    }

    [Fact]
    public void NoFormats_NoTasks()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("a.md", TwoDiagrams);
        Assert.Empty(PlanFor(ws, WorkspaceExportFormats.None).Plan.Tasks);
    }
}
