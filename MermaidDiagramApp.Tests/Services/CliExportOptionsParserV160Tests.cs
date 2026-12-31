using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.6 command-line additions: <c>--format pptx</c> / <c>pack</c>, <c>--watch</c> / <c>-w</c>
/// (no value), <c>--pack-folder</c> (pack only), the pack + <c>--diagrams-only</c> conflict, and
/// the usage text / messages listing the new formats.
/// </summary>
public sealed class CliExportOptionsParserV160Tests
{
    private static readonly string Cwd = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "cli-cwd-v160"));
    private static readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        Path.Combine(Cwd, "talk.md"),
        Path.Combine(Cwd, "flow.mmd")
    };
    private static readonly HashSet<string> Folders = new(StringComparer.OrdinalIgnoreCase)
    {
        Path.Combine(Cwd, "docs")
    };

    private static CliExportParseResult Parse(params string[] args) =>
        CliExportOptionsParser.Parse(args, Cwd, fileExists: Files.Contains, directoryExists: Folders.Contains);

    private static void AssertUsageError(CliExportParseResult result, string expectedMessagePart)
    {
        Assert.True(result.IsExportMode);
        Assert.False(result.IsValid);
        Assert.Equal(CliExportOptionsParser.ExitUsageError, result.ExitCode);
        Assert.Contains(expectedMessagePart, result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Usage:", result.ErrorMessage);
        Assert.Null(result.ToRequest());
    }

    #region Formats

    [Theory]
    [InlineData("pptx", BatchExportFormat.Pptx)]
    [InlineData("PowerPoint", BatchExportFormat.Pptx)]
    [InlineData("pack", BatchExportFormat.Pack)]
    [InlineData("zip", BatchExportFormat.Pack)]
    public void NewFormats_AreAccepted(string format, BatchExportFormat expected)
    {
        var result = Parse("--export", "talk.md", "--format", format);

        Assert.True(result.IsValid, result.ErrorMessage);
        Assert.Equal(expected, result.Format);
        Assert.Equal(expected, result.ToRequest()!.Format);
    }

    [Theory]
    [InlineData("deck.pptx", BatchExportFormat.Pptx)]
    [InlineData("bundle.zip", BatchExportFormat.Pack)]
    public void Format_InferredFromOutputExtension(string output, BatchExportFormat expected)
    {
        var result = Parse("--export", "talk.md", "--output", output);
        Assert.True(result.IsValid, result.ErrorMessage);
        Assert.Equal(expected, result.Format);
    }

    [Fact]
    public void UnsupportedFormat_ListsEveryFormat()
    {
        var result = Parse("--export", "talk.md", "--format", "gif");
        AssertUsageError(result, "Unsupported format 'gif'. Use html, svg, png, pdf, deck, pptx or pack.");
    }

    [Fact]
    public void MissingFormat_ListsEveryFormat()
    {
        AssertUsageError(Parse("--export", "talk.md"), "--format is required (html, svg, png, pdf, deck, pptx or pack).");
    }

    #endregion

    #region --watch

    [Theory]
    [InlineData("--watch")]
    [InlineData("-w")]
    [InlineData("--WATCH")]
    [InlineData("-W")]
    public void Watch_SetsFlag(string flag)
    {
        var result = Parse("--export", "docs", "--format", "png", flag);

        Assert.True(result.IsValid, result.ErrorMessage);
        Assert.True(result.Watch);
        Assert.NotNull(result.ToRequest());
    }

    [Fact]
    public void Watch_DefaultsToFalse()
    {
        var result = Parse("--export", "talk.md", "--format", "png");
        Assert.False(result.Watch);
        Assert.False(result.PackAsFolder);
        Assert.False(CliExportParseResult.NotExportMode.Watch);
    }

    [Fact]
    public void Watch_BeforeOtherOptions_DoesNotSwallowThem()
    {
        var result = Parse("-w", "--export", "talk.md", "-f", "svg");
        Assert.True(result.IsValid, result.ErrorMessage);
        Assert.True(result.Watch);
        Assert.Equal(BatchExportFormat.Svg, result.Format);
    }

    [Fact]
    public void Watch_WithValue_IsUsageError()
    {
        AssertUsageError(Parse("--export", "talk.md", "--format", "png", "--watch=x"), "--watch does not take a value.");
    }

    [Fact]
    public void Watch_IsNotAValueForAPrecedingOption()
    {
        AssertUsageError(Parse("--export", "talk.md", "--format", "--watch"), "--format needs a value.");
    }

    #endregion

    #region --pack-folder and pack conflicts

    [Fact]
    public void PackFolder_WithPack_SetsFlag()
    {
        var result = Parse("--export", "docs", "--format", "pack", "--pack-folder", "--watch");

        Assert.True(result.IsValid, result.ErrorMessage);
        Assert.True(result.PackAsFolder);
        Assert.True(result.Watch);
    }

    [Fact]
    public void PackFolder_WithValue_IsUsageError()
    {
        AssertUsageError(Parse("--export", "talk.md", "--format", "pack", "--pack-folder=yes"), "--pack-folder does not take a value.");
    }

    [Theory]
    [InlineData("png")]
    [InlineData("pptx")]
    [InlineData("deck")]
    public void PackFolder_WithOtherFormat_IsUsageError(string format)
    {
        AssertUsageError(Parse("--export", "talk.md", "--format", format, "--pack-folder"), "--pack-folder only applies to --format pack.");
    }

    [Fact]
    public void DiagramsOnly_WithPack_IsUsageError()
    {
        AssertUsageError(Parse("--export", "talk.md", "--format", "pack", "--diagrams-only"), "--diagrams-only can't be combined with --format pack");
    }

    [Fact]
    public void DiagramsOnly_WithPptx_IsAllowed()
    {
        var result = Parse("--export", "talk.md", "--format", "pptx", "--diagrams-only");
        Assert.True(result.IsValid, result.ErrorMessage);
        Assert.True(result.DiagramsOnly);
    }

    #endregion

    #region Usage text

    [Fact]
    public void UsageText_DocumentsNewFormatsAndFlags()
    {
        var usage = CliExportOptionsParser.UsageText;

        Assert.Contains("html|svg|png|pdf|deck|pptx|pack", usage);
        Assert.Contains("html|svg|png|pdf|deck", usage);
        Assert.Contains("  -w, --watch             Keep running and re-export when the input changes (Ctrl+C to stop)", usage);
        Assert.Contains("--pack-folder", usage);
        Assert.Contains("pptx (PowerPoint)", usage);
    }

    #endregion
}
