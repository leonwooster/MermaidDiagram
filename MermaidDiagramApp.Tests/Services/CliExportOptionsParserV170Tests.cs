using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v1.7: CliExportOptionsParser.IsPrDiffCommand and the unchanged export parsing.</summary>
public sealed class CliExportOptionsParserV170Tests
{
    private static readonly string Cwd = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "cli-cwd-v170"));

    [Theory]
    [InlineData(true, "--diff-pr")]
    [InlineData(true, "--diff-pr", "--base", "main")]
    [InlineData(true, "app.exe", "--diff-pr")]
    [InlineData(true, "--DIFF-PR", "docs")]
    [InlineData(true, "readme.md", "--diff-pr")]
    [InlineData(false)]
    [InlineData(false, "readme.md")]
    [InlineData(false, "--export", "readme.md", "--format", "html")]
    [InlineData(false, "--", "--diff-pr")]
    [InlineData(false, "--diff-pr=docs")]
    [InlineData(false, "--diff-prx")]
    public void IsPrDiffCommand(bool expected, params string[] args) =>
        Assert.Equal(expected, CliExportOptionsParser.IsPrDiffCommand(args));

    [Fact]
    public void IsPrDiffCommand_NullIsFalse() => Assert.False(CliExportOptionsParser.IsPrDiffCommand(null!));

    [Fact]
    public void UsageText_PointsAtDiffPr_AndKeepsExportLines()
    {
        var usage = CliExportOptionsParser.UsageText;
        Assert.Contains("See also: --diff-pr (PR diagram diff / drift check; --diff-pr --help)", usage);
        Assert.StartsWith("Usage: MermaidDiagramApp.exe --export <file|folder>", usage);
        Assert.Contains("--pack-folder", usage);
    }

    [Fact]
    public void DiffPrAlone_IsNotExportMode()
    {
        var result = CliExportOptionsParser.Parse(new[] { "--diff-pr", "--base", "main" }, Cwd, fileExists: _ => false, directoryExists: _ => true);
        Assert.False(result.IsExportMode);
    }

    [Fact]
    public void ExportParsing_IsUnchanged()
    {
        var file = Path.Combine(Cwd, "readme.md");
        var result = CliExportOptionsParser.Parse(new[] { "--export", "readme.md", "--format", "pdf" }, Cwd,
            fileExists: p => p == file, directoryExists: _ => false);
        Assert.True(result.IsValid);
        Assert.Equal(BatchExportFormat.Pdf, result.Format);
        Assert.Equal(2, CliExportOptionsParser.ExitUsageError);
    }
}
