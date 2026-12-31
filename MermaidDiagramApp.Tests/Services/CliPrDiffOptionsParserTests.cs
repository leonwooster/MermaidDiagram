using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>CliPrDiffOptionsParser (<c>--diff-pr</c>, §3.5.1–3.5.2). File system checks are injected.</summary>
public sealed class CliPrDiffOptionsParserTests
{
    private static readonly string Cwd = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "prdiff-cwd"));

    private static readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        Path.Combine(Cwd, "readme.md"),
        Path.Combine(Cwd, "flow.mmd"),
        Path.Combine(Cwd, "notes.txt"),
        Path.Combine(Cwd, "out-file"),
        Path.Combine(Cwd, "docs", "arch.markdown")
    };

    private static readonly HashSet<string> Folders = new(StringComparer.OrdinalIgnoreCase)
    {
        Cwd,
        Path.Combine(Cwd, "docs"),
        Path.Combine(Cwd, "src")
    };

    private static CliPrDiffParseResult Parse(params string[] args) =>
        CliPrDiffOptionsParser.Parse(args, Cwd, fileExists: Files.Contains, directoryExists: Folders.Contains);

    private static void AssertError(CliPrDiffParseResult result, string expected)
    {
        Assert.True(result.IsPrDiffMode);
        Assert.False(result.IsValid);
        Assert.False(result.ShowHelp);
        Assert.Equal(PrDiffExitCodes.Error, result.ExitCode);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains(expected, result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Null(result.ToRequest());
    }

    private static CliPrDiffParseResult AssertValid(CliPrDiffParseResult result)
    {
        Assert.True(result.IsPrDiffMode);
        Assert.True(result.IsValid, result.ErrorMessage);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(PrDiffExitCodes.Clean, result.ExitCode);
        return result;
    }

    #region Not PR diff mode

    [Theory]
    [InlineData()]
    [InlineData("readme.md")]
    [InlineData("--export", "readme.md", "--format", "html")]
    [InlineData("--", "--diff-pr")]
    [InlineData("--diff-pr-x")]
    [InlineData("--diff-pr=readme.md")]
    public void NoDiffPrSwitch_IsNotPrDiffMode(params string[] args)
    {
        var result = Parse(args);
        Assert.False(result.IsPrDiffMode);
        Assert.Same(CliPrDiffParseResult.NotPrDiffMode, result);
        Assert.Null(result.ToRequest());
    }

    [Fact]
    public void SkipFirstArgument_IgnoresTheExecutable()
    {
        var result = CliPrDiffOptionsParser.Parse(new[] { "--diff-pr", "--base", "main" }, Cwd, skipFirstArgument: true,
            fileExists: Files.Contains, directoryExists: Folders.Contains);
        Assert.False(result.IsPrDiffMode);

        var withExe = CliPrDiffOptionsParser.Parse(new[] { "app.exe", "--diff-pr", "--base", "main" }, Cwd, skipFirstArgument: true,
            fileExists: Files.Contains, directoryExists: Folders.Contains);
        Assert.Equal(PrDiffMode.RefDiff, AssertValid(withExe).Mode);
    }

    #endregion

    #region Help

    [Theory]
    [InlineData("--diff-pr", "--help")]
    [InlineData("--diff-pr", "-h")]
    [InlineData("--diff-pr", "--base", "a..b", "--help")]
    [InlineData("--help", "--diff-pr")]
    public void Help_ShowsUsage_WithExitZero(params string[] args)
    {
        var result = Parse(args);
        Assert.True(result.IsPrDiffMode);
        Assert.True(result.IsValid);
        Assert.True(result.ShowHelp);
        Assert.Equal(0, result.ExitCode);
        Assert.Null(result.ToRequest());
    }

    [Fact]
    public void UsageText_DocumentsOptionsAndExitCodes()
    {
        var usage = CliPrDiffOptionsParser.UsageText;
        foreach (var option in new[] { "--diff-pr", "--base", "--head", "--source-dir", "--mode", "--diagram", "--output", "--fail-on-drift", "--format", "--svg" })
        {
            Assert.Contains(option, usage);
        }
        Assert.Contains("0 = clean", usage);
        Assert.Contains("1 = invalid arguments", usage);
        Assert.Contains("2 = drift", usage);
        Assert.Contains("differ from --export", usage);
    }

    #endregion

    #region Mode A

    [Fact]
    public void BaseOnly_IsRefDiff_AgainstTheWorkingTree_ForTheCurrentFolder()
    {
        var result = AssertValid(Parse("--diff-pr", "--base", "main"));
        Assert.Equal(PrDiffMode.RefDiff, result.Mode);
        Assert.Equal(Cwd, result.Path);
        Assert.Equal("main", result.BaseRef);
        Assert.Null(result.HeadRef);
        Assert.Equal(PrDiffFormat.Markdown, result.Format);
        Assert.False(result.FailOnDrift);
        Assert.False(result.IncludeSvg);
        Assert.Null(result.OutputDir);
        var request = Assert.IsType<PrDiffRequest>(result.ToRequest());
        Assert.Equal(PrDiffMode.RefDiff, request.Mode);
        Assert.Equal("main", request.BaseRef);
    }

    [Fact]
    public void PositionalPath_RightAfterDiffPr()
    {
        var result = AssertValid(Parse("--diff-pr", "docs", "--base", "origin/main", "--head", "HEAD~1"));
        Assert.Equal(Path.Combine(Cwd, "docs"), result.Path);
        Assert.Equal("origin/main", result.BaseRef);
        Assert.Equal("HEAD~1", result.HeadRef);
    }

    [Fact]
    public void PositionalFile_IsResolved()
    {
        var result = AssertValid(Parse("--diff-pr", "readme.md", "--base", "v1.6.0"));
        Assert.Equal(Path.Combine(Cwd, "readme.md"), result.Path);
    }

    [Fact]
    public void AllOptions_EqualsForms()
    {
        var result = AssertValid(Parse("--diff-pr", "docs", "--base=main", "--head=feature/x", "--output=out", "--format=json", "--fail-on-drift", "--svg"));
        Assert.Equal("main", result.BaseRef);
        Assert.Equal("feature/x", result.HeadRef);
        Assert.Equal(Path.Combine(Cwd, "out"), result.OutputDir);
        Assert.Equal(PrDiffFormat.Json, result.Format);
        Assert.True(result.FailOnDrift);
        Assert.True(result.IncludeSvg);
    }

    [Theory]
    [InlineData("markdown", PrDiffFormat.Markdown)]
    [InlineData("md", PrDiffFormat.Markdown)]
    [InlineData("MD", PrDiffFormat.Markdown)]
    [InlineData("Markdown", PrDiffFormat.Markdown)]
    [InlineData("json", PrDiffFormat.Json)]
    [InlineData("JSON", PrDiffFormat.Json)]
    public void Format_Aliases(string text, PrDiffFormat expected) =>
        Assert.Equal(expected, AssertValid(Parse("--diff-pr", "--base", "main", "--format", text)).Format);

    [Fact]
    public void Duplicates_LastOneWins()
    {
        var result = AssertValid(Parse("--diff-pr", "--base", "main", "--base", "develop", "--format", "json", "--format=md"));
        Assert.Equal("develop", result.BaseRef);
        Assert.Equal(PrDiffFormat.Markdown, result.Format);
    }

    [Fact]
    public void OptionNames_AreCaseInsensitive()
    {
        var result = AssertValid(Parse("--DIFF-PR", "--Base", "main", "--FAIL-ON-DRIFT"));
        Assert.Equal("main", result.BaseRef);
        Assert.True(result.FailOnDrift);
    }

    [Fact]
    public void QuotedValues_AreUnquoted()
    {
        var result = AssertValid(Parse("--diff-pr", "\"docs\"", "--base", "\"main\""));
        Assert.Equal(Path.Combine(Cwd, "docs"), result.Path);
        Assert.Equal("main", result.BaseRef);
    }

    #endregion

    #region Mode B

    [Fact]
    public void NoBase_IsDriftCheck_ScanningMarkers()
    {
        var result = AssertValid(Parse("--diff-pr", "docs"));
        Assert.Equal(PrDiffMode.DriftCheck, result.Mode);
        Assert.Null(result.SourceDir);
        Assert.Equal(CodebaseDiagramMode.Auto, result.GeneratorMode);
        Assert.Null(result.DiagramNumber);
    }

    [Fact]
    public void SourceDir_WithModeAndDiagram()
    {
        var result = AssertValid(Parse("--diff-pr", "readme.md", "--source-dir", "src", "--mode", "class", "--diagram", "2"));
        Assert.Equal(PrDiffMode.DriftCheck, result.Mode);
        Assert.Equal(Path.Combine(Cwd, "src"), result.SourceDir);
        Assert.Equal(CodebaseDiagramMode.ClassDiagram, result.GeneratorMode);
        Assert.Equal(2, result.DiagramNumber);
        var request = Assert.IsType<PrDiffRequest>(result.ToRequest());
        Assert.Equal(2, request.DiagramNumber);
        Assert.Equal(Path.Combine(Cwd, "src"), request.SourceDir);
    }

    [Theory]
    [InlineData("auto", CodebaseDiagramMode.Auto)]
    [InlineData("er", CodebaseDiagramMode.ErDiagram)]
    [InlineData("erdiagram", CodebaseDiagramMode.ErDiagram)]
    [InlineData("class", CodebaseDiagramMode.ClassDiagram)]
    [InlineData("ClassDiagram", CodebaseDiagramMode.ClassDiagram)]
    [InlineData("dependency", CodebaseDiagramMode.DependencyGraph)]
    [InlineData("dependencies", CodebaseDiagramMode.DependencyGraph)]
    [InlineData("deps", CodebaseDiagramMode.DependencyGraph)]
    [InlineData("folder", CodebaseDiagramMode.FolderArchitecture)]
    [InlineData("FOLDERS", CodebaseDiagramMode.FolderArchitecture)]
    public void ModeNames(string name, CodebaseDiagramMode expected) =>
        Assert.Equal(expected, AssertValid(Parse("--diff-pr", "flow.mmd", "--source-dir=src", "--mode=" + name)).GeneratorMode);

    [Fact]
    public void FailOnDrift_IsAcceptedInDriftMode()
    {
        Assert.True(AssertValid(Parse("--diff-pr", "docs", "--fail-on-drift")).FailOnDrift);
    }

    #endregion

    #region Errors

    [Fact]
    public void Export_AndDiffPr_IsAnError() => AssertError(Parse("--diff-pr", "--base", "main", "--export", "readme.md"), "can't be combined with --export");

    [Fact]
    public void ExportEqualsForm_AndDiffPr_IsAnError() => AssertError(Parse("--export=readme.md", "--diff-pr"), "--export");

    [Fact]
    public void BaseWithSourceDir_IsAnError() => AssertError(Parse("--diff-pr", "readme.md", "--base", "main", "--source-dir", "src"), "--base and --source-dir");

    [Fact]
    public void ModeWithoutSourceDir_IsAnError() => AssertError(Parse("--diff-pr", "--mode", "class"), "--mode needs --source-dir");

    [Fact]
    public void DiagramWithoutSourceDir_IsAnError() => AssertError(Parse("--diff-pr", "--base", "main", "--diagram", "1"), "--diagram needs --source-dir");

    [Fact]
    public void SvgWithoutOutput_IsAnError() => AssertError(Parse("--diff-pr", "--base", "main", "--svg"), "--svg needs --output");

    [Fact]
    public void HeadWithoutBase_IsAnError() => AssertError(Parse("--diff-pr", "--head", "main"), "--head needs --base");

    [Theory]
    [InlineData("--output=x")]
    [InlineData("a..b")]
    [InlineData("main@{1}")]
    [InlineData("main.lock")]
    [InlineData("has space")]
    [InlineData("HEAD:readme.md")]
    public void InvalidBaseRef_IsAnError(string value) => AssertError(Parse("--diff-pr", "--base=" + value), "not a valid git ref for --base");

    [Fact]
    public void InvalidHeadRef_IsAnError() => AssertError(Parse("--diff-pr", "--base", "main", "--head", "x..y"), "not a valid git ref for --head");

    [Fact]
    public void BaseFollowedByOption_NeedsAValue() => AssertError(Parse("--diff-pr", "--base", "--fail-on-drift"), "--base needs a value");

    [Fact]
    public void BaseAtTheEnd_NeedsAValue() => AssertError(Parse("--diff-pr", "--base"), "--base needs a value");

    [Fact]
    public void EmptyEqualsValue_NeedsAValue() => AssertError(Parse("--diff-pr", "--output=", "--base", "main"), "--output needs a value");

    [Fact]
    public void OptionLikeValue_IsNotSwallowed() => AssertError(Parse("--diff-pr", "--base", "-c"), "--base needs a value");

    [Fact]
    public void UnknownFormat_IsAnError() => AssertError(Parse("--diff-pr", "--base", "main", "--format", "html"), "Unsupported format 'html'");

    [Fact]
    public void UnknownMode_IsAnError() => AssertError(Parse("--diff-pr", "readme.md", "--source-dir", "src", "--mode", "uml"), "Unknown --mode 'uml'");

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("two")]
    [InlineData("1.5")]
    public void BadDiagramNumber_IsAnError(string value) =>
        AssertError(Parse("--diff-pr", "readme.md", "--source-dir", "src", "--diagram=" + value), "--diagram");

    [Fact]
    public void UnknownOption_IsAnError() => AssertError(Parse("--diff-pr", "--base", "main", "--verbose"), "Unknown option '--verbose'");

    [Fact]
    public void FlagWithValue_IsAnError() => AssertError(Parse("--diff-pr", "--base", "main", "--svg=yes", "--output", "o"), "--svg does not take a value");

    [Fact]
    public void StrayPositional_IsAnError() => AssertError(Parse("--diff-pr", "docs", "--base", "main", "extra"), "Unexpected argument 'extra'");

    [Fact]
    public void SecondPositional_IsAnError() => AssertError(Parse("--diff-pr", "docs", "readme.md"), "Unexpected argument 'readme.md'");

    [Fact]
    public void RepeatedDiffPr_IsAnError() => AssertError(Parse("--diff-pr", "--diff-pr", "--base", "main"), "more than once");

    [Fact]
    public void MissingPath_IsAnError() => AssertError(Parse("--diff-pr", "nope", "--base", "main"), "'nope' was not found");

    [Fact]
    public void UnsupportedFile_IsAnError() => AssertError(Parse("--diff-pr", "notes.txt", "--base", "main"), "not a Markdown or Mermaid file");

    [Fact]
    public void SourceDirWithFolderPath_IsAnError() => AssertError(Parse("--diff-pr", "docs", "--source-dir", "src"), "single Markdown or Mermaid file");

    [Fact]
    public void MissingSourceDir_IsAnError() => AssertError(Parse("--diff-pr", "readme.md", "--source-dir", "missing"), "--source-dir 'missing' was not found");

    [Fact]
    public void OutputThatIsAFile_IsAnError() => AssertError(Parse("--diff-pr", "--base", "main", "--output", "out-file"), "is a file");

    [Fact]
    public void ErrorMessages_DoNotIncludeTheUsage()
    {
        var result = Parse("--diff-pr", "--verbose");
        Assert.DoesNotContain("Usage:", result.ErrorMessage);
    }

    #endregion

    #region Helpers

    [Theory]
    [InlineData("a.md", true)]
    [InlineData("a.MARKDOWN", true)]
    [InlineData("a.mmd", true)]
    [InlineData("a.mermaid", true)]
    [InlineData("a.mmdx", false)]
    [InlineData("a.txt", false)]
    [InlineData("", false)]
    public void IsSupportedFile(string path, bool expected) => Assert.Equal(expected, CliPrDiffOptionsParser.IsSupportedFile(path));

    [Fact]
    public void GeneratorModeNames_RoundTrip()
    {
        foreach (var mode in Enum.GetValues<CodebaseDiagramMode>())
        {
            Assert.True(CliPrDiffOptionsParser.TryParseGeneratorMode(CliPrDiffOptionsParser.GetGeneratorModeName(mode), out var parsed));
            Assert.Equal(mode, parsed);
        }
    }

    [Fact]
    public void ExitCodes_AreTheApprovedValues()
    {
        Assert.Equal(0, PrDiffExitCodes.Clean);
        Assert.Equal(1, PrDiffExitCodes.Error);
        Assert.Equal(2, PrDiffExitCodes.Drift);
        Assert.NotEqual(CliExportOptionsParser.ExitUsageError, PrDiffExitCodes.Error);
    }

    #endregion
}
