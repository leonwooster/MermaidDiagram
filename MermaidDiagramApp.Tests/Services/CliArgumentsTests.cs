using System;
using System.IO;
using System.Linq;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 mermaid-diagram-cli argument parsing (spec §6.1).</summary>
public class CliArgumentsTests
{
    private static readonly string Cwd = Path.GetFullPath("/work");

    private static CliOptions Ok(params string[] args)
    {
        var r = CliArguments.Parse(args, Cwd);
        Assert.True(r.Success, r.Error);
        return r.Options!;
    }

    private static CliParseResult Bad(params string[] args)
    {
        var r = CliArguments.Parse(args, Cwd);
        Assert.False(r.Success);
        Assert.NotNull(r.Error);
        return r;
    }

    [Fact]
    public void NoArguments_IsHelp()
    {
        Assert.Equal(CliCommand.Help, Ok().Command);
        Assert.Equal(CliCommand.Help, Ok("--help").Command);
        Assert.Equal(CliCommand.Help, Ok("-h").Command);
    }

    [Theory]
    [InlineData("validate", CliCommand.Validate)]
    [InlineData("lint", CliCommand.Lint)]
    [InlineData("workspace-check", CliCommand.WorkspaceCheck)]
    [InlineData("batch-export", CliCommand.BatchExport)]
    public void Commands_WithOnePath(string name, CliCommand expected)
    {
        var o = Ok(name, "docs");
        Assert.Equal(expected, o.Command);
        Assert.Equal(new[] { "docs" }, o.Positionals);
    }

    [Fact]
    public void Version_AndDashDashVersion()
    {
        Assert.Equal(CliCommand.Version, Ok("version").Command);
        Assert.Equal(CliCommand.Version, Ok("--version").Command);
        Assert.Equal("json", Ok("version", "--format", "json").Format);
    }

    [Fact]
    public void Diff_NeedsExactlyTwoVersions()
    {
        var o = Ok("diff", "a.mmd", "b.mmd");
        Assert.Equal(CliCommand.Diff, o.Command);
        Assert.Equal(new[] { "a.mmd", "b.mmd" }, o.Positionals);
        Bad("diff", "a.mmd");
        Bad("diff", "a", "b", "c");
    }

    [Theory]
    [InlineData("validate")]
    [InlineData("lint")]
    [InlineData("workspace-check")]
    [InlineData("batch-export")]
    public void MissingPaths_AreUsageErrors(string command) => Bad(command);

    [Fact]
    public void TooManyFolders_AreUsageErrors()
    {
        Bad("workspace-check", "a", "b");
        Bad("batch-export", "a", "b");
        Bad("version", "extra");
    }

    [Fact]
    public void EqualsForm_AndSpaceForm_AreEquivalent()
    {
        var a = Ok("lint", "docs", "--format", "sarif", "--output", "out.sarif");
        var b = Ok("lint", "docs", "--format=sarif", "--output=out.sarif");
        Assert.Equal(a.Format, b.Format);
        Assert.Equal(a.Output, b.Output);
        Assert.Equal("sarif", b.Format);
    }

    [Fact]
    public void LastValueWins()
    {
        var o = Ok("lint", "docs", "--format", "json", "--format=text", "--fail-on", "error", "--fail-on", "warn");
        Assert.Equal("text", o.Format);
        Assert.Equal("warn", o.FailOn);
    }

    [Fact]
    public void AllLintOptions()
    {
        var o = Ok("lint", "a.md", "b.mmd", "--config", "cfg.json", "--fail-on", "never", "--min-score", "80", "--no-gitignore", "--quiet", "--color", "always");
        Assert.Equal(new[] { "a.md", "b.mmd" }, o.Positionals);
        Assert.Equal("cfg.json", o.Config);
        Assert.Equal("never", o.FailOn);
        Assert.Equal(80, o.MinScore);
        Assert.True(o.NoGitIgnore);
        Assert.True(o.Quiet);
        Assert.Equal("always", o.Color);
    }

    [Fact]
    public void FailOn_WarningIsNormalizedToWarn() => Assert.Equal("warn", Ok("lint", "x", "--fail-on=warning").FailOn);

    [Theory]
    [InlineData("--min-score", "101")]
    [InlineData("--min-score", "-1")]
    [InlineData("--min-score", "abc")]
    [InlineData("--fail-on", "sometimes")]
    [InlineData("--color", "rainbow")]
    [InlineData("--format", "xml")]
    public void InvalidLintValues(string option, string value) => Bad("lint", "docs", option, value);

