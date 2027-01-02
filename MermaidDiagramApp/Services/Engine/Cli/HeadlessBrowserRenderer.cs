using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>One process launch: ArgumentList only (never a shell), a timeout and an output cap.</summary>
    public sealed record ProcessRunRequest(string FileName, IReadOnlyList<string> Arguments, string? WorkingDirectory, TimeSpan Timeout, long MaxOutputChars);

    public sealed record ProcessRunResult(int ExitCode, string StdOut, string StdErr, bool TimedOut, bool OutputTruncated);

    /// <summary>Seam for launching the headless browser (tests use a fake; no browser starts in unit tests).</summary>
    public interface IProcessRunner
    {
        /// <summary>Runs to completion. Cancellation kills the process tree and throws <see cref="OperationCanceledException"/>.</summary>
        Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken ct);
    }

    /// <summary>
    /// The real runner: <c>UseShellExecute=false</c>, <see cref="ProcessStartInfo.ArgumentList"/>, no window,
    /// stdout/stderr captured up to the cap, process-tree kill on timeout or cancellation.
    /// </summary>
    public sealed class SystemProcessRunner : IProcessRunner
    {
        public async Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken ct)
        {
            var psi = new ProcessStartInfo(request.FileName)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = false,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            if (!string.IsNullOrEmpty(request.WorkingDirectory)) psi.WorkingDirectory = request.WorkingDirectory;
            foreach (var argument in request.Arguments) psi.ArgumentList.Add(argument);

            using var process = new Process { StartInfo = psi };
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var truncated = false;
            var gate = new object();
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                lock (gate)
                {
                    if (stdout.Length + e.Data.Length + 1 > request.MaxOutputChars) { truncated = true; return; }
                    stdout.Append(e.Data).Append('\n');
                }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                lock (gate)
                {
                    if (stderr.Length < 64 * 1024) stderr.Append(e.Data).Append('\n');
                }
            };

            if (!process.Start()) return new ProcessRunResult(-1, string.Empty, "The process could not be started.", false, false);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeout = new CancellationTokenSource(request.Timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
                process.WaitForExit(); // flush async readers
            }
            catch (OperationCanceledException)
            {
                Kill(process);
                if (ct.IsCancellationRequested) throw;
                lock (gate) return new ProcessRunResult(-1, stdout.ToString(), stderr.ToString(), true, truncated);
            }

            lock (gate) return new ProcessRunResult(process.ExitCode, stdout.ToString(), stderr.ToString(), false, truncated);
        }

        private static void Kill(Process process)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                Debug.WriteLine("Could not kill the headless browser: " + ex.Message);
            }
        }
    }

    /// <summary>One diagram rendered (or parsed) by the headless page.</summary>
    public sealed record HeadlessRenderOutput(int Index, string? Svg, string? Error)
    {
        public bool Success => Error == null;
    }

    /// <summary>
    /// Offline headless rendering for the CLI (spec §6.2, C30): a temp folder with <c>render.html</c>, a copy of
    /// <c>mermaid.min.js</c> and the job, opened with <c>--headless=new --dump-dom</c>. DNS is mapped to nothing
    /// (<c>--host-resolver-rules</c>), the page CSP blocks fetches, and the page is file://, so the browser never
    /// reaches the network. PNGs come from a second run per diagram with <c>--screenshot</c>.
    /// </summary>
    public sealed class HeadlessBrowserRenderer : IWorkspaceDiagramRenderer
    {
        public const string HostResolverRules = "--host-resolver-rules=MAP * ~NOTFOUND";
        public const long MaxDumpChars = 64L * 1024 * 1024;
        public const string PageCsp = "default-src 'none'; script-src 'self' 'unsafe-inline'; style-src 'unsafe-inline'; img-src data:";
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

        private readonly string _browserPath;
        private readonly string _mermaidScriptPath;
        private readonly IProcessRunner _runner;
        private readonly string _tempRoot;
        private readonly TimeSpan _timeout;
        private readonly Dictionary<string, string> _svgCache = new(StringComparer.Ordinal);
        // Set after the first timeout: a browser that hung once hangs again, so later items fail at once instead of
        // each waiting the full timeout (keeps a batch near one timeout, spec §6.2).
        private string? _unresponsiveMessage;

        public HeadlessBrowserRenderer(string browserPath, string mermaidScriptPath, IProcessRunner runner, string? tempRoot = null, TimeSpan? timeout = null)
        {
            _browserPath = browserPath ?? throw new ArgumentNullException(nameof(browserPath));
            _mermaidScriptPath = mermaidScriptPath ?? throw new ArgumentNullException(nameof(mermaidScriptPath));
            _runner = runner ?? throw new ArgumentNullException(nameof(runner));
            _tempRoot = string.IsNullOrWhiteSpace(tempRoot) ? CliEnvironment.DefaultTempDirectory() : tempRoot;
            _timeout = timeout is { } t && t > TimeSpan.Zero ? t : DefaultTimeout;
        }

        public string BrowserPath => _browserPath;

        /// <summary>The exact argument list of a dump-dom run (pinned by tests).</summary>
        public static IReadOnlyList<string> BuildArguments(string userDataDir, string pageUri) => new[]
        {
            "--headless=new",
            "--disable-gpu",
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-extensions",
            "--user-data-dir=" + userDataDir,
            HostResolverRules,
            "--virtual-time-budget=15000",
            "--dump-dom",
            pageUri
        };

        /// <summary>The argument list of a screenshot run.</summary>
        public static IReadOnlyList<string> BuildScreenshotArguments(string userDataDir, string screenshotPath, int width, int height, string pageUri) => new[]
        {
            "--headless=new",
            "--disable-gpu",
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-extensions",
            "--user-data-dir=" + userDataDir,
            HostResolverRules,
            "--virtual-time-budget=15000",
            "--hide-scrollbars",
            "--force-device-scale-factor=1",
            "--window-size=" + width + "," + height,
            "--screenshot=" + screenshotPath,
            pageUri
        };

        /// <summary>file:// URI of a local path.</summary>
        public static string ToFileUri(string path) => new Uri(Path.GetFullPath(path)).AbsoluteUri;

        /// <summary>The render page. The job is an inert JSON block; the result is written into <c>#out</c>.</summary>
        public static string BuildRenderPage(string jobJson)
        {
            var safeJob = jobJson.Replace("<", "\\u003c", StringComparison.Ordinal);
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html>\n<html lang=\"en\"><head><meta charset=\"utf-8\">\n");
            sb.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"").Append(PageCsp).Append("\">\n");
            sb.Append("<title>render</title>\n<script src=\"mermaid.min.js\"></script>\n</head><body>\n");
            sb.Append("<script type=\"application/json\" id=\"job\">").Append(safeJob).Append("</script>\n");
            sb.Append("<div id=\"stage\"></div>\n<script>\n");
            sb.Append(RenderScript);
            sb.Append("\n</script>\n</body></html>\n");
            return sb.ToString();
        }

        private const string RenderScript = @"(async function () {
  var results = [];
  function finish() {
    var out = document.createElement('script');
    out.type = 'application/json';
    out.id = 'out';
    out.textContent = JSON.stringify({ results: results }).replace(/</g, '\\u003c');
    document.body.appendChild(out);
    document.title = 'done';
  }
  try {
    var job = JSON.parse(document.getElementById('job').textContent);
    var api = window.mermaid;
    if (!api) { results.push({ index: -1, error: 'mermaid.min.js did not load' }); finish(); return; }
    api.initialize({ startOnLoad: false, securityLevel: 'strict', theme: job.theme || 'default' });
    for (var i = 0; i < job.diagrams.length; i++) {
      try {
        if (job.mode === 'parse') {
          await api.parse(job.diagrams[i]);
          results.push({ index: i });
        } else {
          var r = await api.render('mdd-cli-' + i, job.diagrams[i], document.getElementById('stage'));
          results.push({ index: i, svg: btoa(unescape(encodeURIComponent(r.svg))) });
        }
      } catch (e) {
        results.push({ index: i, error: String((e && e.message) || e).slice(0, 2000) });
      }
    }
  } catch (e) {
    results.push({ index: -1, error: String((e && e.message) || e).slice(0, 2000) });
  }
  finish();
})();";

        /// <summary>
        /// Extracts the <c>#out</c> block from a dumped DOM. Returns null (with <paramref name="error"/>) when the
        /// page never finished, the block is malformed or the dump is larger than <see cref="MaxDumpChars"/>.
        /// </summary>
        public static IReadOnlyList<HeadlessRenderOutput>? ParseDumpedDom(string? dom, out string? error, long maxChars = MaxDumpChars)
        {
            error = null;
            if (string.IsNullOrEmpty(dom)) { error = "The browser returned no page."; return null; }
            if (dom.Length > maxChars) { error = "The rendered page is larger than 64 MB."; return null; }
            var marker = dom.IndexOf("id=\"out\"", StringComparison.Ordinal);
            if (marker < 0) { error = "The page did not finish rendering (timeout?)."; return null; }
            var start = dom.IndexOf('>', marker);
            var end = start < 0 ? -1 : dom.IndexOf("</script>", start, StringComparison.OrdinalIgnoreCase);
            if (start < 0 || end < 0) { error = "The render result is incomplete."; return null; }
            var json = dom.Substring(start + 1, end - start - 1);
            try
            {
                using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
                if (!doc.RootElement.TryGetProperty("results", out var arr) || arr.ValueKind != JsonValueKind.Array)
                {
                    error = "The render result has no results.";
                    return null;
                }

                var list = new List<HeadlessRenderOutput>();
                foreach (var item in arr.EnumerateArray())
                {
                    var index = item.TryGetProperty("index", out var i) && i.TryGetInt32(out var n) ? n : -1;
                    var err = item.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                    string? svg = null;
                    if (item.TryGetProperty("svg", out var s) && s.ValueKind == JsonValueKind.String)
                    {
                        try
                        {
                            svg = Encoding.UTF8.GetString(Convert.FromBase64String(s.GetString()!));
                        }
                        catch (FormatException)
                        {
                            err ??= "The SVG could not be decoded.";
                        }
                    }

                    if (index < 0 && err != null)
                    {
                        error = err;
                        return null;
                    }

                    list.Add(new HeadlessRenderOutput(index, svg, err));
                }

                return list.OrderBy(o => o.Index).ToList();
            }
            catch (JsonException ex)
            {
                error = "The render result is not valid JSON: " + ex.Message;
                return null;
            }
        }

        /// <summary>Renders (or only parses, <paramref name="parseOnly"/>) every diagram in one browser run.</summary>
        public async Task<IReadOnlyList<HeadlessRenderOutput>> RunBatchAsync(IReadOnlyList<string> diagrams, string theme, bool parseOnly, CancellationToken ct)
        {
            if (diagrams.Count == 0) return Array.Empty<HeadlessRenderOutput>();
            ThrowIfUnresponsive();
            var folder = CreateJobFolder();
            try
            {
                File.Copy(_mermaidScriptPath, Path.Combine(folder, "mermaid.min.js"), overwrite: true);
                var job = BuildJobJson(diagrams, theme, parseOnly);
                var page = Path.Combine(folder, "render.html");
                File.WriteAllText(page, BuildRenderPage(job), new UTF8Encoding(false));
                var result = await _runner.RunAsync(new ProcessRunRequest(_browserPath,
                    BuildArguments(Path.Combine(folder, "profile"), ToFileUri(page)), folder, _timeout, MaxDumpChars), ct).ConfigureAwait(false);
                if (result.TimedOut) throw new HeadlessRenderException(_unresponsiveMessage = $"The headless browser timed out after {_timeout.TotalSeconds:0} s.");
                if (result.OutputTruncated) throw new HeadlessRenderException("The rendered page is larger than 64 MB.");
                var outputs = ParseDumpedDom(result.StdOut, out var error);
                if (outputs == null) throw new HeadlessRenderException(error ?? "Rendering failed.");
                return outputs;
            }
            finally
            {
                TryDelete(folder);
            }
        }

        private void ThrowIfUnresponsive()
        {
            if (_unresponsiveMessage != null) throw new HeadlessRenderException(_unresponsiveMessage + " Skipped (the browser did not respond earlier in this run).");
        }

        /// <summary>Renders many diagrams in one run and caches the SVGs for <see cref="RenderSvgAsync"/>.</summary>
        public async Task PrerenderAsync(IEnumerable<string> diagrams, string theme, CancellationToken ct)
        {
            var pending = diagrams.Distinct(StringComparer.Ordinal).Where(d => !_svgCache.ContainsKey(CacheKey(d, theme))).ToList();
            if (pending.Count == 0) return;
            var outputs = await RunBatchAsync(pending, theme, parseOnly: false, ct).ConfigureAwait(false);
            foreach (var o in outputs)
            {
                if (o.Svg != null && o.Index >= 0 && o.Index < pending.Count) _svgCache[CacheKey(pending[o.Index], theme)] = o.Svg;
            }
        }

        public async Task<string> RenderSvgAsync(string mermaidCode, string theme, CancellationToken ct)
        {
            if (_svgCache.TryGetValue(CacheKey(mermaidCode, theme), out var cached)) return cached;
            var outputs = await RunBatchAsync(new[] { mermaidCode }, theme, parseOnly: false, ct).ConfigureAwait(false);
            var first = outputs.FirstOrDefault();
            if (first?.Svg == null) throw new HeadlessRenderException(first?.Error ?? "The diagram could not be rendered.");
            _svgCache[CacheKey(mermaidCode, theme)] = first.Svg;
            return first.Svg;
        }

        public async Task<byte[]> RasterizePngAsync(string svg, int scale, CancellationToken ct)
        {
            scale = System.Math.Clamp(scale, 1, 4);
            var (w, h) = ReadSvgSize(svg);
            var width = System.Math.Clamp((int)System.Math.Ceiling(w * scale), 16, 8000);
            var height = System.Math.Clamp((int)System.Math.Ceiling(h * scale), 16, 8000);
            ThrowIfUnresponsive();
            var folder = CreateJobFolder();
            try
            {
                var page = Path.Combine(folder, "png.html");
                var data = Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));
                File.WriteAllText(page,
                    "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"" + PageCsp + "\">" +
                    "<style>html,body{margin:0;padding:0;background:#fff;overflow:hidden}img{display:block}</style></head><body>" +
                    $"<img width=\"{width}\" height=\"{height}\" src=\"data:image/svg+xml;base64,{data}\" alt=\"\"></body></html>",
                    new UTF8Encoding(false));
                var shot = Path.Combine(folder, "shot.png");
                var result = await _runner.RunAsync(new ProcessRunRequest(_browserPath,
                    BuildScreenshotArguments(Path.Combine(folder, "profile"), shot, width, height, ToFileUri(page)), folder, _timeout, 1024 * 1024), ct).ConfigureAwait(false);
                if (result.TimedOut) throw new HeadlessRenderException(_unresponsiveMessage = $"The headless browser timed out after {_timeout.TotalSeconds:0} s.");
                if (!File.Exists(shot)) throw new HeadlessRenderException("The headless browser produced no screenshot.");
                return File.ReadAllBytes(shot);
            }
            finally
            {
                TryDelete(folder);
            }
        }

        /// <summary>Width/height from the SVG's width/height attributes or viewBox (fallback 800×600).</summary>
        public static (double Width, double Height) ReadSvgSize(string svg)
        {
            var tagEnd = svg.IndexOf('>');
            var tag = tagEnd > 0 ? svg.Substring(0, tagEnd) : svg;
            var viewBox = System.Text.RegularExpressions.Regex.Match(tag, "viewBox=\"\\s*([-0-9.eE]+)[ ,]+([-0-9.eE]+)[ ,]+([0-9.eE]+)[ ,]+([0-9.eE]+)");
            if (viewBox.Success &&
                double.TryParse(viewBox.Groups[3].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var vw) &&
                double.TryParse(viewBox.Groups[4].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var vh) &&
                vw > 0 && vh > 0)
            {
                return (vw, vh);
            }

            return (800, 600);
        }

        public static string BuildJobJson(IReadOnlyList<string> diagrams, string theme, bool parseOnly)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("mode", parseOnly ? "parse" : "render");
                writer.WriteString("theme", string.IsNullOrWhiteSpace(theme) ? "default" : theme);
                writer.WriteStartArray("diagrams");
                foreach (var d in diagrams) writer.WriteStringValue(d);
                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static string CacheKey(string code, string theme) => theme + "\u0000" + code;

        private string CreateJobFolder()
        {
            var folder = Path.Combine(_tempRoot, "mdd-cli-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            return folder;
        }

        private static void TryDelete(string folder)
        {
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine("Could not delete the render folder: " + ex.Message);
            }
        }
    }

    /// <summary>A headless render failed (timeout, no output, malformed result).</summary>
    public sealed class HeadlessRenderException : Exception
    {
        public HeadlessRenderException(string message) : base(message) { }
    }
}
