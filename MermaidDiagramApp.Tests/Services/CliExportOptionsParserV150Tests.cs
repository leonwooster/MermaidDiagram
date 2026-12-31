using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.5 command-line additions: <c>--theme</c> / <c>-t</c> (all forms, missing value, duplicates,
/// resolving against presets with exit code 2 for unknown names) and <c>--format deck</c>.
/// </summary>
public sealed class CliExportOptionsParserV150Tests : IDisposable
{
    private static readonly string Cwd = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "cli-cwd-v150"));
    private static readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        Path.Combine(Cwd, "talk.md"),
        Path.Combine(Cwd, "flow.mmd")
    };

    private readonly string _themesFolder;

    public CliExportOptionsParserV150Tests()
    {
        _themesFolder = Path.Combine(Path.GetTempPath(), "CliExportV150Themes", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_themesFolder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_themesFolder, recursive: true); } catch { /* best effort */ }
    }

    private static CliExportParseResult Parse(params string[] args) =>
        CliExportOptionsParser.Parse(args, Cwd, fileExists: Files.Contains, directoryExists: _ => false);

    private static void AssertUsageError(CliExportParseResult result, string expectedMessagePart)
    {
        Assert.True(result.IsExportMode);
        Assert.False(result.IsValid);
        Assert.Equal(CliExportOptionsParser.ExitUsageError, result.ExitCode);
        Assert.Contains(expectedMessagePart, result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Null(result.ToRequest());
    }

    #region --theme

    [Theory]
    [InlineData("--theme", "forest-sketch")]
    [InlineData("-t", "forest-sketch")]
    [InlineData("--THEME", "forest-sketch")]
    [InlineData("--theme=forest-sketch")]
    [InlineData("--theme=\"forest-sketch\"")]
    [InlineData("\"--theme=forest-sketch\"")]
    public void Theme_AllForms_AreParsedAndPassedToTheRequest(params string[] themeArgs)
    {
        var result = Parse(new[] { "--export", "talk.md", "--format", "html" }.Concat(themeArgs).ToArray());

        Assert.True(result.IsValid, result.ErrorMessage);
        Assert.Equal("forest-sketch", result.ThemePreset);
        Assert.Equal("forest-sketch", result.ToRequest()!.ThemePresetId);
    }

    [Fact]
    public void Theme_CanComeFirst_AndKeepsSpacesInNames()
    {
        var result = Parse("-t", "Forest Sketch", "-e", "talk.md", "-f", "deck");

        Assert.True(result.IsValid);
        Assert.Equal("Forest Sketch", result.ThemePreset);
        Assert.Equal(BatchExportFormat.Deck, result.Format);
    }

    [Fact]
    public void Theme_Omitted_IsNull()
    {
        var result = Parse("--export", "talk.md", "--format", "html");

        Assert.True(result.IsValid);
        Assert.Null(result.ThemePreset);
        Assert.Null(result.ToRequest()!.ThemePresetId);
    }

    [Theory]
    [InlineData("--export", "talk.md", "--format", "html", "--theme")]
    [InlineData("--export", "talk.md", "--theme", "--format", "html")]
    [InlineData("--export", "talk.md", "--format", "html", "--theme=")]
    [InlineData("--export", "talk.md", "--format", "html", "-t", "-o")]
    public void Theme_MissingValue_IsAUsageError(params string[] args)
    {
        AssertUsageError(Parse(args), "--theme needs a value");
    }

    [Fact]
    public void Theme_GivenTwice_IsAUsageError()
    {
        AssertUsageError(Parse("--export", "talk.md", "-f", "html", "--theme", "a", "-t", "b"), "--theme was given more than once");
    }

    [Fact]
    public void ShortThemeAlias_HasNoEqualsForm()
    {
        AssertUsageError(Parse("--export", "talk.md", "-f", "html", "-t=forest"), "Unknown option");
    }

    [Fact]
    public void UsageText_DocumentsThemeAndDeck()
    {
        Assert.Contains("--theme <preset>", CliExportOptionsParser.UsageText);
        Assert.Contains("-t, --theme", CliExportOptionsParser.UsageText);
        Assert.Contains("html|svg|png|pdf|deck", CliExportOptionsParser.UsageText);
    }

    [Fact]
    public void NotExportMode_HasNoTheme()
    {
        Assert.Null(CliExportParseResult.NotExportMode.ThemePreset);
    }

    #endregion

    #region --format deck

    [Theory]
    [InlineData("deck")]
    [InlineData("slides")]
    [InlineData("Deck")]
    public void FormatDeck_IsAccepted(string format)
    {
        var result = Parse("--export", "talk.md", "--format", format);

        Assert.True(result.IsValid);
        Assert.Equal(BatchExportFormat.Deck, result.Format);
        Assert.Equal(CliExportOptionsParser.ExitSuccess, result.ExitCode);
    }

    [Fact]
    public void FormatDeck_WithDiagramsOnlyAndOutput()
    {
        var result = Parse("-e", "talk.md", "-f", "deck", "--diagrams-only", "-o", "out/talk.deck.html");

        var request = result.ToRequest()!;
        Assert.Equal(BatchExportFormat.Deck, request.Format);
        Assert.True(request.DiagramsOnly);
        Assert.EndsWith("talk.deck.html", request.OutputPath);
    }

    [Fact]
    public void UnsupportedFormat_MessageListsDeck()
    {
        // pptx became a supported format in v1.6
        AssertUsageError(Parse("--export", "talk.md", "--format", "gif"), "html, svg, png, pdf, deck, pptx or pack");
    }

    #endregion

    #region Resolving the theme

    [Theory]
    [InlineData(null, "builtin-default")]
    [InlineData("", "builtin-default")]
    [InlineData("default", "builtin-default")]
    [InlineData("forest-sketch", "builtin-forest-sketch")]
    [InlineData("builtin-midnight-neon", "builtin-midnight-neon")]
    [InlineData("warm paper", "builtin-warm-paper")]
    public void TryResolveTheme_KnownValues(string? value, string expectedId)
    {
        var presets = new ThemePresetService(_themesFolder, null);

        Assert.True(CliExportOptionsParser.TryResolveTheme(value, presets, out var preset, out var error));
        Assert.Equal(expectedId, preset.Id);
        Assert.Null(error);
    }

    [Fact]
    public void TryResolveTheme_CustomPresetFromThemesJson()
    {
        File.WriteAllText(Path.Combine(_themesFolder, "themes.json"), """{ "version": 1, "presets": [ { "id": "custom-team01", "name": "Team Blue" } ] }""");
        var presets = new ThemePresetService(_themesFolder, null);

        Assert.True(CliExportOptionsParser.TryResolveTheme("custom-team01", presets, out var byId, out _));
        Assert.True(CliExportOptionsParser.TryResolveTheme("TEAM BLUE", presets, out var byName, out _));
        Assert.Equal("custom-team01", byId.Id);
        Assert.Equal("custom-team01", byName.Id);
    }

    [Fact]
    public void TryResolveTheme_Unknown_ListsAvailableThemes()
    {
        File.WriteAllText(Path.Combine(_themesFolder, "themes.json"), """{ "presets": [ { "id": "custom-team01", "name": "Team Blue" } ] }""");
        var presets = new ThemePresetService(_themesFolder, null);

        Assert.False(CliExportOptionsParser.TryResolveTheme(" neon ", presets, out var preset, out var error));
        Assert.Equal(ThemePresetService.DefaultPresetId, preset.Id);
        Assert.Equal("Unknown theme 'neon'. Available: default, slate-editorial, forest-sketch, midnight-neon, warm-paper, high-contrast, custom-team01", error);
    }

    [Fact]
    public void TryResolveTheme_NullService_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => CliExportOptionsParser.TryResolveTheme("x", null!, out _, out _));
    }

    #endregion
}
