using System;
using System.IO;
using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Shared helpers for the P6 draw.io conversion tests.</summary>
internal static class DrawioConversionTestHelper
{
    /// <summary>Exports the first diagram of a Mermaid file and asserts success.</summary>
    public static DrawioExportResult ExportOk(string mermaid, DrawioExportOptions? options = null)
    {
        var result = MermaidToDrawioConverter.Convert(mermaid, false, 0, options);
        Assert.True(result.Success, result.Error);
        return result;
    }

    /// <summary>The single page of an export, read back through <see cref="DrawioXmlReader"/> (what draw.io would see).</summary>
    public static DrawioPage Page(DrawioExportResult result)
    {
        var read = DrawioXmlReader.Read(result.Xml);
        Assert.True(read.Success, read.Error);
        return read.Document!.Pages.Single();
    }

    public static DrawioPage ExportPage(string mermaid, DrawioExportOptions? options = null) => Page(ExportOk(mermaid, options));

    /// <summary>The cell whose <c>mdd-id</c> is <paramref name="mermaidId"/> (non-edge).</summary>
    public static DrawioCell Cell(DrawioPage page, string mermaidId) =>
        page.Cells.Single(c => !c.IsEdge && c.GetAttribute(DrawioRoundTripMetadata.IdAttribute) == mermaidId);

    public static DrawioCell[] CellsOfKind(DrawioPage page, string kind) =>
        page.Cells.Where(c => c.GetAttribute(DrawioRoundTripMetadata.KindAttribute) == kind).ToArray();

    /// <summary>Regenerates Mermaid from exported XML, ignoring the round-trip source.</summary>
    public static DrawioImportResult Regenerate(string xml)
    {
        var result = DrawioToMermaidConverter.Convert(xml, new DrawioImportOptions { IgnoreRoundTripSource = true });
        Assert.True(result.Success, result.Error);
        return result;
    }

    /// <summary>Serializes a hand-built page.</summary>
    public static string Xml(DrawioPage page) => DrawioXmlWriter.Write(page);

    /// <summary>A page with root/layer plus the given cells.</summary>
    public static DrawioPage NewPage(params DrawioCell[] cells)
    {
        var page = DrawioPage.CreateEmpty("p1", "Page-1");
        page.Cells.AddRange(cells);
        return page;
    }

    public static DrawioCell Vertex(string id, string label, string style, double x = 0, double y = 0, double w = 80, double h = 40, string parent = "1") =>
        new(id) { IsVertex = true, Value = label, Style = DrawioStyle.Parse(style), ParentId = parent, Geometry = new DrawioGeometry { X = x, Y = y, Width = w, Height = h } };

    public static DrawioCell Edge(string id, string? source, string? target, string style = "endArrow=classic;html=1;", string label = "") =>
        new(id) { IsEdge = true, SourceId = source, TargetId = target, Value = label, Style = DrawioStyle.Parse(style), ParentId = "1", Geometry = new DrawioGeometry { Relative = true } };

    /// <summary>Parses a regenerated flowchart with the app's own parser (validity check).</summary>
    public static FlowchartModel ParseFlowchart(string mermaid)
    {
        var lines = MarkdownFenceScanner.SplitLines(mermaid);
        var block = MermaidElementLocator.EnumerateBlocks(mermaid, false).Single();
        var model = FlowchartStatementParser.Parse(lines, block);
        Assert.NotNull(model);
        return model!;
    }

    /// <summary>Finds a repository file by walking up from the test output folder (null when absent).</summary>
    public static string? FindRepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return null;
    }
}
