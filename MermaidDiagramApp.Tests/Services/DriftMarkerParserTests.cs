using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>DriftMarkerParser (§3.5.4): Markdown and .mmd markers, warnings, notes and source containment.</summary>
public sealed class DriftMarkerParserTests : IDisposable
{
    private const string Fence = "```";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mdd-v170-" + Guid.NewGuid());

    public DriftMarkerParserTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private static DriftMarkerParseResult ParseMd(string text) => DriftMarkerParser.Parse(text, "docs/a.md", isMarkdown: true);

    private static string Md(string marker, int blankLines = 0) =>
        "# Title\n\n" + marker + "\n" + string.Concat(Enumerable.Repeat("\n", blankLines)) + Fence + "mermaid\nclassDiagram\n  class c1[\"A\"]\n" + Fence + "\n";

    [Fact]
    public void MarkdownMarker_AppliesToTheNextFence()
    {
        var result = ParseMd(Md("<!-- mermaid-drift: source=../src mode=class -->"));
        var marker = Assert.Single(result.Markers);
        Assert.Equal("docs/a.md", marker.File);
        Assert.Equal(3, marker.Line);
        Assert.Equal(0, marker.DiagramIndex);
        Assert.Equal("../src", marker.Source);
        Assert.Equal(CodebaseDiagramMode.ClassDiagram, marker.Mode);
        Assert.Null(marker.MaxDepth);
        Assert.Null(marker.MaxNodes);
        Assert.Null(marker.IncludeExternal);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
        Assert.Empty(result.Notes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void UpToThreeBlankLines_AreAllowed(int blanks) =>
        Assert.Single(ParseMd(Md("<!-- mermaid-drift: source=src mode=er -->", blanks)).Markers);

    [Fact]
    public void FourBlankLines_IsAnError()
    {
        var result = ParseMd(Md("<!-- mermaid-drift: source=src mode=er -->", 4));
        Assert.Empty(result.Markers);
        Assert.Contains(result.Errors, e => e.Contains("isn't followed by a mermaid block"));
    }

    [Fact]
    public void TextBetweenMarkerAndFence_IsAnError()
    {
        var result = ParseMd("<!-- mermaid-drift: source=src -->\nSome prose\n" + Fence + "mermaid\nflowchart TD\nA\n" + Fence + "\n");
        Assert.Empty(result.Markers);
        Assert.Single(result.Errors);
    }

    [Fact]
    public void AllOptions_AreParsed()
    {
        var marker = Assert.Single(ParseMd(Md("<!-- mermaid-drift: source=src mode=dependency depth=4 maxNodes=80 external=true -->")).Markers);
        Assert.Equal(CodebaseDiagramMode.DependencyGraph, marker.Mode);
        Assert.Equal(4, marker.MaxDepth);
        Assert.Equal(80, marker.MaxNodes);
        Assert.True(marker.IncludeExternal);
    }

    [Fact]
    public void QuotedValues_AndCaseInsensitiveKeys()
    {
        var marker = Assert.Single(ParseMd(Md("<!-- Mermaid-Drift: SOURCE=\"my src/app\" Mode=\"folder\" External=false -->")).Markers);
        Assert.Equal("my src/app", marker.Source);
        Assert.Equal(CodebaseDiagramMode.FolderArchitecture, marker.Mode);
        Assert.False(marker.IncludeExternal);
    }

    [Fact]
    public void MissingMode_DefaultsToAuto() =>
        Assert.Equal(CodebaseDiagramMode.Auto, Assert.Single(ParseMd(Md("<!-- mermaid-drift: source=src -->")).Markers).Mode);

    [Fact]
    public void UnknownKey_IsAWarning_AndTheMarkerStillCounts()
    {
        var result = ParseMd(Md("<!-- mermaid-drift: source=src mode=class color=red -->"));
        Assert.Single(result.Markers);
        Assert.Contains(result.Warnings, w => w.Contains("unknown drift marker key 'color'"));
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void MissingSource_IsAnError()
    {
        var result = ParseMd(Md("<!-- mermaid-drift: mode=class -->"));
        Assert.Empty(result.Markers);
        Assert.Contains(result.Errors, e => e.Contains("needs source="));
    }

    [Theory]
    [InlineData("mode=uml", "unknown drift mode")]
    [InlineData("depth=0", "depth must be a positive number")]
    [InlineData("maxNodes=lots", "maxNodes must be a positive number")]
    [InlineData("external=maybe", "external must be true or false")]
    [InlineData("just words", "can't read the drift marker")]
    public void InvalidValues_AreErrors(string extra, string expected)
    {
        var result = ParseMd(Md("<!-- mermaid-drift: source=src " + extra + " -->"));
        Assert.Empty(result.Markers);
        Assert.Contains(result.Errors, e => e.Contains(expected) && e.StartsWith("docs/a.md:3:"));
    }

    [Fact]
    public void SecondDiagram_GetsIndexOne()
    {
        var text = Fence + "mermaid\nflowchart TD\nA\n" + Fence + "\n\n<!-- mermaid-drift: source=src mode=folder -->\n" + Fence + "mermaid\nflowchart TD\nroot[\"x\"]\n" + Fence + "\n";
        var marker = Assert.Single(ParseMd(text).Markers);
        Assert.Equal(1, marker.DiagramIndex);
        Assert.Equal(6, marker.Line);
    }

    [Fact]
    public void MarkerInsideACodeFence_IsIgnored()
    {
        var text = Fence + "text\n<!-- mermaid-drift: source=src -->\n" + Fence + "\n" + Fence + "mermaid\nflowchart TD\nA\n" + Fence + "\n";
        var result = ParseMd(text);
        Assert.Empty(result.Markers);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void TwoMarkersForOneDiagram_SecondIsWarned()
    {
        var text = "<!-- mermaid-drift: source=a -->\n<!-- mermaid-drift: source=b -->\n" + Fence + "mermaid\nflowchart TD\nA\n" + Fence + "\n";
        var result = ParseMd(text);
        // The first marker is followed by a non-blank line (the second marker), so only the second applies
        Assert.Equal("b", Assert.Single(result.Markers).Source);
        Assert.Single(result.Errors);
    }

    [Fact]
    public void MmdMarker_WithinFirstFiveLines()
    {
        var text = "%% Generated by MermaidDiagram from \"shop\" (Class Diagram, 7 files)\n%% mermaid-drift: source=../src mode=class\nclassDiagram\n  class c1[\"A\"]\n";
        var result = DriftMarkerParser.Parse(text, "diagrams/classes.mmd", isMarkdown: false);
        var marker = Assert.Single(result.Markers);
        Assert.Equal(2, marker.Line);
        Assert.Equal(0, marker.DiagramIndex);
        Assert.Empty(result.Notes);
    }

    [Fact]
    public void MmdMarker_AfterLineFive_IsIgnored()
    {
        var text = "classDiagram\n%% a\n%% b\n%% c\n%% d\n%% mermaid-drift: source=src mode=class\n  class c1[\"A\"]\n";
        Assert.Empty(DriftMarkerParser.Parse(text, "x.mmd", isMarkdown: false).Markers);
    }

    [Fact]
    public void GeneratedDiagramWithoutMarker_IsAnInformationalNote()
    {
        var text = "# Arch\n\n" + Fence + "mermaid\n%% Generated by MermaidDiagram from \"shop\" (Class Diagram, 7 files)\nclassDiagram\n  class c1[\"A\"]\n" + Fence + "\n";
        var result = ParseMd(text);
        Assert.Empty(result.Markers);
        Assert.Empty(result.Errors);
        var note = Assert.Single(result.Notes);
        Assert.Contains("Generated diagram without a drift marker; add <!-- mermaid-drift: source=… mode=… --> to check it in CI", note);
        Assert.StartsWith("docs/a.md:3:", note);
    }

    [Fact]
    public void GeneratedMmdWithoutMarker_IsANote() =>
        Assert.Single(DriftMarkerParser.Parse("%% Generated by MermaidDiagram from \"x\" (Folder Architecture, 2 files)\nflowchart TD\n  root[\"x\"]\n", "a.mmd", false).Notes);

    [Fact]
    public void PlainDocuments_HaveNoMarkersOrNotes()
    {
        var result = ParseMd("# Hi\n\n" + Fence + "mermaid\nflowchart TD\nA-->B\n" + Fence + "\n");
        Assert.Empty(result.Markers);
        Assert.Empty(result.Notes);
        Assert.Empty(DriftMarkerParser.Parse(null, "x.md", true).Markers);
    }

    [Theory]
    [InlineData("src", CodebaseDiagramMode.ClassDiagram, true, "<!-- mermaid-drift: source=src mode=class -->")]
    [InlineData("../my src", CodebaseDiagramMode.ErDiagram, true, "<!-- mermaid-drift: source=\"../my src\" mode=er -->")]
    [InlineData("src\\app", CodebaseDiagramMode.Auto, false, "%% mermaid-drift: source=src/app mode=auto")]
    public void BuildMarker_Formats(string source, CodebaseDiagramMode mode, bool markdown, string expected) =>
        Assert.Equal(expected, DriftMarkerParser.BuildMarker(source, mode, markdown));

    [Fact]
    public void BuildMarker_RoundTripsThroughParse()
    {
        var marker = DriftMarkerParser.BuildMarker("../my src", CodebaseDiagramMode.DependencyGraph, true, 3, 120, true);
        var parsed = Assert.Single(ParseMd(Md(marker)).Markers);
        Assert.Equal("../my src", parsed.Source);
        Assert.Equal(CodebaseDiagramMode.DependencyGraph, parsed.Mode);
        Assert.Equal(3, parsed.MaxDepth);
        Assert.Equal(120, parsed.MaxNodes);
        Assert.True(parsed.IncludeExternal);
    }

    [Fact]
    public void Source_IsResolvedRelativeToTheMarkerFile()
    {
        var file = Path.Combine(_root, "docs", "a.md");
        Assert.True(DriftMarkerParser.TryResolveSource(file, "../src", _root, out var full, out var error));
        Assert.Null(error);
        Assert.Equal(Path.Combine(_root, "src"), full);
    }

    [Theory]
    [InlineData("../../outside")]
    [InlineData("../../../etc")]
    public void SourceOutsideTheRoot_IsAnError(string source)
    {
        var file = Path.Combine(_root, "docs", "a.md");
        Assert.False(DriftMarkerParser.TryResolveSource(file, source, _root, out _, out var error));
        Assert.Equal("Drift source is outside the repository", error);
    }

    [Fact]
    public void AbsoluteSourceOutsideTheRoot_IsAnError()
    {
        var outside = Path.GetFullPath(Path.Combine(_root, "..", "elsewhere"));
        Assert.False(DriftMarkerParser.TryResolveSource(Path.Combine(_root, "a.md"), outside, _root, out _, out var error));
        Assert.Equal(DriftMarkerParser.OutsideRootMessage, error);
    }

    [Fact]
    public void SiblingWithSamePrefix_IsOutside()
    {
        Assert.False(DriftMarkerParser.IsInsideRoot(_root + "-evil" + Path.DirectorySeparatorChar + "x", _root));
        Assert.True(DriftMarkerParser.IsInsideRoot(_root, _root));
        Assert.True(DriftMarkerParser.IsInsideRoot(Path.Combine(_root, "a", "b"), _root + Path.DirectorySeparatorChar));
        Assert.False(DriftMarkerParser.IsInsideRoot(null, _root));
    }

    [Fact]
    public void SymlinkEscapingTheRoot_IsOutside()
    {
        var outside = Path.Combine(Path.GetTempPath(), "mdd-v170-out-" + Guid.NewGuid());
        Directory.CreateDirectory(outside);
        try
        {
            var link = Path.Combine(_root, "link");
            try
            {
                Directory.CreateSymbolicLink(link, outside);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                return; // symlinks need privileges on some Windows machines
            }

            Assert.False(DriftMarkerParser.TryResolveSource(Path.Combine(_root, "a.md"), "link/sub", _root, out _, out var error));
            Assert.Equal(DriftMarkerParser.OutsideRootMessage, error);
        }
        finally
        {
            try { Directory.Delete(outside, true); } catch { /* best effort */ }
        }
    }
}
