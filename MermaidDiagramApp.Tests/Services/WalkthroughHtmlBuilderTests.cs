using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class WalkthroughHtmlBuilderTests
{
    private const string Svg =
        "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 200 100\" aria-roledescription=\"flowchart-v2\">" +
        "<g class=\"node\" data-ast=\"n:A\"><rect x=\"0\" y=\"0\" width=\"40\" height=\"20\"/><text>A</text></g>" +
        "<g class=\"edge\" data-ast=\"e:A>B\"><path d=\"M40 10 L100 10\"/></g>" +
        "<g class=\"node\" data-ast=\"n:B\"><rect x=\"100\" y=\"0\" width=\"40\" height=\"20\"/><text>B</text></g>" +
        "</svg>";

    private const string Source =
        "flowchart LR\n A --> B\n" +
        " %% @note Intro <b>bold</b> & \"quoted\"\n" +
        " %% @step title=\"Start <script>alert(1)</script>\" show=A\n" +
        " %% @note Note with </script><script>alert(2)</script> inside\n" +
        " %% @step show=A>B,B\n" +
        " %% @step title=\"Whole picture\" show=* focus=none zoom=fit";

    private static WalkthroughDocument Doc() => WalkthroughDirectiveParser.Parse(Source, 0);

    private static string Build(WalkthroughExportOptions? o = null, string svg = Svg) =>
        WalkthroughHtmlBuilder.Build(Doc(), svg, o ?? new WalkthroughExportOptions { Title = "My <Title> & co" });

    private static string DataBlock(string html)
    {
        var match = Regex.Match(html, "<script type=\"application/json\" id=\"mdd-walkthrough-data\">(.*?)</script>", RegexOptions.Singleline);
        Assert.True(match.Success);
        return match.Groups[1].Value;
    }

    private static string[] InlineScripts(string html) =>
        Regex.Matches(html, "<script>(.*?)</script>", RegexOptions.Singleline).Select(m => m.Groups[1].Value).ToArray();

    [Fact]
    public void Csp_IsExactLiteral()
    {
        var digest = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(WalkthroughPlayerAssets.Script)));
        Assert.Equal(
            "default-src 'none'; script-src 'sha256-" + digest + "'; style-src 'unsafe-inline'; img-src data:; connect-src 'none'; base-uri 'none'; form-action 'none'",
            WalkthroughHtmlBuilder.ContentSecurityPolicy);
        Assert.Equal("sha256-" + digest, WalkthroughHtmlBuilder.ScriptHash);
    }

    [Fact]
    public void Csp_MetaIsInTheHead_Verbatim()
    {
        var html = Build();
        var head = html.Substring(0, html.IndexOf("</head>", StringComparison.Ordinal));
        Assert.Contains("<meta http-equiv=\"Content-Security-Policy\" content=\"" + WalkthroughHtmlBuilder.ContentSecurityPolicy + "\">", head);
    }

    [Fact]
    public void Csp_HashMatchesTheOnlyInlineScript()
    {
        var html = Build();
        var scripts = InlineScripts(html);
        Assert.Single(scripts);
        var digest = "sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(scripts[0])));
        Assert.Equal(WalkthroughHtmlBuilder.ScriptHash, digest);
        Assert.Contains("script-src '" + digest + "'", html);
    }

    [Fact]
    public void NoExternalScriptsOrNetwork()
    {
        var html = Build();
        Assert.DoesNotContain("<script src", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("http://", html.Replace("http://www.w3.org/", string.Empty), StringComparison.Ordinal);
        Assert.DoesNotContain("https://", html, StringComparison.Ordinal);
        Assert.DoesNotContain("mermaid.min.js", html);
    }

    [Theory]
    [InlineData("innerHTML")]
    [InlineData("outerHTML")]
    [InlineData("eval(")]
    [InlineData("new Function")]
    [InlineData("fetch(")]
    [InlineData("XMLHttpRequest")]
    [InlineData("WebSocket")]
    [InlineData("document.write")]
    [InlineData("insertAdjacentHTML")]
    [InlineData("</script")]
    [InlineData("setTimeout(\"")]
    public void PlayerScript_HasNoDangerousSinks(string sink) =>
        Assert.DoesNotContain(sink, WalkthroughPlayerAssets.Script, StringComparison.Ordinal);

    [Fact]
    public void PlayerScript_AtMost8KB() =>
        Assert.True(Encoding.UTF8.GetByteCount(WalkthroughPlayerAssets.Script) <= WalkthroughPlayerAssets.MaxScriptBytes);

    [Theory]
    [InlineData("ArrowRight")]
    [InlineData("ArrowDown")]
    [InlineData("PageDown")]
    [InlineData("Enter")]
    [InlineData("ArrowLeft")]
    [InlineData("ArrowUp")]
    [InlineData("PageUp")]
    [InlineData("Backspace")]
    [InlineData("'Home'")]
    [InlineData("'End'")]
    [InlineData("'Escape'")]
    [InlineData("k==='n'")]
    [InlineData("k==='f'")]
    [InlineData("e.shiftKey")]
    [InlineData("hashchange")]
    [InlineData("'#/'")]
    [InlineData("prefers-reduced-motion")]
    [InlineData("mdd-walkthrough-data")]
    [InlineData("textContent")]
    [InlineData("350ms")]
    public void PlayerScript_ImplementsKeysAndRouting(string literal) =>
        Assert.Contains(literal, WalkthroughPlayerAssets.Script, StringComparison.Ordinal);

    [Fact]
    public void Title_IsEscaped()
    {
        var html = Build();
        Assert.Contains("<title>My &lt;Title&gt; &amp; co</title>", html);
        Assert.DoesNotContain("<Title>", html);
    }

    [Fact]
    public void Title_FallsBackToDocumentTitle()
    {
        var html = Build(new WalkthroughExportOptions());
        Assert.Contains("<title>Diagram 1</title>", html);
    }

    [Fact]
    public void StepTitlesAndNotes_AreEscapedInMarkup()
    {
        var html = Build();
        Assert.Contains("Start &lt;script&gt;alert(1)&lt;/script&gt;", html);
        Assert.Contains("Note with &lt;/script&gt;&lt;script&gt;alert(2)&lt;/script&gt; inside", html);
        Assert.Contains("Intro &lt;b&gt;bold&lt;/b&gt; &amp; &quot;quoted&quot;", html);
        Assert.DoesNotContain("<script>alert", html);
    }

    [Fact]
    public void DataJson_EscapesClosingTags_AndParses()
    {
        var data = DataBlock(Build());
        Assert.DoesNotContain("</", data);
        Assert.DoesNotContain("<script", data, StringComparison.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(data);
        var steps = doc.RootElement.GetProperty("steps");
        Assert.Equal(3, steps.GetArrayLength());
        Assert.Equal("Start <script>alert(1)</script>", steps[0].GetProperty("title").GetString());
        Assert.Equal("Note with </script><script>alert(2)</script> inside", steps[0].GetProperty("notes").GetString());
        Assert.Equal("My <Title> & co", doc.RootElement.GetProperty("title").GetString());
    }

    [Fact]
    public void ExactlyTwoScriptElements()
    {
        var html = Build();
        Assert.Equal(2, Regex.Matches(html, "<script", RegexOptions.IgnoreCase).Count);
    }

    [Fact]
    public void ExcludingNotes_DropsNotesEverywhere()
    {
        var html = Build(new WalkthroughExportOptions { IncludeNotes = false });
        Assert.DoesNotContain("Note with", html);
        Assert.DoesNotContain("Intro", html);
        Assert.DoesNotContain("id=\"wt-notes\"", html);
        using var doc = JsonDocument.Parse(DataBlock(html));
        Assert.False(doc.RootElement.GetProperty("includeNotes").GetBoolean());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("steps")[0].GetProperty("notes").ValueKind);
    }

    [Fact]
    public void IncludingNotes_HasDrawer()
    {
        var html = Build();
        Assert.Contains("<aside id=\"wt-notes\" class=\"wt-notes\" aria-label=\"Speaker notes\" hidden></aside>", html);
        Assert.Contains("id=\"wt-notes-btn\"", html);
    }

    [Theory]
    [InlineData(true, "data-theme=\"dark\"")]
    [InlineData(false, "data-theme=\"light\"")]
    public void DarkOption(bool dark, string expected) =>
        Assert.Contains(expected, Build(new WalkthroughExportOptions { Dark = dark }));

    [Fact]
    public void Svg_IsSanitized_KeepsDataAst()
    {
        var hostile = Svg.Replace("</svg>", "<script>alert(3)</script><g onclick=\"alert(4)\" data-ast=\"n:C\"/><foreignObject><div>x</div></foreignObject></svg>");
        var html = Build(svg: hostile);
        Assert.DoesNotContain("alert(3)", html);
        Assert.DoesNotContain("onclick", html);
        Assert.DoesNotContain("<div>x</div>", html);
        Assert.Contains("data-ast=\"n:A\"", html);
        Assert.Contains("data-ast=\"n:C\"", html);
    }

    [Fact]
    public void Svg_UsesSnapshotProfileOutput()
    {
        var expected = SvgSanitizer.Sanitize(Svg, SvgSanitizeProfile.Snapshot).Svg!;
        Assert.Contains(expected, Build());
    }

    [Fact]
    public void AccessibleChrome()
    {
        var html = Build();
        Assert.Contains("role=\"region\" aria-label=\"Walkthrough\"", html);
        Assert.Contains("id=\"wt-caption\" aria-live=\"polite\"", html);
        Assert.Contains("role=\"progressbar\"", html);
        Assert.Contains("aria-valuemax=\"3\"", html);
        Assert.Contains("<div id=\"wt-counter\">1 / 3</div>", html);
    }

    [Fact]
    public void Noscript_ListsSteps()
    {
        var html = Build();
        var noscript = Regex.Match(html, "<noscript>(.*?)</noscript>", RegexOptions.Singleline).Groups[1].Value;
        Assert.Equal(3, Regex.Matches(noscript, "<li>").Count);
    }

    [Fact]
    public void TryBuild_NoSteps_Fails()
    {
        var empty = new WalkthroughDocument(0, "D", null, Array.Empty<WalkthroughStep>(), Array.Empty<string>());
        var result = WalkthroughHtmlBuilder.TryBuild(empty, Svg, new WalkthroughExportOptions());
        Assert.False(result.Success);
        Assert.Null(result.Html);
        Assert.False(WalkthroughHtmlBuilder.TryBuild(null, Svg, null).Success);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<html/>")]
    [InlineData("<svg><unclosed></svg>")]
    [InlineData("<!DOCTYPE svg [<!ENTITY x \"y\">]><svg xmlns=\"http://www.w3.org/2000/svg\">&x;</svg>")]
    public void TryBuild_BadSvg_Fails(string? svg)
    {
        var result = WalkthroughHtmlBuilder.TryBuild(Doc(), svg, new WalkthroughExportOptions());
        Assert.False(result.Success);
        Assert.False(string.IsNullOrEmpty(result.Error));
    }

    [Fact]
    public void TryBuild_SvgOver8MB_Fails()
    {
        var big = Svg.Replace("</svg>", "<!--" + new string('x', WalkthroughHtmlBuilder.MaxSvgBytes) + "--></svg>");
        var result = WalkthroughHtmlBuilder.TryBuild(Doc(), big, new WalkthroughExportOptions());
        Assert.False(result.Success);
        Assert.Contains("8 MB", result.Error);
    }

    [Fact]
    public void Build_Failure_Throws() =>
        Assert.Throws<InvalidOperationException>(() => WalkthroughHtmlBuilder.Build(Doc(), "", new WalkthroughExportOptions()));

    [Fact]
    public void TryBuild_ReportsUtf8Bytes()
    {
        var result = WalkthroughHtmlBuilder.TryBuild(Doc(), Svg, new WalkthroughExportOptions { Title = "Ünïcode ✓" });
        Assert.True(result.Success);
        Assert.Equal(Encoding.UTF8.GetByteCount(result.Html!), result.Bytes);
        Assert.True(result.Bytes <= WalkthroughHtmlBuilder.MaxOutputBytes);
    }

    [Fact]
    public void Caps_AreSpecValues()
    {
        Assert.Equal(8 * 1024 * 1024, WalkthroughHtmlBuilder.MaxSvgBytes);
        Assert.Equal(12 * 1024 * 1024, WalkthroughHtmlBuilder.MaxOutputBytes);
    }

    [Theory]
    [InlineData("flow", "flow.walkthrough.html")]
    [InlineData("a:b", "a_b.walkthrough.html")]
    [InlineData(null, "diagram.walkthrough.html")]
    public void SuggestFileName(string? stem, string expected) =>
        Assert.Equal(expected, WalkthroughHtmlBuilder.SuggestFileName(stem));

    [Fact]
    public void Build_IsDeterministic() => Assert.Equal(Build(), Build());

    [Fact]
    public void Css_HasWalkthroughTokensForBothThemes()
    {
        var css = WalkthroughPlayerAssets.Css;
        Assert.Contains("--mdd-wt-focus", css);
        Assert.Contains("--mdd-wt-dim-opacity", css);
        Assert.Contains("--mdd-wt-notes-bg", css);
        Assert.Contains("--mdd-wt-notes-fg", css);
        Assert.Contains("html[data-theme=\"dark\"]", css);
        Assert.Contains(".mdd-wt-hidden", css);
        Assert.Contains(".mdd-wt-dim", css);
        Assert.Contains(".mdd-wt-focus", css);
        Assert.DoesNotContain("</style", css);
    }
}
