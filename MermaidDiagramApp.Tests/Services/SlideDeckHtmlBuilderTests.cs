using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for SlideDeckHtmlBuilder: a self-contained offline deck (no external URLs), embedded SVGs
/// with per-slide id prefixes, the inline Mermaid fallback, Theme Studio colours and print CSS.
/// </summary>
public sealed class SlideDeckHtmlBuilderTests
{
    private const string Doc =
        "# Intro\nWelcome to the **talk**.\n\n---\n\n## Flow\n```mermaid\ngraph TD\n  A-->B\n```\n\n---\n\n## Seq\n```mermaid\nsequenceDiagram\n  A->>B: hi\n```\n";

    private static SlideDeck Deck(string text = Doc) => SlideSplitter.Split(text, ContentType.Markdown);

    private static ThemePreset Preset(string id) => ThemePresetService.BuiltIns.Single(p => p.Id == id);

    [Fact]
    public void Build_IsSelfContained_NoExternalUrls()
    {
        var html = SlideDeckHtmlBuilder.Build(Deck(), new SlideDeckOptions { MermaidScript = "window.mermaid = {};" });

        Assert.DoesNotContain("http", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("src=\"", html);
        Assert.StartsWith("<!DOCTYPE html>", html);
    }

    [Fact]
    public void Build_OneSectionPerSlide_FirstActive()
    {
        var deck = Deck();
        var html = SlideDeckHtmlBuilder.Build(deck, new SlideDeckOptions());

        Assert.Equal(3, deck.Count);
        Assert.Equal(deck.Count, Regex.Matches(html, "<section class=\"slide").Count);
        Assert.Contains("<section class=\"slide active\" id=\"slide-1\"", html);
        Assert.Contains("id=\"slide-3\"", html);
        Assert.Contains($"data-start-line=\"{deck.Slides[1].StartLine}\"", html);
        Assert.Contains("<strong>talk</strong>", html);
        Assert.Contains("1 / 3", html);
    }

    [Fact]
    public void Build_EmbedsRenderedSvgs_WithPerSlidePrefixedIds()
    {
        const string svg = "<svg id=\"mermaid-1\"><defs><marker id=\"arrow\"/></defs><path marker-end=\"url(#arrow)\"/><style>#mermaid-1 .node{fill:red}</style></svg>";
        var html = SlideDeckHtmlBuilder.Build(Deck(), new SlideDeckOptions
        {
            RenderedSvgs = new Dictionary<int, string> { [0] = svg, [1] = svg }
        });

        Assert.Contains("id=\"s2d1-mermaid-1\"", html);
        Assert.Contains("id=\"s3d1-mermaid-1\"", html);
        Assert.Contains("url(#s2d1-arrow)", html);
        Assert.Contains("#s3d1-mermaid-1 .node", html);
        Assert.DoesNotContain("id=\"mermaid-1\"", html);
        Assert.DoesNotContain("<pre class=\"mermaid\">", html);
        Assert.DoesNotContain("mermaid.initialize", html);
        Assert.Equal(2, Regex.Matches(html, "<div class=\"diagram\">").Count);
    }

    [Fact]
    public void Build_MissingSvg_FallsBackToInlineMermaid_WithEscapedScript()
    {
        var html = SlideDeckHtmlBuilder.Build(Deck(), new SlideDeckOptions
        {
            RenderedSvgs = new Dictionary<int, string> { [0] = "<svg id=\"x\"></svg>" },
            MermaidScript = "var a = '</script>'; var b = '</SCRIPT>';"
        });

        Assert.Contains("<div class=\"diagram\"><svg id=\"s2d1-x\"></svg></div>", html);
        Assert.Contains("<pre class=\"mermaid\">sequenceDiagram\n  A-&gt;&gt;B: hi</pre>", html);
        Assert.Contains("var a = '<\\/script>'; var b = '<\\/script>';", html);
        Assert.Contains("mermaid.initialize(", html);
        Assert.Contains("mermaid.run()", html);
        Assert.DoesNotContain(SlideDeckHtmlBuilder.MissingRendererNote, html);
    }

    [Fact]
    public void Build_FallbackWithoutScript_ShowsSourceAndNote()
    {
        var html = SlideDeckHtmlBuilder.Build(Deck(), new SlideDeckOptions());

        Assert.Contains("<pre class=\"mermaid\">graph TD\n  A--&gt;B</pre>", html);
        Assert.Contains(SlideDeckHtmlBuilder.MissingRendererNote, html);
        Assert.DoesNotContain("mermaid.initialize", html);
    }

    [Fact]
    public void Build_DefaultPreset_InitializesMermaidDefaultTheme_StrictSecurity()
    {
        var html = SlideDeckHtmlBuilder.Build(Deck(), new SlideDeckOptions { MermaidScript = "/*m*/" });

        Assert.Contains("\"theme\":\"default\"", html);
        Assert.Contains("\"securityLevel\":\"strict\"", html);
        Assert.Contains("\"startOnLoad\":false", html);
        Assert.DoesNotContain("themeVariables", html);
    }

    [Fact]
    public void Build_CustomPreset_UsesBaseThemeVariablesAndColours()
    {
        var theme = MermaidThemeConfigBuilder.ForExport(Preset("builtin-forest-sketch"));
        var html = SlideDeckHtmlBuilder.Build(Deck(), new SlideDeckOptions { Theme = theme, MermaidScript = "/*m*/" });

        Assert.Contains("\"theme\":\"base\"", html);
        Assert.Contains("\"securityLevel\":\"strict\"", html);
        Assert.Contains("\"look\":\"handDrawn\"", html);
        Assert.Contains("themeVariables", html);
        Assert.Contains($"--slide-bg: {theme.Background}", html);
        Assert.Contains($"--accent: {theme.ThemeVariables["lineColor"]}", html);
    }

    [Fact]
    public void DeckCss_DefaultPreset_IsAWhiteGithubLikeDeck()
    {
        var css = SlideDeckHtmlBuilder.DeckCss(MermaidThemeConfigBuilder.ForExport(ThemePresetService.DefaultPreset));

        Assert.Contains("--slide-bg: #FFFFFF", css);
        Assert.Contains("--slide-fg: #24292F", css);
        Assert.Contains("--accent: " + SlideDeckHtmlBuilder.DefaultAccent, css);
        Assert.Contains("--slide-font: " + SlideDeckHtmlBuilder.DefaultFontStack, css);
    }

    [Fact]
    public void DeckCss_DarkPreset_UsesDarkPaletteAndPresetFont()
    {
        var theme = MermaidThemeConfigBuilder.ForExport(Preset("builtin-midnight-neon"));
        var css = SlideDeckHtmlBuilder.DeckCss(theme);

        Assert.True(theme.IsDark);
        Assert.Contains("--slide-bg: #0B0D12", css);
        Assert.Contains("--accent: #00E5FF", css);
        Assert.Contains("--slide-font: 'Cascadia Code', Consolas, monospace", css);
    }

    [Fact]
    public void DeckCss_SanitizesUnsafeValues()
    {
        var theme = MermaidThemeConfigBuilder.ForExport(ThemePresetService.DefaultPreset) with
        {
            Background = "red;}</style><script>",
            FontFamily = "Evil</style>{x}; font"
        };
        var css = SlideDeckHtmlBuilder.DeckCss(theme);

        Assert.DoesNotContain("</style>", css);
        Assert.Contains("--slide-bg: #FFFFFF", css);
        Assert.Contains("--slide-font: Evilstylex font", css);
    }

    [Fact]
    public void Build_HasPrintLayout_SlidesLaidOut_AndReducedMotion()
    {
        var html = SlideDeckHtmlBuilder.Build(Deck(), new SlideDeckOptions());

        Assert.Contains("@media print { .slide { position: static; visibility: visible; page-break-after: always; break-after: page; height: 100vh; } .deck-chrome { display:none } }", html);
        Assert.Contains("prefers-reduced-motion: reduce", html);
        Assert.Contains("visibility: hidden", html);
        Assert.DoesNotContain("display: none", html);
        Assert.Contains("class=\"deck-chrome\" id=\"deck-counter\"", html);
        Assert.Contains("id=\"deck-progress-bar\"", html);
    }

    [Fact]
    public void DeckScript_IsSmall_AndHandlesKeysHashAndEdges()
    {
        Assert.True(SlideDeckHtmlBuilder.DeckScript.Length < 4096, $"Deck script is {SlideDeckHtmlBuilder.DeckScript.Length} chars");
        foreach (var token in new[] { "ArrowRight", "ArrowLeft", "ArrowUp", "ArrowDown", "PageDown", "PageUp", "Home", "End", "Backspace", "Enter", "shiftKey", "hashchange", "#/", "0.8", "0.2", "' / '" })
        {
            Assert.Contains(token, SlideDeckHtmlBuilder.DeckScript);
        }
        Assert.Contains(SlideDeckHtmlBuilder.DeckScript, SlideDeckHtmlBuilder.Build(Deck(), new SlideDeckOptions()));
    }

    [Fact]
    public void Build_TitleIsEncoded_AndFallsBack()
    {
        var html = SlideDeckHtmlBuilder.Build(Deck(), new SlideDeckOptions { Title = "A <b>&</b> B" });
        Assert.Contains("<title>A &lt;b&gt;&amp;&lt;/b&gt; B</title>", html);

        var fromFrontMatter = SlideDeckHtmlBuilder.Build(SlideSplitter.Split("---\ntitle: Deck T\n---\n# x", ContentType.Markdown), new SlideDeckOptions());
        Assert.Contains("<title>Deck T</title>", fromFrontMatter);

        Assert.Contains("<title>Presentation</title>", SlideDeckHtmlBuilder.Build(SlideSplitter.Split("# x", ContentType.Markdown), new SlideDeckOptions()));
    }

    [Fact]
    public void Build_RawHtmlInMarkdownIsEscaped()
    {
        var html = SlideDeckHtmlBuilder.Build(SlideSplitter.Split("# x\n\n<script>alert(1)</script>", ContentType.Markdown), new SlideDeckOptions());

        Assert.DoesNotContain("<script>alert", html);
    }

    [Fact]
    public void Build_EmbedsLocalImages()
    {
        var path = OperatingSystem.IsWindows() ? @"C:\img\pic.png" : "/img/pic.png";
        var deck = SlideSplitter.Split($"# x\n\n![pic]({path.Replace('\\', '/')})", ContentType.Markdown);
        var html = SlideDeckHtmlBuilder.Build(deck, new SlideDeckOptions { LoadLocalImage = _ => new byte[] { 1, 2, 3 } });

        Assert.Contains("data:image/png;base64,AQID", html);
    }

    [Fact]
    public void Build_EmptyDeck_StillProducesAValidPage()
    {
        var html = SlideDeckHtmlBuilder.Build(SlideSplitter.Split("", ContentType.Markdown), new SlideDeckOptions());

        Assert.Contains("0 / 0", html);
        Assert.DoesNotContain("<section", html);
    }

    [Fact]
    public void Build_MermaidFileDeck_RendersTheDiagram()
    {
        var deck = SlideSplitter.Split("graph TD\n  A-->B", ContentType.Mermaid);
        var html = SlideDeckHtmlBuilder.Build(deck, new SlideDeckOptions { RenderedSvgs = new Dictionary<int, string> { [0] = "<svg id=\"g\"></svg>" } });

        Assert.Contains("<svg id=\"s1d1-g\"></svg>", html);
    }

    [Theory]
    [InlineData(@"C:\docs\talk.md", "talk.deck.html")]
    [InlineData("/home/u/flow.mmd", "flow.deck.html")]
    [InlineData(null, "Presentation.deck.html")]
    [InlineData("   ", "Presentation.deck.html")]
    public void GetSuggestedFileName_UsesTheStem(string? path, string expected)
    {
        // Backslash paths only split into folders on Windows
        if (path != null && path.Contains('\\') && !OperatingSystem.IsWindows()) expected = Path.GetFileNameWithoutExtension(path) + ".deck.html";
        Assert.Equal(expected, SlideDeckHtmlBuilder.GetSuggestedFileName(path));
    }
}
