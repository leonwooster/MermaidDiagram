using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for the v1.5.0 cross-file Diagram Index: Mermaid block discovery, type detection, title
/// precedence, filtering / counting, and file handling (large files, unsaved text, cancellation).
/// </summary>
public sealed class MermaidDiagramIndexServiceTests : IDisposable
{
    private readonly string _root;

    public MermaidDiagramIndexServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "MermaidDiagramIndexTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private string Write(string relative, string content)
    {
        var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static IReadOnlyList<DiagramIndexEntry> Index(string text, string name = "doc.md") =>
        MermaidDiagramIndexService.IndexText(new WorkspaceFile("/ws/docs/" + name, "docs/" + name), text);

    // ---------- Type detection ----------

    [Theory]
    [InlineData("graph TD\nA-->B", "flowchart")]
    [InlineData("graph LR;\nA-->B", "flowchart")]
    [InlineData("graph", "flowchart")]
    [InlineData("flowchart TB\nA", "flowchart")]
    [InlineData("flowchart-elk TD", "flowchart")]
    [InlineData("sequenceDiagram\nA->>B: hi", "sequence")]
    [InlineData("classDiagram\nclass A", "class")]
    [InlineData("classDiagram-v2", "class")]
    [InlineData("stateDiagram\n[*] --> A", "state")]
    [InlineData("stateDiagram-v2", "state")]
    [InlineData("erDiagram\nA ||--o{ B : has", "er")]
    [InlineData("gantt\ntitle X", "gantt")]
    [InlineData("pie title Pets\n\"Dogs\" : 3", "pie")]
    [InlineData("mindmap\n  root", "mindmap")]
    [InlineData("journey\ntitle Day", "journey")]
    [InlineData("gitGraph\ncommit", "git")]
    [InlineData("gitGraph:\ncommit", "git")]
    [InlineData("timeline\ntitle T", "timeline")]
    [InlineData("quadrantChart", "quadrant")]
    [InlineData("requirementDiagram", "requirement")]
    [InlineData("C4Context\ntitle Sys", "c4")]
    [InlineData("C4Container", "c4")]
    [InlineData("C4Deployment", "c4")]
    [InlineData("sankey-beta\na,b,1", "sankey")]
    [InlineData("sankey", "sankey")]
    [InlineData("xychart-beta", "xychart")]
    [InlineData("xychart", "xychart")]
    [InlineData("block-beta\ncolumns 3", "block")]
    [InlineData("block", "block")]
    [InlineData("packet-beta", "packet")]
    [InlineData("packet", "packet")]
    [InlineData("architecture-beta", "architecture")]
    [InlineData("architecture", "architecture")]
    [InlineData("kanban\n  Todo", "kanban")]
    [InlineData("radar-beta", "radar")]
    [InlineData("radar", "radar")]
    [InlineData("zenuml", "diagram")]
    [InlineData("C4", "diagram")]
    [InlineData("graphs TD", "diagram")]
    [InlineData("", "diagram")]
    public void DetectDiagramType_KeywordTable(string code, string expected)
    {
        Assert.Equal(expected, MermaidDiagramIndexService.DetectDiagramType(code));
    }

    [Fact]
    public void DetectDiagramType_SkipsBlankLinesCommentsDirectivesAndFrontMatter()
    {
        var code = "\n\n---\ntitle: Flow\nconfig:\n  theme: forest\n---\n%% a comment\n%%{init: {'theme':'dark'}}%%\n\n   sequenceDiagram\n";
        Assert.Equal("sequence", MermaidDiagramIndexService.DetectDiagramType(code));
    }

    [Fact]
    public void DetectDiagramType_HandlesCrLf()
    {
        Assert.Equal("state", MermaidDiagramIndexService.DetectDiagramType("%% c\r\nstateDiagram-v2\r\n[*] --> A"));
    }

    // ---------- Blocks ----------

    [Fact]
    public void IndexText_Markdown_FindsMermaidFencesWithOneBasedLines()
    {
        var text = "# Arch\n\n```mermaid\ngraph TD\nA-->B\n```\n\ntext\n\n```js\nconsole.log(1)\n```\n\n~~~mermaid\nsequenceDiagram\nA->>B: x\n~~~\n";
        var entries = Index(text);

        Assert.Equal(2, entries.Count);
        Assert.Equal((3, 1, "flowchart"), (entries[0].Line, entries[0].Ordinal, entries[0].Type));
        Assert.Equal((14, 2, "sequence"), (entries[1].Line, entries[1].Ordinal, entries[1].Type));
        Assert.All(entries, e => Assert.Equal("docs/doc.md", e.RelativePath));
        Assert.Equal("docs/doc.md:14", entries[1].Location);
    }

    [Fact]
    public void IndexText_MermaidFenceNestedInLongerFence_IsIgnored()
    {
        var text = "````markdown\n```mermaid\ngraph TD\n```\n````\n\n```Mermaid\npie\n```";
        var entry = Assert.Single(Index(text));
        Assert.Equal(7, entry.Line);
        Assert.Equal("pie", entry.Type);
    }

    [Fact]
    public void IndexText_ClosingFenceMustMatchCharacterAndLength()
    {
        // ~~~ doesn't close a ```` fence and ``` is too short: the block runs to the end
        var text = "````mermaid\ngraph TD\n~~~\n```\nA-->B";
        var entry = Assert.Single(Index(text));
        Assert.Equal(1, entry.Line);
    }

    [Fact]
    public void IndexText_EmptyMermaidBlocks_AreSkipped()
    {
        var entries = Index("```mermaid\n\n```\n\n```mermaid\nflowchart LR\n```");
        var entry = Assert.Single(entries);
        Assert.Equal(1, entry.Ordinal);
        Assert.Equal(5, entry.Line);
    }

    [Fact]
    public void IndexText_MmdFile_IsOneDiagramAtLineOne()
    {
        var entry = Assert.Single(Index("%% header\nclassDiagram\nclass A", "model.mmd"));
        Assert.Equal((1, 1, "class"), (entry.Line, entry.Ordinal, entry.Type));
        Assert.Equal("model.mmd #1", entry.Title);
        Assert.Null(entry.Heading);
        Assert.Single(Index("graph TD", "x.mermaid"));
        Assert.Empty(Index("  \n", "blank.mmd"));
    }

    [Fact]
    public void IndexText_MmdFile_UsesFrontMatterTitle()
    {
        var entry = Assert.Single(Index("---\ntitle: Data model\n---\nerDiagram\nA ||--o{ B : has", "er.mmd"));
        Assert.Equal("Data model", entry.Title);
        Assert.Equal("er", entry.Type);
    }

    // ---------- Titles ----------

    [Fact]
    public void Title_FrontMatterWinsOverTitleStatementAndHeading()
    {
        var text = "## Heading\n```mermaid\n---\ntitle: \"Checkout flow\"\n---\ngantt\ntitle Gantt title\n```";
        var entry = Assert.Single(Index(text));
        Assert.Equal("Checkout flow", entry.Title);
        Assert.Equal("Heading", entry.Heading);
    }

    [Fact]
    public void Title_TitleStatementWinsOverHeading()
    {
        var entry = Assert.Single(Index("# Plans\n```mermaid\ngantt\n    title Release plan\n    dateFormat YYYY-MM-DD\n```"));
        Assert.Equal("Release plan", entry.Title);
        Assert.Equal("Plans", entry.Heading);
    }

    [Fact]
    public void Title_InlinePieTitle()
    {
        var entry = Assert.Single(Index("```mermaid\npie showData title Key elements\n\"A\" : 1\n```"));
        Assert.Equal("Key elements", entry.Title);
    }

    [Fact]
    public void Title_QuotedXyChartTitle()
    {
        var entry = Assert.Single(Index("```mermaid\nxychart-beta\n    title \"Sales Revenue\"\n```"));
        Assert.Equal("Sales Revenue", entry.Title);
    }

    [Fact]
    public void Title_NearestPrecedingHeading_HeadingDetailNullWhenSame()
    {
        var text = "# Top\n\n## Login handshake ##\n\nSome text.\n\n```mermaid\nsequenceDiagram\nA->>B: x\n```";
        var entry = Assert.Single(Index(text));
        Assert.Equal("Login handshake", entry.Title);
        Assert.Null(entry.Heading);
    }

    [Fact]
    public void Title_HeadingInsideCodeFence_IsIgnored()
    {
        var text = "# Real\n```bash\n# not a heading\n```\n```mermaid\ngraph TD\n```";
        Assert.Equal("Real", Assert.Single(Index(text)).Title);
    }

    [Fact]
    public void Title_HashtagWithoutSpace_IsNotAHeading()
    {
        var text = "#tag\n```mermaid\ngraph TD\n```";
        Assert.Equal("doc.md #1", Assert.Single(Index(text)).Title);
    }

    [Fact]
    public void Title_FallsBackToFileNameAndOrdinal()
    {
        var entries = Index("```mermaid\ngraph TD\n```\n```mermaid\npie\n```", "notes.md");
        Assert.Equal(new[] { "notes.md #1", "notes.md #2" }, entries.Select(e => e.Title).ToArray());
        Assert.All(entries, e => Assert.Null(e.Heading));
    }

    [Fact]
    public void Title_AccTitleIsNotATitleStatement()
    {
        var entry = Assert.Single(Index("# H\n```mermaid\nflowchart LR\naccTitle: Accessible\nA-->B\n```"));
        Assert.Equal("H", entry.Title);
    }

    // ---------- Index (files) ----------

    [Fact]
    public void Index_ScansFiles_SkipsLargeAndMissing_UsesOverrides()
    {
        var a = Write("a.md", "```mermaid\ngraph TD\n```");
        Write("b.mmd", "sequenceDiagram");
        Write("big.md", "```mermaid\ngraph TD\n```" + new string(' ', 5000));
        Write("plain.md", "# no diagrams");
        var files = WorkspaceIndexService.IndexFiles(_root).ToList();
        files.Add(new WorkspaceFile(Path.Combine(_root, "gone.md"), "gone.md"));

        var outcome = MermaidDiagramIndexService.Index(files,
            readFile: f => f.FullPath == a ? "```mermaid\npie\n```\n```mermaid\nmindmap\n```" : null,
            maxFileBytes: 1000);

        Assert.Equal(1, outcome.SkippedLargeFiles);
        Assert.Equal(3, outcome.FilesScanned);
        Assert.Equal(2, outcome.FilesWithDiagrams);
        Assert.Equal(new[] { ("a.md", "pie"), ("a.md", "mindmap"), ("b.mmd", "sequence") },
            outcome.Entries.Select(e => (e.RelativePath, e.Type)).ToArray());
    }

    [Fact]
    public void Index_OverriddenTextOverLimit_IsSkipped()
    {
        var files = new[] { new WorkspaceFile("/v/a.md", "a.md") };
        var outcome = MermaidDiagramIndexService.Index(files, _ => new string('x', 20), maxFileBytes: 10);
        Assert.Equal(1, outcome.SkippedLargeFiles);
        Assert.Empty(outcome.Entries);
    }

    [Fact]
    public void Index_HonoursCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => MermaidDiagramIndexService.Index(
            new[] { new WorkspaceFile("/v/a.md", "a.md") }, _ => "x", cancellationToken: cts.Token));
    }

    // ---------- Filter / counts ----------

    private static readonly DiagramIndexEntry[] Sample =
    {
        new("/w/docs/arch.md", "docs/arch.md", 14, 1, "flowchart", "Checkout flow", "Architecture"),
        new("/w/auth/login.md", "auth/login.md", 3, 1, "sequence", "Login handshake", null),
        new("/w/docs/arch.md", "docs/arch.md", 40, 2, "flowchart", "Payments", null),
        new("/w/model.mmd", "model.mmd", 1, 1, "class", "model.mmd #1", null)
    };

    [Theory]
    [InlineData("", null, 4)]
    [InlineData("  ", "", 4)]
    [InlineData("checkout", null, 1)]
    [InlineData("ARCHITECTURE", null, 1)]
    [InlineData("sequence", null, 1)]
    [InlineData("docs/", null, 2)]
    [InlineData("", "flowchart", 2)]
    [InlineData("pay", "flowchart", 1)]
    [InlineData("pay", "sequence", 0)]
    [InlineData("", "FLOWCHART", 2)]
    public void Filter_SubstringAndType(string query, string? type, int expected)
    {
        Assert.Equal(expected, MermaidDiagramIndexService.Filter(Sample, query, type).Count);
    }

    [Fact]
    public void CountByType_MostCommonFirst_TiesAlphabetical()
    {
        var counts = MermaidDiagramIndexService.CountByType(Sample);
        Assert.Equal(new[] { new DiagramTypeCount("flowchart", 2), new DiagramTypeCount("class", 1), new DiagramTypeCount("sequence", 1) }, counts);
        Assert.Empty(MermaidDiagramIndexService.CountByType(Array.Empty<DiagramIndexEntry>()));
    }
}
