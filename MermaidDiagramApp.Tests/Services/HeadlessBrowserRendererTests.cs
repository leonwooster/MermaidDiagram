using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Fake <see cref="IProcessRunner"/>: never starts a process; records requests and answers with a callback.</summary>
internal sealed class FakeProcessRunner : IProcessRunner
{
    public List<ProcessRunRequest> Requests { get; } = new();
    public Func<ProcessRunRequest, ProcessRunResult> Respond { get; set; } = _ => new ProcessRunResult(0, string.Empty, string.Empty, false, false);
    public List<bool> PageExistedDuringRun { get; } = new();

    public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Requests.Add(request);
        var page = request.Arguments.Last();
        if (page.StartsWith("file:", StringComparison.Ordinal)) PageExistedDuringRun.Add(File.Exists(new Uri(page).LocalPath));
        return Task.FromResult(Respond(request));
    }

    /// <summary>A dumped DOM whose #out block carries the given results JSON.</summary>
    public static string Dom(string resultsJson) =>
        "<html><head><title>done</title></head><body><div id=\"stage\"></div><script type=\"application/json\" id=\"out\">{\"results\":" + resultsJson + "}</script></body></html>";

    public static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
}

/// <summary>v2.1 CLI headless rendering (spec §6.2): argument lists, DOM parsing, caps, timeouts, locator. No browser is launched.</summary>
public class HeadlessBrowserRendererTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "mdd-hbr-" + Guid.NewGuid().ToString("N"));
    private readonly string _script;

    public HeadlessBrowserRendererTests()
    {
        Directory.CreateDirectory(_temp);
        _script = Path.Combine(_temp, "mermaid.min.js");
        File.WriteAllText(_script, "/* fake mermaid */");
    }

    public void Dispose()
    {
        try { Directory.Delete(_temp, true); } catch (IOException) { }
    }

    private HeadlessBrowserRenderer Renderer(FakeProcessRunner runner, TimeSpan? timeout = null) =>
        new("/opt/chrome/chrome", _script, runner, Path.Combine(_temp, "work"), timeout);

    [Fact]
    public void DumpDomArguments_AreExact()
    {
        var args = HeadlessBrowserRenderer.BuildArguments("/tmp/x/profile", "file:///tmp/x/render.html");
        Assert.Equal(new[]
        {
            "--headless=new", "--disable-gpu", "--no-first-run", "--no-default-browser-check", "--disable-extensions",
            "--user-data-dir=/tmp/x/profile", "--host-resolver-rules=MAP * ~NOTFOUND", "--virtual-time-budget=15000",
            "--dump-dom", "file:///tmp/x/render.html"
        }, args);
    }

    [Fact]
    public void ScreenshotArguments_BlockDnsAndSetTheSize()
    {
        var args = HeadlessBrowserRenderer.BuildScreenshotArguments("/p", "/p/shot.png", 640, 480, "file:///p/png.html");
        Assert.Contains("--host-resolver-rules=MAP * ~NOTFOUND", args);
        Assert.Contains("--window-size=640,480", args);
        Assert.Contains("--screenshot=/p/shot.png", args);
        Assert.Contains("--hide-scrollbars", args);
        Assert.Contains("--headless=new", args);
        Assert.Equal("file:///p/png.html", args.Last());
    }

    [Fact]
    public void RenderPage_HasStrictCsp_AndInertJob()
    {
        var page = HeadlessBrowserRenderer.BuildRenderPage(HeadlessBrowserRenderer.BuildJobJson(new[] { "graph TD\n A-->B </script>" }, "dark", false));
        Assert.Contains("default-src 'none'; script-src 'self' 'unsafe-inline'; style-src 'unsafe-inline'; img-src data:", page);
        Assert.Contains("<script type=\"application/json\" id=\"job\">", page);
        Assert.Contains("<script src=\"mermaid.min.js\"></script>", page);
        Assert.DoesNotContain("B </script>", page);
        Assert.Equal(3, page.Split("</script>").Length - 1); // mermaid.min.js, the inert job and the render script only
        Assert.DoesNotContain("http://", page);
        Assert.DoesNotContain("https://", page);
    }

    [Fact]
    public void JobJson_CarriesModeThemeAndDiagrams()
    {
        var json = HeadlessBrowserRenderer.BuildJobJson(new[] { "a", "b" }, "", true);
        Assert.Equal("{\"mode\":\"parse\",\"theme\":\"default\",\"diagrams\":[\"a\",\"b\"]}", json);
    }

    [Fact]
    public void ParseDumpedDom_DecodesSvgsAndErrors()
    {
        var dom = FakeProcessRunner.Dom($"[{{\"index\":1,\"error\":\"Parse error on line 2\"}},{{\"index\":0,\"svg\":\"{FakeProcessRunner.B64("<svg>é</svg>")}\"}}]");
        var results = HeadlessBrowserRenderer.ParseDumpedDom(dom, out var error);
        Assert.Null(error);
        Assert.NotNull(results);
        Assert.Equal(2, results!.Count);
        Assert.Equal("<svg>é</svg>", results[0].Svg);
        Assert.True(results[0].Success);
        Assert.Equal("Parse error on line 2", results[1].Error);
        Assert.False(results[1].Success);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html><body>still rendering</body></html>")]
    [InlineData("<html><script id=\"out\">{\"results\":[</script></html>")]
    [InlineData("<html><script id=\"out\">{\"nothing\":1}</script></html>")]
    [InlineData("<html><script type=\"application/json\" id=\"out\">{\"results\":[{\"index\":-1,\"error\":\"mermaid.min.js did not load\"}]}</script></html>")]
    public void ParseDumpedDom_RejectsUnfinishedOrMalformedPages(string dom)
    {
        Assert.Null(HeadlessBrowserRenderer.ParseDumpedDom(dom, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void ParseDumpedDom_EnforcesTheSizeCap()
    {
        var dom = FakeProcessRunner.Dom("[]") + new string(' ', 100);
        Assert.Null(HeadlessBrowserRenderer.ParseDumpedDom(dom, out var error, maxChars: 50));
        Assert.Contains("64 MB", error);
        Assert.Equal(64L * 1024 * 1024, HeadlessBrowserRenderer.MaxDumpChars);
    }

    [Fact]
    public async Task RunBatch_LaunchesOnceWithTheExactArguments_AndCleansUp()
    {
        var runner = new FakeProcessRunner
        {
            Respond = _ => new ProcessRunResult(0, FakeProcessRunner.Dom($"[{{\"index\":0,\"svg\":\"{FakeProcessRunner.B64("<svg/>")}\"}},{{\"index\":1,\"svg\":\"{FakeProcessRunner.B64("<svg id=\"b\"/>")}\"}}]"), "", false, false)
        };
        var results = await Renderer(runner).RunBatchAsync(new[] { "graph TD\nA-->B", "graph TD\nC-->D" }, "default", false, CancellationToken.None);

        Assert.Equal(2, results.Count);
        var request = Assert.Single(runner.Requests);
        Assert.Equal("/opt/chrome/chrome", request.FileName);
        Assert.Equal(HeadlessBrowserRenderer.DefaultTimeout, request.Timeout);
        Assert.Equal(HeadlessBrowserRenderer.MaxDumpChars, request.MaxOutputChars);
        Assert.Contains("--host-resolver-rules=MAP * ~NOTFOUND", request.Arguments);
        Assert.Contains("--dump-dom", request.Arguments);
        Assert.StartsWith("file:", request.Arguments.Last());
        Assert.True(Assert.Single(runner.PageExistedDuringRun));
        Assert.Empty(Directory.Exists(Path.Combine(_temp, "work")) ? Directory.GetDirectories(Path.Combine(_temp, "work")) : Array.Empty<string>());
    }

    [Fact]
    public async Task RunBatch_Timeout_Throws_AndCleansUp()
    {
        var runner = new FakeProcessRunner { Respond = _ => new ProcessRunResult(-1, "", "", true, false) };
        var ex = await Assert.ThrowsAsync<HeadlessRenderException>(() => Renderer(runner, TimeSpan.FromSeconds(5)).RunBatchAsync(new[] { "graph TD" }, "default", false, CancellationToken.None));
        Assert.Contains("timed out", ex.Message);
        Assert.Equal(TimeSpan.FromSeconds(5), runner.Requests[0].Timeout);
        Assert.Empty(Directory.GetDirectories(Path.Combine(_temp, "work")));
    }

    [Fact]
    public async Task AfterATimeout_LaterRenders_FailFast_WithoutLaunchingAgain()
    {
        var runner = new FakeProcessRunner { Respond = _ => new ProcessRunResult(-1, "", "", true, false) };
        var renderer = Renderer(runner, TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<HeadlessRenderException>(() => renderer.PrerenderAsync(new[] { "graph TD", "graph LR" }, "default", CancellationToken.None));
        var svg = await Assert.ThrowsAsync<HeadlessRenderException>(() => renderer.RenderSvgAsync("graph TD", "default", CancellationToken.None));
        var png = await Assert.ThrowsAsync<HeadlessRenderException>(() => renderer.RasterizePngAsync("<svg width=\"10\" height=\"10\"></svg>", 1, CancellationToken.None));
        Assert.Contains("timed out", svg.Message);
        Assert.Contains("timed out", png.Message);
        Assert.Single(runner.Requests);
        Assert.Empty(Directory.GetDirectories(Path.Combine(_temp, "work")));
    }

    [Fact]
    public async Task RunBatch_TruncatedOutput_Throws()
    {
        var runner = new FakeProcessRunner { Respond = _ => new ProcessRunResult(0, "<html>", "", false, true) };
        await Assert.ThrowsAsync<HeadlessRenderException>(() => Renderer(runner).RunBatchAsync(new[] { "graph TD" }, "default", false, CancellationToken.None));
    }

    [Fact]
    public async Task RunBatch_Cancelled_Propagates()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Renderer(new FakeProcessRunner()).RunBatchAsync(new[] { "graph TD" }, "default", false, cts.Token));
    }

    [Fact]
    public async Task RunBatch_EmptyInput_DoesNotLaunch()
    {
        var runner = new FakeProcessRunner();
        Assert.Empty(await Renderer(runner).RunBatchAsync(Array.Empty<string>(), "default", false, CancellationToken.None));
        Assert.Empty(runner.Requests);
    }

    [Fact]
    public async Task Prerender_FillsTheCache_SoRenderSvgDoesNotLaunchAgain()
    {
        var runner = new FakeProcessRunner
        {
            Respond = _ => new ProcessRunResult(0, FakeProcessRunner.Dom($"[{{\"index\":0,\"svg\":\"{FakeProcessRunner.B64("<svg id=\"x\"/>")}\"}}]"), "", false, false)
        };
        var renderer = Renderer(runner);
        await renderer.PrerenderAsync(new[] { "graph TD\nA-->B", "graph TD\nA-->B" }, "default", CancellationToken.None);
        Assert.Equal("<svg id=\"x\"/>", await renderer.RenderSvgAsync("graph TD\nA-->B", "default", CancellationToken.None));
        Assert.Single(runner.Requests);
    }

    [Fact]
    public async Task RenderSvg_Error_Throws()
    {
        var runner = new FakeProcessRunner { Respond = _ => new ProcessRunResult(0, FakeProcessRunner.Dom("[{\"index\":0,\"error\":\"Syntax error\"}]"), "", false, false) };
        var ex = await Assert.ThrowsAsync<HeadlessRenderException>(() => Renderer(runner).RenderSvgAsync("graph TD\nA--", "default", CancellationToken.None));
        Assert.Equal("Syntax error", ex.Message);
    }

    [Fact]
    public async Task RasterizePng_UsesScreenshotOfTheScaledSize()
    {
        var png = new byte[] { 0x89, 0x50, 0x4e, 0x47 };
        var runner = new FakeProcessRunner
        {
            Respond = r =>
            {
                var shot = r.Arguments.First(a => a.StartsWith("--screenshot=", StringComparison.Ordinal)).Substring("--screenshot=".Length);
                File.WriteAllBytes(shot, png);
                return new ProcessRunResult(0, "", "", false, false);
            }
        };
        var bytes = await Renderer(runner).RasterizePngAsync("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 100 50\"></svg>", 2, CancellationToken.None);
        Assert.Equal(png, bytes);
        Assert.Contains("--window-size=200,100", runner.Requests[0].Arguments);
    }

    [Fact]
    public async Task RasterizePng_NoScreenshot_Throws()
    {
        await Assert.ThrowsAsync<HeadlessRenderException>(() => Renderer(new FakeProcessRunner()).RasterizePngAsync("<svg viewBox=\"0 0 10 10\"/>", 1, CancellationToken.None));
    }

    [Theory]
    [InlineData("<svg viewBox=\"0 0 320 240\">", 320, 240)]
    [InlineData("<svg viewBox=\"-10 -5 50.5 20\">", 50.5, 20)]
    [InlineData("<svg>", 800, 600)]
    public void ReadSvgSize(string svg, double w, double h) => Assert.Equal((w, h), HeadlessBrowserRenderer.ReadSvgSize(svg));

    // ---- locator (fake env / fake file system) ----

    private static Func<string, string?> Env(Dictionary<string, string> values) => k => values.TryGetValue(k, out var v) ? v : null;

    [Fact]
    public void Locator_ExplicitBrowserWins_AndMustExist()
    {
        var env = Env(new() { ["MERMAID_CLI_BROWSER"] = "/env/chrome" });
        Assert.Equal("/my/chrome", HeadlessBrowserLocator.Locate("/my/chrome", CliRendererKind.Auto, CliPlatform.Linux, env, p => true));
        Assert.Null(HeadlessBrowserLocator.Locate("/my/chrome", CliRendererKind.Auto, CliPlatform.Linux, env, p => p == "/env/chrome"));
    }

    [Fact]
    public void Locator_EnvironmentVariable_BeforeWellKnownPaths()
    {
        var env = Env(new() { ["MERMAID_CLI_BROWSER"] = "/env/chrome", ["PATH"] = "/usr/bin" });
        Assert.Equal("/env/chrome", HeadlessBrowserLocator.Locate(null, CliRendererKind.Auto, CliPlatform.Linux, env, p => p is "/env/chrome" or "/usr/bin/google-chrome"));
    }

    [Fact]
    public void Locator_Linux_SearchesPathInOrder()
    {
        var env = Env(new() { ["PATH"] = "/usr/local/bin:/usr/bin" });
        var found = HeadlessBrowserLocator.Locate(null, CliRendererKind.Auto, CliPlatform.Linux, env,
            p => p == Path.Combine("/usr/bin", "chromium") || p == Path.Combine("/usr/bin", "microsoft-edge"));
        Assert.Equal(Path.Combine("/usr/bin", "chromium"), found);
        Assert.Equal(new[] { "google-chrome", "google-chrome-stable", "chromium", "chromium-browser", "microsoft-edge" },
            HeadlessBrowserLocator.Candidates(CliPlatform.Linux, CliRendererKind.Auto, env));
    }

    [Fact]
    public void Locator_EdgeOnly_SkipsChrome()
    {
        var env = Env(new() { ["PATH"] = "/usr/bin" });
        Assert.Null(HeadlessBrowserLocator.Locate(null, CliRendererKind.Edge, CliPlatform.Linux, env, p => p.EndsWith("google-chrome", StringComparison.Ordinal)));
        Assert.Equal(new[] { "microsoft-edge" }, HeadlessBrowserLocator.Candidates(CliPlatform.Linux, CliRendererKind.Edge, env));
    }

    [Fact]
    public void Locator_Windows_UsesProgramFilesChromeThenEdge()
    {
        var env = Env(new() { ["ProgramFiles"] = @"C:\Program Files", ["ProgramFiles(x86)"] = @"C:\Program Files (x86)" });
        var candidates = HeadlessBrowserLocator.Candidates(CliPlatform.Windows, CliRendererKind.Auto, env);
        Assert.EndsWith("chrome.exe", candidates[0]);
        Assert.Contains(candidates, c => c.EndsWith("msedge.exe", StringComparison.Ordinal) && c.Contains("(x86)", StringComparison.Ordinal));
        Assert.True(candidates.ToList().FindIndex(c => c.EndsWith("chrome.exe", StringComparison.Ordinal)) < candidates.ToList().FindIndex(c => c.EndsWith("msedge.exe", StringComparison.Ordinal)));
    }

    [Fact]
    public void Locator_MacOS_UsesApplications()
    {
        Assert.All(HeadlessBrowserLocator.Candidates(CliPlatform.MacOS, CliRendererKind.Auto, Env(new())), c => Assert.StartsWith("/Applications/", c));
    }

    [Fact]
    public void Locator_RendererNone_FindsNothing()
    {
        Assert.Null(HeadlessBrowserLocator.Locate("/my/chrome", CliRendererKind.None, CliPlatform.Linux, Env(new()), _ => true));
        Assert.Empty(HeadlessBrowserLocator.Candidates(CliPlatform.Linux, CliRendererKind.None, Env(new())));
    }

    [Fact]
    public void Locator_NothingInstalled_ReturnsNull() =>
        Assert.Null(HeadlessBrowserLocator.Locate(null, CliRendererKind.Auto, CliPlatform.Linux, Env(new() { ["PATH"] = "/usr/bin" }), _ => false));

    [Theory]
    [InlineData("auto", CliRendererKind.Auto)]
    [InlineData("chrome", CliRendererKind.Chrome)]
    [InlineData("Chromium", CliRendererKind.Chrome)]
    [InlineData("edge", CliRendererKind.Edge)]
    [InlineData("none", CliRendererKind.None)]
    public void TryParseRenderer(string value, CliRendererKind expected)
    {
        Assert.True(HeadlessBrowserLocator.TryParseRenderer(value, out var kind));
        Assert.Equal(expected, kind);
    }

    /// <summary>Optional real-browser check: runs only when MDD_TEST_BROWSER points at Chrome/Edge (Linux QA sets it).</summary>
    [Fact]
    public async Task Integration_RendersWithARealBrowser_WhenConfigured()
    {
        var browser = Environment.GetEnvironmentVariable("MDD_TEST_BROWSER");
        var mermaid = Environment.GetEnvironmentVariable("MDD_TEST_MERMAID_JS");
        if (string.IsNullOrEmpty(browser) || string.IsNullOrEmpty(mermaid) || !File.Exists(browser) || !File.Exists(mermaid)) return;
        var renderer = new HeadlessBrowserRenderer(browser, mermaid, new SystemProcessRunner(), _temp);
        var svg = await renderer.RenderSvgAsync("flowchart LR\n  A --> B", "default", CancellationToken.None);
        Assert.Contains("<svg", svg);
    }
}
