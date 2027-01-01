using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.9 file arguments (C16): <c>.mermaid</c> and <c>.drawio</c> join the supported extensions,
/// <c>.drawio.svg</c>/<c>.drawio.xml</c> are accepted by full-name suffix (plain <c>.svg</c>/<c>.xml</c>
/// stay unsupported), and every v1.8 behaviour is unchanged. Existence is faked so paths of both
/// styles can be used.
/// </summary>
public sealed class CommandLineFileArgumentsV190Tests : IDisposable
{
    private readonly string _root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "mdd-cli190-" + Guid.NewGuid().ToString("N")));

    public CommandLineFileArgumentsV190Tests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private string Create(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, "x");
        return path;
    }

    [Theory]
    [InlineData("doc.md")]
    [InlineData("doc.markdown")]
    [InlineData("diagram.mmd")]
    [InlineData("builder.mmdx")]
    [InlineData("UPPER.MD")]
    [InlineData("flow.mermaid")]
    [InlineData("board.drawio")]
    [InlineData("board.drawio.svg")]
    [InlineData("board.drawio.xml")]
    [InlineData("Board.DrawIO.SVG")]
    [InlineData("my board v2.drawio.xml")]
    public void Parse_Accepts_V18AndV19Files(string name)
    {
        var file = Create(name);

        var result = CommandLineFileArguments.Parse(new[] { file }, _root);

        Assert.Equal(new[] { file }, result.FilePaths);
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("picture.svg")]
    [InlineData("data.xml")]
    [InlineData("drawio.svg")]
    [InlineData("board.drawio.png")]
    [InlineData("board.svg.drawio.txt")]
    public void Parse_Rejects_UnsupportedTypes(string name)
    {
        var file = Create(name);

        var result = CommandLineFileArguments.Parse(new[] { file }, _root);

        Assert.Empty(result.FilePaths);
        Assert.Equal(CommandLineFileErrorKind.UnsupportedType, Assert.Single(result.Errors).Kind);
    }

    [Fact]
    public void SupportedExtensions_AreTheV19List_InOrder()
    {
        Assert.Equal(new[] { ".md", ".markdown", ".mmd", ".mmdx", ".mermaid", ".drawio" }, CommandLineFileArguments.SupportedExtensions);
        Assert.Equal(new[] { ".drawio.svg", ".drawio.xml" }, CommandLineFileArguments.SupportedCompoundExtensions);
    }

    [Fact]
    public void UnsupportedMessage_ListsCompoundSuffixes()
    {
        var file = Create("notes.txt");
        var error = Assert.Single(CommandLineFileArguments.Parse(new[] { file }, _root).Errors);

        Assert.Contains("notes.txt", error.Message);
        Assert.Contains(".mermaid", error.Message);
        Assert.Contains(".drawio.svg", error.Message);
    }

    [Theory]
    [InlineData("board.drawio", true)]
    [InlineData("board.drawio.svg", true)]
    [InlineData("board.DRAWIO.XML", true)]
    [InlineData(@"C:\work\board.drawio.svg", true)]
    [InlineData("/home/leon/board.drawio", true)]
    [InlineData(@"C:/work\mixed/board.drawio.xml", true)]
    [InlineData("flow.mmd", false)]
    [InlineData("picture.svg", false)]
    [InlineData(".drawio", false)]
    [InlineData(".drawio.svg", false)]
    [InlineData(@"C:\work\x.drawio\picture.svg", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsDrawioFile(string? path, bool expected)
    {
        Assert.Equal(expected, CommandLineFileArguments.IsDrawioFile(path));
    }

    [Theory]
    [InlineData("a.md", true)]
    [InlineData("a.mermaid", true)]
    [InlineData(@"C:\docs\a.MMDX", true)]
    [InlineData("/docs/a.drawio.svg", true)]
    [InlineData(".md", true)] // v1.8 accepted an extension-only name too
    [InlineData("a.svg", false)]
    [InlineData("a.txt", false)]
    [InlineData("a", false)]
    [InlineData(@"C:\docs.md\readme", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    public void IsSupportedFile(string? path, bool expected)
    {
        Assert.Equal(expected, CommandLineFileArguments.IsSupportedFile(path));
    }

    [Fact]
    public void Drawio_MissingFile_IsNotFound_NotUnsupported()
    {
        var path = Path.Combine(_root, "gone.drawio.svg");

        var error = Assert.Single(CommandLineFileArguments.Parse(new[] { path }, _root).Errors);

        Assert.Equal(CommandLineFileErrorKind.NotFound, error.Kind);
    }

    [Fact]
    public void Forwarded_DrawioPaths_AreAccepted()
    {
        var a = Create("a.drawio");
        var b = Create("b.drawio.xml");

        var result = CommandLineFileArguments.ParseForwardedPaths(new[] { a, b }, _root);

        Assert.Equal(new[] { a, b }, result.FilePaths);
    }

    [Fact]
    public void RawCommandLine_WithQuotedDrawioSvg_IsAccepted()
    {
        var file = Create("team board.drawio.svg");

        var result = CommandLineFileArguments.Parse($"\"{Path.Combine(_root, "MermaidDiagramApp.exe")}\" \"{file}\"", _root, skipFirstArgument: true);

        Assert.Equal(new[] { file }, result.FilePaths);
    }

    [Fact]
    public void MixedArguments_KeepOrder_AndReportOnlyUnsupported()
    {
        var md = Create("a.md");
        var drawio = Create("b.drawio");
        var txt = Create("c.txt");
        var svg = Create("d.drawio.svg");

        var result = CommandLineFileArguments.Parse(new[] { md, drawio, txt, svg }, _root);

        Assert.Equal(new[] { md, drawio, svg }, result.FilePaths);
        Assert.Equal(txt, Assert.Single(result.Errors).FullPath);
        Assert.Equal(new[] { md, drawio, txt, svg }, result.RequestedPaths);
    }
}