    [Fact]
    public void DiffOptions()
    {
        var o = Ok("diff", "git:main", "docs/a.md", "--file", "docs/a.md", "--fail-on-change", "--repo", "..", "--format", "md");
        Assert.Equal("docs/a.md", o.File);
        Assert.True(o.FailOnChange);
        Assert.Equal("..", o.Repo);
        Assert.Equal("md", o.Format);
        Bad("diff", "a", "b", "--format", "sarif");
    }

    [Fact]
    public void BatchExportOptions()
    {
        var o = Ok("batch-export", "docs", "--formats", "svg, png,html", "--theme", "dark", "--scale", "3", "--renderer", "chrome",
            "--browser", "/usr/bin/chromium", "--diagrams-only", "--output", "site");
        Assert.Equal(new[] { "svg", "png", "html" }, o.Formats);
        Assert.Equal("dark", o.Theme);
        Assert.Equal(3, o.Scale);
        Assert.Equal(CliRendererKind.Chrome, o.Renderer);
        Assert.True(o.RendererSpecified);
        Assert.Equal("/usr/bin/chromium", o.Browser);
        Assert.True(o.DiagramsOnly);
        Assert.Equal("site", o.Output);
    }

    [Fact]
    public void BatchExport_Defaults()
    {
        var o = Ok("batch-export", "docs");
        Assert.Equal(new[] { "html", "md" }, o.Formats);
        Assert.Equal(2, o.Scale);
        Assert.Equal(CliRendererKind.Auto, o.Renderer);
        Assert.False(o.RendererSpecified);
    }

    [Theory]
    [InlineData("--scale", "0")]
    [InlineData("--scale", "5")]
    [InlineData("--renderer", "firefox")]
    [InlineData("--formats", "svg,gif")]
    [InlineData("--formats", ",")]
    public void InvalidBatchValues(string option, string value) => Bad("batch-export", "docs", option, value);

    [Fact]
    public void UnknownOption_SuggestsTheClosest()
    {
        var r = Bad("lint", "docs", "--fromat", "json");
        Assert.Contains("--fromat", r.Error);
        Assert.Equal("--format", r.Suggestion);
        Assert.Equal("--fail-on", Bad("lint", "docs", "--fail-of", "warn").Suggestion);
    }

    [Fact]
    public void UnknownOption_FarAway_HasNoSuggestion() => Assert.Null(Bad("lint", "docs", "--completely-different").Suggestion);

    [Fact]
    public void UnknownCommand_SuggestsTheClosest()
    {
        Assert.Equal("lint", Bad("lnit", "docs").Suggestion);
        Assert.Equal("validate", Bad("valdate").Suggestion);
        Assert.Null(Bad("bogus").Suggestion);
    }

    [Fact]
    public void OptionNotValidForTheCommand_IsAnError()
    {
        Bad("lint", "docs", "--formats", "svg");
        Bad("diff", "a", "b", "--min-score", "10");
        Bad("version", "--fail-on-change");
    }

    [Fact]
    public void ValueOption_WithoutValue_IsAnError() => Bad("lint", "docs", "--format");

    [Fact]
    public void Flag_WithValue_IsAnError() => Bad("lint", "docs", "--quiet=yes");

    [Fact]
    public void DoubleDash_EndsOptions()
    {
        var o = Ok("lint", "--", "--weird-file-name.md", "-x.md");
        Assert.Equal(new[] { "--weird-file-name.md", "-x.md" }, o.Positionals);
    }

    [Fact]
    public void HelpForACommand()
    {
        var o = Ok("lint", "--help");
        Assert.Equal(CliCommand.Help, o.Command);
        Assert.Equal("lint", o.HelpTopic);
        Assert.Equal("diff", Ok("help", "diff").HelpTopic);
        Bad("help", "nope");
    }

    [Fact]
    public void ShortOutputAlias() => Assert.Equal("r.txt", Ok("lint", "x", "-o", "r.txt").Output);

    [Fact]
    public void Resolve_IsRelativeToTheWorkingDirectory()
    {
        var o = Ok("lint", "docs/a.md");
        Assert.Equal(Path.GetFullPath(Path.Combine(Cwd, "docs/a.md")), o.Resolve("docs/a.md"));
        Assert.Equal(Cwd, o.WorkingDirectory);
    }

    [Theory]
    [InlineData("kitten", "sitting", 3)]
    [InlineData("", "abc", 3)]
    [InlineData("lint", "lint", 0)]
    [InlineData("--fromat", "--format", 2)]
    public void Levenshtein(string a, string b, int expected) => Assert.Equal(expected, CliArguments.Levenshtein(a, b));

    [Fact]
    public void ExitCodes_ArePinned()
    {
        Assert.Equal(0, CliExitCodes.Ok);
        Assert.Equal(1, CliExitCodes.Findings);
        Assert.Equal(2, CliExitCodes.UsageOrIo);
    }
}
