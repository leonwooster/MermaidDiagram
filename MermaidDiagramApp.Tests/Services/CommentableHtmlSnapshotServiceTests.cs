using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Commentable HTML snapshot builder (spec §3.5.6): CSP with the viewer's script hash, no external URLs,
/// JSON data block that can't break out of its script element, XSS encoding, SVG re-sanitized,
/// sealed mode leaks nothing, caps, and TryExtractPayload round trips.
/// </summary>
public class CommentableHtmlSnapshotServiceTests
{
    private const string Pass = "correct horse battery staple";
    private const int Iter = SnapshotCrypto.MinIterations;
    private const string Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 200 100\"><rect x=\"10\" y=\"10\" width=\"50\" height=\"30\" fill=\"#eef\"/><text x=\"12\" y=\"30\">Start</text></svg>";
    private static readonly DateTimeOffset Created = new(2026, 12, 31, 10, 30, 0, TimeSpan.Zero);
    private static readonly string[] NamespaceUris =
    {
        "http://www.w3.org/2000/svg", "http://www.w3.org/1999/xlink", "http://www.w3.org/1999/xhtml", "http://www.w3.org/XML/1998/namespace",
    };

    private readonly CommentableHtmlSnapshotService _svc = new();

    private static SnapshotComment Comment(int n, string text = "Looks good", string author = "Dana", double x = 0.25, double y = 0.5, string? id = null) =>
        new(id ?? $"c{n:D7}", n, x, y, author, text, Created, Created.AddMinutes(n), false, null);

    private static SnapshotContent Content(string title = "Architecture review", string svg = Svg, string? source = "flowchart LR\n  A --> B",
        string? note = "Please check the edges", IReadOnlyList<SnapshotComment>? comments = null, string theme = "system",
        string snapshotId = "0123456789abcdef") =>
        new(title, svg, source, "flowchart", theme, note, comments ?? new[] { Comment(1), Comment(2, "Rename B", "Lee", 0.75, 0.25) },
            "1.8.0", Created, snapshotId);

    private string BuildPlain(SnapshotContent content)
    {
        var r = _svc.Build(content, new SnapshotBuildOptions());
        Assert.True(r.Success, r.Error);
        return r.Html!;
    }

    private string BuildSealed(SnapshotContent content)
    {
        var r = _svc.Build(content, new SnapshotBuildOptions(Pass, Iter));
        Assert.True(r.Success, r.Error);
        return r.Html!;
    }

    private static string DataBlock(string html)
    {
        var start = html.IndexOf("<script type=\"application/json\" id=\"", StringComparison.Ordinal);
        Assert.True(start >= 0);
        start = html.IndexOf('>', start) + 1;
        return html[start..html.IndexOf("</script>", start, StringComparison.Ordinal)];
    }

    private static string ViewerScriptText(string html)
    {
        var start = html.LastIndexOf("<script>", StringComparison.Ordinal) + "<script>".Length;
        return html[start..html.IndexOf("</script>", start, StringComparison.Ordinal)];
    }

