using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for CliExportOptionsParser (headless <c>--export</c> mode). File system checks are
/// injected, so no real files are needed except where noted.
/// </summary>
public sealed class CliExportOptionsParserTests
{
    private static readonly string Cwd = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "cli-cwd"));

    private static readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        Path.Combine(Cwd, "readme.md"),
        Path.Combine(Cwd, "flow.mmd"),
        Path.Combine(Cwd, "notes.txt"),
        Path.Combine(Cwd, "my docs", "guide.markdown")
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
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(expectedMessagePart, result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Usage:", result.ErrorMessage);
        Assert.Null(result.ToRequest());
    }

    #region Normal GUI launch

    [Theory]
    [InlineData()]
    [InlineData("readme.md")]
    [InlineData("--new-window", "readme.md")]
    [InlineData("-Embedding")]
    [InlineData("--", "--export")]
    [InlineData("--exported.md")]
    public void NoExportSwitch_IsNormalGuiLaunch(params string[] args)
    {
        var result = Parse(args);

        Assert.False(result.IsExportMode);
        Assert.Equal(CliExportOptionsParser.ExitSuccess, result.ExitCode);
        Assert.Null(result.ErrorMessage);
        Assert.Null(result.ToRequest());
    }

    [Fact]
    public void NullArgs_IsNormalGuiLaunch()
    {
        Assert.False(CliExportOptionsParser.Parse(null, Cwd).IsExportMode);
        Assert.False(CliExportOptionsParser.IsExportInvocation(null));
    }

    [Fact]
    public void SkipFirstArgument_IgnoresTheProgramPath()
    {
        var result = CliExportOptionsParser.Parse(
            new[] { "MermaidDiagramApp.exe", "--export", "readme.md", "--format", "html" }, Cwd,
            skipFirstArgument: true, fileExists: Files.Contains, directoryExists: Folders.Contains);

        Assert.True(result.IsValid);
        Assert.True(CliExportOptionsParser.IsExportInvocation(new[] { "app.exe", "-e", "x" }, skipFirstArgument: true));
        Assert.False(CliExportOptionsParser.IsExportInvocation(new[] { "--export" }, skipFirstArgument: true));
    }

    #endregion

    #region Valid export commands

    [Theory]
    [InlineData("html", BatchExportFormat.Html)]
    [InlineData("svg", BatchExportFormat.Svg)]
    [InlineData("png", BatchExportFormat.Png)]
    [InlineData("pdf", BatchExportFormat.Pdf)]
    [InlineData("PDF", BatchExportFormat.Pdf)]
    public void AllFormats_AreAccepted(string format, BatchExportFormat expected)
    {
        var result = Parse("--export", "readme.md", "--format", format);

        Assert.True(result.IsExportMode);
        Assert.True(result.IsValid);
        Assert.Equal(expected, result.Format);
        Assert.Equal(Path.Combine(Cwd, "readme.md"), result.InputPath);
        Assert.Null(result.OutputPath);
        Assert.False(result.DiagramsOnly);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public void ShortAliases_AndDiagramsOnly()
    {
        var result = Parse("-e", "docs", "-f", "svg", "-o", "out", "--diagrams-only");

        Assert.True(result.IsValid);
        Assert.Equal(Path.Combine(Cwd, "docs"), result.InputPath);
        Assert.Equal(BatchExportFormat.Svg, result.Format);
        Assert.Equal(Path.Combine(Cwd, "out"), result.OutputPath);
        Assert.True(result.DiagramsOnly);
    }

    [Fact]
    public void EqualsSyntax_IsAccepted()
    {
        var result = Parse("--export=flow.mmd", "--format=png", "--output=\"build/out dir\"");

        Assert.True(result.IsValid);
        Assert.Equal(Path.Combine(Cwd, "flow.mmd"), result.InputPath);
        Assert.Equal(BatchExportFormat.Png, result.Format);
        Assert.Equal(Path.Combine(Cwd, "build", "out dir"), result.OutputPath);
    }

    [Fact]
    public void OptionsInAnyOrder_AndQuotedPathsWithSpaces()
    {
        var result = Parse("--diagrams-only", "--format", "html", "--output", "\"C-out\"", "--export", "\"my docs/guide.markdown\"");

        Assert.True(result.IsValid);
        Assert.Equal(Path.Combine(Cwd, "my docs", "guide.markdown"), result.InputPath);
        Assert.True(result.DiagramsOnly);
    }

    [Fact]
    public void OptionNames_AreCaseInsensitive()
    {
        Assert.True(Parse("--EXPORT", "readme.md", "--Format", "html").IsValid);
    }

    [Fact]
    public void AbsoluteInputPath_IsKept()
    {
        var absolute = Path.Combine(Cwd, "docs");

        var result = CliExportOptionsParser.Parse(new[] { "--export", absolute, "-f", "html" }, Path.GetTempPath(),
            fileExists: Files.Contains, directoryExists: Folders.Contains);

        Assert.Equal(absolute, result.InputPath);
    }

    [Fact]
    public void MissingFormat_IsInferredFromOutputFileExtension()
    {
        var result = Parse("--export", "readme.md", "--output", "site/readme.pdf");

        Assert.True(result.IsValid);
        Assert.Equal(BatchExportFormat.Pdf, result.Format);
    }

    [Fact]
    public void ToRequest_CarriesEveryOption()
    {
        var request = Parse("-e", "docs", "-f", "png", "-o", "out", "--diagrams-only").ToRequest();

        Assert.Equal(new BatchExportRequest(Path.Combine(Cwd, "docs"), BatchExportFormat.Png, Path.Combine(Cwd, "out"), true), request);
    }

    [Fact]
    public void RealFileSystem_DefaultChecksAreUsed()
    {
        var folder = Path.Combine(Path.GetTempPath(), "CliExportTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "a.md"), "# a");

            Assert.True(CliExportOptionsParser.Parse(new[] { "--export", "a.md", "-f", "html" }, folder).IsValid);
            Assert.True(CliExportOptionsParser.Parse(new[] { "--export", folder, "-f", "html" }, Cwd).IsValid);
            Assert.False(CliExportOptionsParser.Parse(new[] { "--export", "b.md", "-f", "html" }, folder).IsValid);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    #endregion

    #region Invalid export commands

    [Theory]
    [InlineData("docx")]
    [InlineData("word")]
    [InlineData("jpeg")]
    public void UnsupportedFormat_IsAUsageError(string format)
    {
        AssertUsageError(Parse("--export", "readme.md", "--format", format), $"Unsupported format '{format}'");
    }

    [Fact]
    public void MissingFormat_IsAUsageError()
    {
        AssertUsageError(Parse("--export", "readme.md"), "--format is required");
        AssertUsageError(Parse("--export", "readme.md", "-o", "out"), "--format is required");
    }

    [Fact]
    public void MissingInputValue_IsAUsageError()
    {
        AssertUsageError(Parse("--export"), "--export needs a value");
        AssertUsageError(Parse("--export", "--format", "html"), "--export needs a value");
        AssertUsageError(Parse("--export=", "--format", "html"), "--export needs a value");
    }

    [Fact]
    public void MissingFormatOrOutputValue_IsAUsageError()
    {
        AssertUsageError(Parse("--export", "readme.md", "--format"), "--format needs a value");
        AssertUsageError(Parse("--export", "readme.md", "-f", "html", "--output"), "--output needs a value");
    }

    [Fact]
    public void InputNotFound_IsAUsageError()
    {
        AssertUsageError(Parse("--export", "missing.md", "--format", "html"), "'missing.md' was not found");
    }

    [Fact]
    public void UnsupportedInputFile_IsAUsageError()
    {
        AssertUsageError(Parse("--export", "notes.txt", "--format", "html"), "'notes.txt' can't be exported");
    }

    [Fact]
    public void UnknownOption_IsAUsageError()
    {
        AssertUsageError(Parse("--export", "readme.md", "--format", "html", "--verbose"), "Unknown option '--verbose'");
    }

    [Fact]
    public void StrayArgument_IsAUsageError()
    {
        AssertUsageError(Parse("--export", "readme.md", "other.md", "--format", "html"), "Unexpected argument 'other.md'");
    }

    [Fact]
    public void RepeatedOption_IsAUsageError()
    {
        AssertUsageError(Parse("--export", "readme.md", "-e", "flow.mmd", "--format", "html"), "--export was given more than once");
        AssertUsageError(Parse("--export", "readme.md", "-f", "html", "--format=pdf"), "--format was given more than once");
    }

    [Fact]
    public void DiagramsOnlyWithValue_IsAUsageError()
    {
        AssertUsageError(Parse("--export", "readme.md", "-f", "html", "--diagrams-only=yes"), "does not take a value");
    }

    #endregion

    #region Exit codes and summary

    private static BatchExportSummary Summary(params BatchExportItemResult[] items) =>
        new(items.Select(i => i.SourcePath).Distinct().Count(),
            items.Count(i => i.Success && !i.Skipped),
            items.Count(i => !i.Success),
            items);

    [Fact]
    public void GetExitCode_AllSucceeded_IsZero()
    {
        var summary = Summary(new BatchExportItemResult("a.md", "a.html", true, null));

        Assert.Equal(CliExportOptionsParser.ExitSuccess, CliExportOptionsParser.GetExitCode(summary));
    }

    [Fact]
    public void GetExitCode_AnyFailure_IsNonZero()
    {
        var summary = Summary(
            new BatchExportItemResult("a.md", "a.html", true, null),
            new BatchExportItemResult("b.md", "b.html", false, "boom"));

        Assert.Equal(CliExportOptionsParser.ExitExportFailed, CliExportOptionsParser.GetExitCode(summary));
    }

    [Fact]
    public void GetExitCode_NothingExported_IsNonZero()
    {
        Assert.Equal(CliExportOptionsParser.ExitExportFailed, CliExportOptionsParser.GetExitCode(Summary()));
        Assert.Equal(CliExportOptionsParser.ExitExportFailed, CliExportOptionsParser.GetExitCode(
            Summary(new BatchExportItemResult("a.md", null, true, "Skipped: no Mermaid diagrams found.", Skipped: true))));
    }

    [Fact]
    public void ExitCodes_AreDistinct()
    {
        Assert.Equal(0, CliExportOptionsParser.ExitSuccess);
        Assert.Equal(1, CliExportOptionsParser.ExitExportFailed);
        Assert.Equal(2, CliExportOptionsParser.ExitUsageError);
    }

    [Fact]
    public void FormatSummary_ListsEveryItemAndTotals()
    {
        var text = CliExportOptionsParser.FormatSummary(Summary(
            new BatchExportItemResult("a.md", "out/a.html", true, null),
            new BatchExportItemResult("b.md", "out/b.html", false, "boom"),
            new BatchExportItemResult("c.md", null, true, "Skipped: no Mermaid diagrams found.", Skipped: true)));

        Assert.Contains("OK    a.md -> out/a.html", text);
        Assert.Contains("FAIL  b.md: boom", text);
        Assert.Contains("SKIP  c.md: Skipped: no Mermaid diagrams found.", text);
        Assert.Contains("Exported 1, failed 1, skipped 1 (3 files).", text);
    }

    [Fact]
    public void FormatSummary_NoFiles_SaysSo()
    {
        Assert.Contains("No Markdown or Mermaid files found", CliExportOptionsParser.FormatSummary(Summary()));
    }

    #endregion
}
