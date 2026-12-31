using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.Web.WebView2.Core;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services.Export;

/// <summary>
/// A hidden WebView2 (CoreWebView2Controller parented to an existing window, never shown) used
/// by batch export and <c>--export</c> to render Mermaid diagrams to SVG and to print standalone
/// HTML documents to PDF without touching the visible preview. Every call is marshalled to the
/// dispatcher thread the renderer was created on, so callers may await it from any thread
/// (BatchExportService continues on the thread pool). Pages are written to a private temp folder
/// and loaded over file://, so documents larger than NavigateToString's 2 MB limit (inlined
/// mermaid.min.js) and relative images work.
/// </summary>
public sealed class OffscreenWebView2Renderer : IDisposable
{
    private static readonly TimeSpan NavigationTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RenderTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);

    private readonly DispatcherQueue _dispatcher;
    private readonly CoreWebView2Controller _controller;
    private readonly CoreWebView2 _core;
    private readonly string _tempFolder;
    private readonly string? _mermaidScriptPath;
    private readonly ILogger? _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _svgPageLoaded;
    private int _nextId;
    private bool _disposed;

    private OffscreenWebView2Renderer(DispatcherQueue dispatcher, CoreWebView2Controller controller, string tempFolder, string? mermaidScriptPath, ILogger? logger)
    {
        _dispatcher = dispatcher;
        _controller = controller;
        _core = controller.CoreWebView2;
        _tempFolder = tempFolder;
        _mermaidScriptPath = mermaidScriptPath;
        _logger = logger;
    }

    /// <summary>
    /// Creates the hidden WebView2 under <paramref name="parentWindow"/> (it does not need to be
    /// visible). Must be called on a thread with a DispatcherQueue (the UI thread).
    /// <paramref name="mermaidScriptPath"/> is the local mermaid.min.js for SVG rendering
    /// (null = the pinned CDN build). Throws when the WebView2 runtime is unavailable.
    /// </summary>
    public static async Task<OffscreenWebView2Renderer> CreateAsync(IntPtr parentWindow, string? mermaidScriptPath, ILogger? logger = null)
    {
        var dispatcher = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("The offscreen renderer must be created on a UI thread.");

        var environment = await CoreWebView2Environment.CreateAsync();
        var controller = await environment.CreateCoreWebView2ControllerAsync(
            CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)parentWindow.ToInt64()));
        controller.IsVisible = false;
        // A desktop-sized viewport, so diagrams and documents lay out as they do in the app
        controller.Bounds = new Windows.Foundation.Rect(0, 0, 1280, 1600);

        var settings = controller.CoreWebView2.Settings;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsWebMessageEnabled = false;

        var tempFolder = Path.Combine(Path.GetTempPath(), "MermaidDiagramApp", "export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempFolder);

        var path = !string.IsNullOrEmpty(mermaidScriptPath) && File.Exists(mermaidScriptPath) ? mermaidScriptPath : null;
        logger?.LogDebug($"Offscreen WebView2 renderer ready (Mermaid: {path ?? "CDN"})");
        return new OffscreenWebView2Renderer(dispatcher, controller, tempFolder, path, logger);
    }

    /// <summary>Mermaid source → SVG markup (default light theme, strict security level).</summary>
    public Task<string> RenderMermaidSvgAsync(string mermaidCode, CancellationToken ct) =>
        RunOnDispatcherAsync(() => WithGateAsync(() => RenderMermaidSvgCoreAsync(mermaidCode ?? string.Empty, ct), ct));

    /// <summary>
    /// Loads <paramref name="html"/> (a standalone document), waits for its Mermaid diagrams, and
    /// prints it to <paramref name="outputPath"/> with the same page setup as File &gt; Export &gt; PDF.
    /// <paramref name="baseDirectory"/> resolves relative links and images (the source file's folder).
    /// </summary>
    public Task PrintHtmlToPdfAsync(string html, string outputPath, string? baseDirectory, CancellationToken ct) =>
        RunOnDispatcherAsync(async () =>
        {
            await WithGateAsync(() => PrintHtmlToPdfCoreAsync(html ?? string.Empty, outputPath, baseDirectory, ct), ct);
            return true;
        });

    private async Task<string> RenderMermaidSvgCoreAsync(string mermaidCode, CancellationToken ct)
    {
        if (!_svgPageLoaded)
        {
            var page = Path.Combine(_tempFolder, "render-svg.html");
            await File.WriteAllTextAsync(page, BatchExportHost.BuildSvgRenderPage(_mermaidScriptPath), new UTF8Encoding(false), ct);
            await NavigateAsync(new Uri(page).AbsoluteUri, ct);
            _svgPageLoaded = true;
        }

        var id = Interlocked.Increment(ref _nextId);
        var started = await _core.ExecuteScriptAsync(
            $"window.__renderSvg ? window.__renderSvg({id}, {JsonSerializer.Serialize(mermaidCode)}) : 'unavailable'");
        if (started.Contains("unavailable", StringComparison.Ordinal))
        {
            _svgPageLoaded = false;
            throw new InvalidOperationException("Mermaid could not be loaded in the export renderer (offline without a local mermaid.min.js?).");
        }

        var deadline = DateTime.UtcNow + RenderTimeout;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var json = await _core.ExecuteScriptAsync($"JSON.stringify(window.__svgResults[{id}] || null)");
            var resultJson = JsonSerializer.Deserialize<string>(json);
            if (!string.IsNullOrEmpty(resultJson) && resultJson != "null")
            {
                await _core.ExecuteScriptAsync($"delete window.__svgResults[{id}]");
                using var document = JsonDocument.Parse(resultJson);
                var root = document.RootElement;
                if (root.TryGetProperty("error", out var error))
                {
                    throw new InvalidOperationException($"Mermaid error: {error.GetString()}");
                }
                return root.TryGetProperty("svg", out var svg) ? svg.GetString() ?? string.Empty : string.Empty;
            }

            if (DateTime.UtcNow > deadline) throw new TimeoutException("The diagram took too long to render.");
            await Task.Delay(PollInterval, ct);
        }
    }

    private async Task PrintHtmlToPdfCoreAsync(string html, string outputPath, string? baseDirectory, CancellationToken ct)
    {
        _svgPageLoaded = false;
        var page = Path.Combine(_tempFolder, $"document-{Interlocked.Increment(ref _nextId)}.html");
        await File.WriteAllTextAsync(page, BatchExportHost.InjectBaseHref(html, baseDirectory), new UTF8Encoding(false), ct);
        try
        {
            await NavigateAsync(new Uri(page).AbsoluteUri, ct);
            await WaitForDiagramsAsync(ct);

            var directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var settings = CreatePdfPrintSettings(_core.Environment);
            if (!await _core.PrintToPdfAsync(outputPath, settings))
            {
                throw new IOException("WebView2 could not write the PDF file.");
            }
        }
        finally
        {
            TryDelete(page);
        }
    }

    /// <summary>
    /// The page setup of File &gt; Export &gt; PDF: the region's paper size, portrait, backgrounds,
    /// no header/footer, 16 mm margins.
    /// </summary>
    public static CoreWebView2PrintSettings CreatePdfPrintSettings(CoreWebView2Environment environment)
    {
        var settings = environment.CreatePrintSettings();
        var (width, height) = DocumentExportService.GetPdfPageSizeForCurrentRegion();
        settings.Orientation = CoreWebView2PrintOrientation.Portrait;
        settings.PageWidth = width;
        settings.PageHeight = height;
        settings.ShouldPrintBackgrounds = true;
        settings.ShouldPrintHeaderAndFooter = false;
        settings.ShouldPrintSelectionOnly = false;
        settings.ScaleFactor = 1.0;
        const double marginInches = 16 / 25.4;
        settings.MarginTop = marginInches;
        settings.MarginBottom = marginInches;
        settings.MarginLeft = marginInches;
        settings.MarginRight = marginInches;
        return settings;
    }

    /// <summary>Waits until Mermaid has processed every diagram (or isn't on the page / didn't load).</summary>
    private async Task WaitForDiagramsAsync(CancellationToken ct)
    {
        const string probe =
            "(function () {" +
            " var blocks = document.querySelectorAll('pre.mermaid');" +
            " if (blocks.length === 0) return 'done';" +
            " if (typeof window.mermaid === 'undefined') return document.readyState === 'complete' ? 'nomermaid' : 'wait';" +
            " return document.querySelectorAll('pre.mermaid:not([data-processed])').length === 0 ? 'done' : 'wait';" +
            "})()";

        var deadline = DateTime.UtcNow + RenderTimeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var state = JsonSerializer.Deserialize<string>(await _core.ExecuteScriptAsync(probe));
            if (state == "done") break;
            if (state == "nomermaid")
            {
                _logger?.LogWarning("Mermaid did not load for PDF export; diagrams are printed as code");
                break;
            }
            await Task.Delay(PollInterval, ct);
        }

        // Let the final layout and web fonts settle before printing
        await _core.ExecuteScriptAsync("document.fonts && document.fonts.ready ? 'ok' : 'ok'");
        await Task.Delay(150, ct);
    }

    private async Task NavigateAsync(string uri, CancellationToken ct)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args) => completion.TrySetResult(args.IsSuccess);

        _core.NavigationCompleted += OnCompleted;
        try
        {
            using var registration = ct.Register(() => completion.TrySetCanceled(ct));
            _core.Navigate(uri);
            var success = await completion.Task.WaitAsync(NavigationTimeout, ct);
            if (!success) throw new IOException("The export page could not be loaded.");
        }
        finally
        {
            _core.NavigationCompleted -= OnCompleted;
        }
    }

    /// <summary>One operation at a time: the WebView shows one page.</summary>
    private async Task<T> WithGateAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(ct);
        try
        {
            return await action();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task WithGateAsync(Func<Task> action, CancellationToken ct) =>
        await WithGateAsync(async () => { await action(); return true; }, ct);

    private Task<T> RunOnDispatcherAsync<T>(Func<Task<T>> action) => DispatcherQueueTasks.RunAsync(_dispatcher, action);

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug($"Could not delete temp export page: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        void Close()
        {
            try
            {
                _controller.Close();
            }
            catch (Exception ex)
            {
                _logger?.LogDebug($"Closing the offscreen renderer failed: {ex.Message}");
            }
        }

        if (_dispatcher.HasThreadAccess) Close();
        else _dispatcher.TryEnqueue(Close);

        try
        {
            Directory.Delete(_tempFolder, recursive: true);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug($"Could not delete temp export folder: {ex.Message}");
        }
    }
}

/// <summary>Runs async work on a DispatcherQueue thread and awaits it from any thread.</summary>
public static class DispatcherQueueTasks
{
    public static Task<T> RunAsync<T>(DispatcherQueue dispatcher, Func<Task<T>> action)
    {
        if (dispatcher == null) throw new ArgumentNullException(nameof(dispatcher));
        if (action == null) throw new ArgumentNullException(nameof(action));
        if (dispatcher.HasThreadAccess) return action();

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = dispatcher.TryEnqueue(async () =>
        {
            try
            {
                completion.TrySetResult(await action());
            }
            catch (OperationCanceledException ex)
            {
                completion.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        });
        if (!queued) completion.TrySetException(new InvalidOperationException("The UI thread is shutting down."));
        return completion.Task;
    }
}