    private static int Count(string haystack, string needle)
    {
        var n = 0;
        for (var i = haystack.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = haystack.IndexOf(needle, i + needle.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    private static string StripNamespaceUris(string html) =>
        NamespaceUris.Aggregate(html, (acc, ns) => acc.Replace(ns, string.Empty, StringComparison.Ordinal));

    // ------------------------------------------------------------------ CSP and script hash

    [Fact]
    public void Build_Plain_Succeeds_AndReportsUtf8Bytes()
    {
        var r = _svc.Build(Content(title: "Caf" + (char)0x00E9), new SnapshotBuildOptions());
        Assert.True(r.Success, r.Error);
        Assert.Null(r.Error);
        Assert.Equal(Encoding.UTF8.GetByteCount(r.Html!), r.Bytes);
    }

    [Fact]
    public void Html_ContainsCspMetaWithExactPolicy()
    {
        var html = BuildPlain(Content());
        Assert.Contains("<meta http-equiv=\"Content-Security-Policy\" content=\"" + CommentableHtmlSnapshotService.ContentSecurityPolicy + "\">", html);
        Assert.Equal(
            "default-src 'none'; script-src '" + CommentableHtmlSnapshotService.ScriptHash + "'; style-src 'unsafe-inline'; img-src data: blob:; " +
            "connect-src 'none'; font-src 'none'; object-src 'none'; frame-src 'none'; base-uri 'none'; form-action 'none'",
            CommentableHtmlSnapshotService.ContentSecurityPolicy);
    }

    [Fact]
    public void ScriptHash_MatchesTheEmbeddedScriptBytes()
    {
        var html = BuildPlain(Content());
        var script = ViewerScriptText(html);
        Assert.Equal(CommentableHtmlSnapshotService.ViewerScript, script);
        var expected = "sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script)));
        Assert.Equal(expected, CommentableHtmlSnapshotService.ScriptHash);
        Assert.Contains("script-src '" + expected + "'", html);
    }

    [Fact]
    public void Csp_ScriptSrcHasNoUnsafeInline_AndNetworkIsClosed()
    {
        var csp = CommentableHtmlSnapshotService.ContentSecurityPolicy;
        var directives = csp.Split(';').Select(d => d.Trim()).ToList();
        var scriptSrc = directives.Single(d => d.StartsWith("script-src ", StringComparison.Ordinal));
        Assert.DoesNotContain("unsafe-inline", scriptSrc);
        Assert.DoesNotContain("unsafe-eval", scriptSrc);
        Assert.Matches("^script-src 'sha256-[A-Za-z0-9+/]{43}='$", scriptSrc);
        foreach (var d in new[] { "default-src 'none'", "connect-src 'none'", "object-src 'none'", "frame-src 'none'", "base-uri 'none'", "form-action 'none'", "font-src 'none'" })
        {
            Assert.Contains(d, directives);
        }
    }

    [Fact]
    public void ViewerScript_IsHashStable_NoCarriageReturnsOrTagBreakers()
    {
        var script = CommentableHtmlSnapshotService.ViewerScript;
        Assert.True(script.Length > 10_000);
        Assert.DoesNotContain('\r', script);
        Assert.DoesNotContain("</script", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<!--", script);
        Assert.True(script.All(c => c < 128), "viewer script should be ASCII only");
        Assert.DoesNotContain('\r', CommentableHtmlSnapshotService.ViewerCss);
        Assert.DoesNotContain("</style", CommentableHtmlSnapshotService.ViewerCss, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("eval(")]
    [InlineData("new Function")]
    [InlineData("innerHTML")]
    [InlineData("outerHTML")]
    [InlineData("insertAdjacentHTML")]
    [InlineData("document.write")]
    [InlineData("fetch(")]
    [InlineData("XMLHttpRequest")]
    [InlineData("WebSocket")]
    [InlineData("sendBeacon")]
    [InlineData("EventSource")]
    [InlineData("import(")]
    [InlineData("setAttribute('on")]
    public void ViewerScript_HasNoDangerousOrNetworkApis(string api)
    {
        Assert.DoesNotContain(api, CommentableHtmlSnapshotService.ViewerScript);
    }

    [Fact]
    public void ViewerScript_ImplementsTheSpecifiedChecks()
    {
        var script = CommentableHtmlSnapshotService.ViewerScript;
        foreach (var needle in new[]
        {
            "DOMParser", "image/svg+xml", "importNode", "textContent", "isSecureContext", "crypto.subtle",
            "'PBKDF2'", "'AES-GCM'", "tagLength: 128", "normalize('NFC')", "mdd-snapshot-v1",
            "This snapshot is damaged.", "That passphrase didn\\'t unlock this snapshot.",
            "Open this file directly from disk or over https to unlock it.", "getRandomValues",
        })
        {
            Assert.Contains(needle, script);
        }
    }

    // ------------------------------------------------------------------ layout and URLs

    [Fact]
    public void Html_FollowsTheSpecifiedLayout()
    {
        var html = BuildPlain(Content(theme: "dark"));
        Assert.StartsWith("<!DOCTYPE html>\n<html lang=\"en\" data-theme=\"dark\">\n<head>\n<meta charset=\"utf-8\">\n", html);
        Assert.Contains("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">", html);
        Assert.Contains("<meta name=\"generator\" content=\"MermaidDiagram 1.8.0\">", html);
        Assert.Contains("<meta name=\"referrer\" content=\"no-referrer\">", html);
        Assert.Contains("<style>" + CommentableHtmlSnapshotService.ViewerCss + "</style>", html);
        Assert.Contains("<noscript>This review snapshot needs JavaScript.</noscript>\n<div id=\"mdd-app\" hidden></div>\n<script type=\"application/json\" id=\"mdd-snapshot-data\">", html);
        Assert.EndsWith("</script>\n</body>\n</html>\n", html);
        Assert.True(html.IndexOf("id=\"mdd-snapshot-data\"", StringComparison.Ordinal) < html.LastIndexOf("<script>", StringComparison.Ordinal));
        Assert.Equal(2, Count(html, "<script"));
        Assert.Equal(2, Count(html, "</script>"));
    }

    [Fact]
    public void PlainHtml_HasNoExternalUrlsOutsideSvgNamespaces()
    {
        var html = StripNamespaceUris(BuildPlain(Content()));
        Assert.DoesNotContain("http:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("//", html);
    }

    [Fact]
    public void SealedHtml_HasNoExternalUrls()
    {
        var html = BuildSealed(Content());
        Assert.DoesNotContain("http:", StripNamespaceUris(html), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https:", html, StringComparison.OrdinalIgnoreCase);
        var withoutData = html.Replace(DataBlock(html), string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("//", StripNamespaceUris(withoutData));
    }

    [Fact]
    public void ViewerAssets_HaveNoUrlsExceptNamespaceConstants()
    {
        var script = StripNamespaceUris(CommentableHtmlSnapshotService.ViewerScript);
        Assert.DoesNotContain("http:", script);
        Assert.DoesNotContain("https:", script);
        Assert.DoesNotContain("//", script);
        Assert.DoesNotContain("url(", CommentableHtmlSnapshotService.ViewerCss);
        Assert.DoesNotContain("@import", CommentableHtmlSnapshotService.ViewerCss);
    }

    // ------------------------------------------------------------------ data block and XSS

    [Fact]
    public void DataBlock_CannotContainScriptClose()
    {
        const string evil = "</script><script>alert(1)</script>";
        var html = BuildPlain(Content(title: evil, note: evil, source: evil,
            svg: "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><text>" + "&lt;/script&gt;" + "</text></svg>",
            comments: new[] { Comment(1, evil, "</script>") }));
        var data = DataBlock(html);
        Assert.DoesNotContain("</", data);
        Assert.DoesNotContain("<", data);
        Assert.DoesNotContain(">", data);
        Assert.Contains("\\u003C/script\\u003E", data, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, Count(html, "</script>"));
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("\"><svg onload=alert(1)>")]
    [InlineData("</script><script>alert(1)</script>")]
    [InlineData("'-alert(1)-'")]
    [InlineData("<!-- <img src=x onerror=alert(1)>")]
    [InlineData("\u2028\u2029</title><img src=x>")]
    public void XssPayloads_InEveryField_AreEncoded(string payload)
    {
        var html = BuildPlain(Content(title: "T " + payload, note: payload, source: payload, comments: new[] { Comment(1, payload, "a" + payload[..System.Math.Min(payload.Length, 40)]) }));
        Assert.Equal(2, Count(html, "<script"));
        Assert.Equal(2, Count(html, "</script>"));
        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("<svg onload", html);
        Assert.Equal(1, Count(html, "</title>"));
    }

    [Fact]
    public void Title_IsHtmlEncodedInTitleElement()
    {
        var html = BuildPlain(Content(title: "A & B <img src=x onerror=alert(1)> \"q\" 'x'"));
        Assert.Contains("<title>A &amp; B &lt;img src=x onerror=alert(1)&gt; &quot;q&quot; &#39;x&#39;</title>", html);
    }

    [Fact]
    public void Title_ControlCharactersAreFlattened()
    {
        var r = _svc.Build(Content(title: "  Line one\nLine\ttwo\r\n "), new SnapshotBuildOptions());
        Assert.True(r.Success, r.Error);
        Assert.Contains("<title>Line one Line two</title>", r.Html);
        Assert.True(_svc.TryExtractPayload(r.Html!, null, out var content, out _));
        Assert.Equal("Line one Line two", content!.Title);
    }

    [Fact]
    public void Json_UsesDefaultEncoder_NonAsciiEscaped()
    {
        var data = DataBlock(BuildPlain(Content(title: "Caf" + (char)0x00E9 + " & 'x'")));
        Assert.True(data.All(c => c < 128));
        Assert.Contains("\\u00E9", data, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\\u0026", data, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\\u0027", data, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ SVG

    [Fact]
    public void Svg_IsReSanitized()
    {
        var dirty = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\" onload=\"alert(1)\"><script>alert(2)</script><rect width=\"5\" height=\"5\" onclick=\"alert(3)\"/></svg>";
        var html = BuildPlain(Content(svg: dirty));
        Assert.True(_svc.TryExtractPayload(html, null, out var content, out _));
        Assert.DoesNotContain("<script", content!.Svg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onload", content.Svg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", content.Svg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("alert(", html);
        Assert.Contains("<rect", content.Svg);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<html><body>not svg</body></html>")]
    public void Svg_MissingOrNotSvg_Fails(string svg)
    {
        var r = _svc.Build(Content(svg: svg), new SnapshotBuildOptions());
        Assert.False(r.Success);
        Assert.Null(r.Html);
        Assert.False(string.IsNullOrEmpty(r.Error));
    }

    [Fact]
    public void Svg_Over8Mb_Fails()
    {
        var big = "<svg xmlns=\"http://www.w3.org/2000/svg\"><text>" + new string('a', CommentableHtmlSnapshotService.MaxSvgBytes) + "</text></svg>";
        var r = _svc.Build(Content(svg: big), new SnapshotBuildOptions());
        Assert.False(r.Success);
        Assert.Contains("8 MB", r.Error);
    }

    // ------------------------------------------------------------------ sealed mode

    [Fact]
    public void Sealed_HasNoPlaintextContent()
    {
        var html = BuildSealed(Content(title: "Top secret architecture", source: "flowchart LR\n  Vault --> Keys", note: "Reviewer only",
            comments: new[] { Comment(1, "The vault password is hunter2", "Mallory") }));
        foreach (var leak in new[] { "Top secret", "Vault", "Reviewer only", "hunter2", "Mallory", "<rect", "flowchart", "id=\"mdd-snapshot-data\"" })
        {
            Assert.DoesNotContain(leak, html);
        }
        Assert.Contains("<title>Protected review snapshot</title>", html);
        Assert.Contains("<script type=\"application/json\" id=\"mdd-snapshot-sealed\">{\"v\":1,\"alg\":\"AES-GCM\"", html);
        Assert.Contains("\"iter\":100000", html);
        Assert.Contains(CommentableHtmlSnapshotService.ContentSecurityPolicy, html);
    }

    [Fact]
    public void Sealed_RoundTripsWithPassphrase_AndRejectsOthers()
    {
        var html = BuildSealed(Content());
        Assert.True(_svc.TryExtractPayload(html, Pass, out var content, out var error), error);
        Assert.Equal("Architecture review", content!.Title);
        Assert.Equal(2, content.Comments.Count);

        Assert.False(_svc.TryExtractPayload(html, "wrong passphrase!", out var none, out error));
        Assert.Null(none);
        Assert.Equal(SnapshotCrypto.WrongPassphraseMessage, error);

        Assert.False(_svc.TryExtractPayload(html, null, out _, out error));
        Assert.Equal("This snapshot is protected with a passphrase.", error);
    }

    [Fact]
    public void ViewerScriptAndHead_AreIdenticalAcrossPlainAndSealed()
    {
        var plain = BuildPlain(Content());
        var sealedHtml = BuildSealed(Content());
        Assert.Equal(ViewerScriptText(plain), ViewerScriptText(sealedHtml));
        Assert.NotEqual(BuildSealed(Content()), sealedHtml); // fresh salt/IV each build
        Assert.Equal(BuildPlain(Content()), plain);          // plain output is deterministic
    }

    [Theory]
    [InlineData("short")]
    [InlineData("1234567")]
    [InlineData("")]
    public void Passphrase_UnderEightCharacters_Fails(string passphrase)
    {
        var r = _svc.Build(Content(), new SnapshotBuildOptions(passphrase, Iter));
        Assert.False(r.Success);
        Assert.Contains("8", r.Error);
    }

    [Theory]
    [InlineData(99_999)]
    [InlineData(2_000_001)]
    [InlineData(0)]
    public void Iterations_OutsideRange_FailWithoutThrowing(int iterations)
    {
        var r = _svc.Build(Content(), new SnapshotBuildOptions(Pass, iterations));
        Assert.False(r.Success);
        Assert.Contains("Iterations", r.Error);
    }

    // ------------------------------------------------------------------ round trip and validation

    [Fact]
    public void Plain_RoundTripsAllFields()
    {
        var comments = new[]
        {
            Comment(1, "First"),
            new SnapshotComment("resolved-1", 2, 0.9, 0.1, "Lee", "Done", Created, Created.AddHours(1), true, Created.AddHours(1)),
        };
        var html = BuildPlain(Content(comments: comments, theme: "light"));
        Assert.True(_svc.TryExtractPayload(html, "ignored for plain", out var c, out var error), error);
        Assert.Equal("Architecture review", c!.Title);
        Assert.Equal("flowchart LR\n  A --> B", c.Source);
        Assert.Equal("flowchart", c.DiagramType);
        Assert.Equal("light", c.ThemeMode);
        Assert.Equal("Please check the edges", c.ReviewerNote);
        Assert.Equal("1.8.0", c.AppVersion);
        Assert.Equal(Created, c.CreatedUtc);
        Assert.Equal("0123456789abcdef", c.SnapshotId);
        Assert.Equal(comments, c.Comments);
    }

    [Fact]
    public void NullSource_AndNote_AreOmittedAsNull()
    {
        var html = BuildPlain(Content(source: null, note: "   "));
        Assert.Contains("\"source\":null", DataBlock(html));
        Assert.Contains("\"note\":null", DataBlock(html));
        Assert.True(_svc.TryExtractPayload(html, null, out var c, out _));
        Assert.Null(c!.Source);
        Assert.Null(c.ReviewerNote);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("x", true)]
    public void Title_MustBePresent(string title, bool ok)
    {
        Assert.Equal(ok, _svc.Build(Content(title: title), new SnapshotBuildOptions()).Success);
    }

    [Fact]
    public void Title_LengthCap200()
    {
        Assert.True(_svc.Build(Content(title: new string('t', 200)), new SnapshotBuildOptions()).Success);
        var r = _svc.Build(Content(title: new string('t', 201)), new SnapshotBuildOptions());
        Assert.False(r.Success);
        Assert.Contains("200", r.Error);
    }

    [Fact]
    public void Note_LengthCap2000()
    {
        Assert.True(_svc.Build(Content(note: new string('n', 2_000)), new SnapshotBuildOptions()).Success);
        Assert.False(_svc.Build(Content(note: new string('n', 2_001)), new SnapshotBuildOptions()).Success);
    }

    [Fact]
    public void Source_SizeCap1Mb()
    {
        Assert.True(_svc.Build(Content(source: new string('s', CommentableHtmlSnapshotService.MaxSourceBytes)), new SnapshotBuildOptions()).Success);
        var r = _svc.Build(Content(source: new string('s', CommentableHtmlSnapshotService.MaxSourceBytes + 1)), new SnapshotBuildOptions());
        Assert.False(r.Success);
        Assert.Contains("1 MB", r.Error);
    }

    [Fact]
    public void Comments_CountCap2000()
    {
        var many = Enumerable.Range(1, 2_000).Select(i => Comment(i, "c")).ToArray();
        Assert.True(_svc.Build(Content(comments: many), new SnapshotBuildOptions()).Success);
        var tooMany = Enumerable.Range(1, 2_001).Select(i => Comment(i, "c")).ToArray();
        var r = _svc.Build(Content(comments: tooMany), new SnapshotBuildOptions());
        Assert.False(r.Success);
        Assert.Contains("2,000", r.Error);
    }

    [Theory]
    [InlineData("short", "text", "Dana")]
    [InlineData("has space!", "text", "Dana")]
    [InlineData("valid-id-1", "", "Dana")]
    [InlineData("valid-id-1", "   ", "Dana")]
    [InlineData("valid-id-1", "LONG_TEXT", "Dana")]
    [InlineData("valid-id-1", "text", "LONG_AUTHOR")]
    public void Comments_InvalidEntries_FailTheBuild(string id, string text, string author)
    {
        if (text == "LONG_TEXT") text = new string('x', 4_001);
        if (author == "LONG_AUTHOR") author = new string('a', 81);
        var bad = new SnapshotComment(id, 1, 0.5, 0.5, author, text, Created, Created, false, null);
        var r = _svc.Build(Content(comments: new[] { bad }), new SnapshotBuildOptions());
        Assert.False(r.Success);
        Assert.StartsWith("Comment 1 ", r.Error);
    }

    [Fact]
    public void Comments_CoordinatesAreClamped_AndNaNRejected()
    {
        var html = BuildPlain(Content(comments: new[] { Comment(1, x: -0.5, y: 7), Comment(2, x: 1.0000001, y: 0) }));
        Assert.True(_svc.TryExtractPayload(html, null, out var c, out _));
        Assert.Equal((0d, 1d), (c!.Comments[0].X, c.Comments[0].Y));
        Assert.Equal(1d, c.Comments[1].X);
        Assert.False(_svc.Build(Content(comments: new[] { Comment(1, x: double.NaN) }), new SnapshotBuildOptions()).Success);
    }

    [Theory]
    [InlineData("DARK", "dark")]
    [InlineData("light", "light")]
    [InlineData("system", "system")]
    [InlineData("neon\"><script>", "system")]
    public void Theme_IsWhitelisted(string theme, string expected)
    {
        var html = BuildPlain(Content(theme: theme));
        Assert.Contains("<html lang=\"en\" data-theme=\"" + expected + "\">", html);
        Assert.Contains("\"theme\":\"" + expected + "\"", DataBlock(html));
    }

    [Theory]
    [InlineData("0123456789ABCDEF", true)]
    [InlineData("0123456789abcde", false)]
    [InlineData("0123456789abcdeg", false)]
    [InlineData("", false)]
    public void SnapshotId_Must_Be16Hex(string id, bool ok)
    {
        Assert.Equal(ok, _svc.Build(Content(snapshotId: id), new SnapshotBuildOptions()).Success);
    }

    [Fact]
    public void NullInputs_NeverThrow()
    {
        var r = _svc.Build(null!, null!);
        Assert.False(r.Success);
        Assert.Equal(0, r.Bytes);
        var withNulls = new SnapshotContent("T", Svg, null, null, null!, null, null!, null!, Created, "0123456789abcdef");
        Assert.True(_svc.Build(withNulls, new SnapshotBuildOptions()).Success);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html><body>hello</body></html>")]
    [InlineData("<script type=\"application/json\" id=\"mdd-snapshot-data\">{not json</script>")]
    [InlineData("<script type=\"application/json\" id=\"mdd-snapshot-data\">{\"schema\":2}</script>")]
    [InlineData("<script type=\"application/json\" id=\"mdd-snapshot-sealed\">{\"v\":1}</script>")]
    public void TryExtractPayload_ForeignOrBrokenHtml_FailsWithoutThrowing(string html)
    {
        Assert.False(_svc.TryExtractPayload(html, Pass, out var content, out var error));
        Assert.Null(content);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void NewSnapshotId_Is16LowercaseHex_AndUnique()
    {
        var a = CommentableHtmlSnapshotService.NewSnapshotId();
        Assert.Matches("^[0-9a-f]{16}$", a);
        Assert.NotEqual(a, CommentableHtmlSnapshotService.NewSnapshotId());
    }

    [Theory]
    [InlineData("/ws/docs/architecture.md", "architecture-review.html")]
    [InlineData("C:\\ws\\docs\\flow.mmd", "flow-review.html")]
    [InlineData(null, "diagram-review.html")]
    [InlineData("", "diagram-review.html")]
    public void SuggestFileName_UsesFileStem(string? path, string expected)
    {
        Assert.Equal(expected, CommentableHtmlSnapshotService.SuggestFileName(path));
    }

    [Fact]
    public void BuildAndParse_CommentsJson_FeedBackIntoBuild()
    {
        var json = CommentableHtmlSnapshotService.BuildCommentsJson("0123456789abcdef", "Architecture review", new[] { Comment(1), Comment(2) });
        Assert.True(_svc.TryParseCommentsJson(json, out var seeded, out var error), error);
        var html = BuildPlain(Content(comments: seeded));
        Assert.True(_svc.TryExtractPayload(html, null, out var c, out _));
        Assert.Equal(seeded, c!.Comments);
        using var doc = JsonDocument.Parse(DataBlock(html));
        Assert.Equal(1, doc.RootElement.GetProperty("schema").GetInt32());
        Assert.Equal("2026-12-31T10:30:00.000Z", doc.RootElement.GetProperty("createdUtc").GetString());
    }
}
