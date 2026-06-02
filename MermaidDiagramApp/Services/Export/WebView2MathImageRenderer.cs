using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Services.Logging;
using Windows.Storage.Streams;

namespace MermaidDiagramApp.Services.Export;

/// <summary>
/// Renders a single LaTeX math expression to a PNG image file using WebView2.
/// </summary>
/// <remarks>
/// KaTeX renders math as HTML+CSS (not SVG), so this renderer uses the WebView2
/// screenshot capture path (<c>CapturePreviewAsync</c>) directly, mirroring the
/// foreignObject fallback used by <see cref="WebView2MermaidImageRenderer"/>.
/// </remarks>
public class WebView2MathImageRenderer : IMathImageRenderer
{
    private readonly IWebView2Wrapper _webView;
    private readonly ILogger _logger;

    public WebView2MathImageRenderer(IWebView2Wrapper webView, ILogger logger)
    {
        _webView = webView ?? throw new ArgumentNullException(nameof(webView));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Renders a single LaTeX expression to a PNG file.
    /// </summary>
    /// <param name="latex">The inner LaTeX expression to render (delimiters already stripped).</param>
    /// <param name="displayMode"><c>true</c> for block (display) math; <c>false</c> for inline math.</param>
    /// <param name="outputPath">The path where the PNG image will be saved.</param>
    /// <param name="cancellationToken">Cancellation token for the async operation.</param>
    /// <returns>The path to the rendered image file.</returns>
    public async Task<string> RenderToImageAsync(
        string latex,
        bool displayMode,
        string outputPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(latex))
        {
            throw new ArgumentException("LaTeX expression cannot be null or empty", nameof(latex));
        }

        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new ArgumentException("Output path cannot be null or empty", nameof(outputPath));
        }

        try
        {
            _logger.LogDebug($"Starting math rendering (displayMode: {displayMode})");
            _logger.LogDebug($"LaTeX length: {latex.Length} characters");
            _logger.LogDebug($"Output path: {outputPath}");
            _logger.LogDebug($"LaTeX preview: {(latex.Length > 100 ? latex.Substring(0, 100) + "..." : latex)}");

            // Check for cancellation
            cancellationToken.ThrowIfCancellationRequested();

            // Render the LaTeX expression in WebView2 via KaTeX.
            var renderScript = GenerateRenderScript(latex, displayMode);

            try
            {
                _logger.LogDebug("Executing math render script in WebView2...");
                await _webView.ExecuteScriptAsync(renderScript);
                _logger.LogDebug("Math render script executed successfully");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to execute math render script in WebView2. LaTeX source: {latex}", ex);
                throw new InvalidOperationException("Failed to render math expression. The LaTeX may be invalid or WebView2 is not available.", ex);
            }

            // Wait a bit for rendering to complete.
            _logger.LogDebug("Waiting for math rendering to complete...");
            await Task.Delay(1000, cancellationToken);

            // Check for cancellation again
            cancellationToken.ThrowIfCancellationRequested();

            // KaTeX renders HTML+CSS (not SVG), so capture the rendered output as a screenshot.
            try
            {
                await CaptureWebView2Screenshot(outputPath, cancellationToken);
                _logger.LogInformation($"Captured math expression screenshot to {outputPath}");
            }
            catch (Exception screenshotEx)
            {
                _logger.LogError($"Math screenshot capture failed. LaTeX source: {latex}", screenshotEx);
                throw new InvalidOperationException($"WebView2 screenshot capture failed for math expression: {screenshotEx.Message}", screenshotEx);
            }

            return outputPath;
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Math rendering was cancelled");
            throw;
        }
        catch (InvalidOperationException)
        {
            // Re-throw InvalidOperationException as-is (these are our custom error messages).
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError($"Unexpected error rendering math expression. LaTeX source: {latex}", ex);
            throw new InvalidOperationException($"Unexpected error rendering math expression: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Removes the math export overlay from the WebView, restoring the normal preview.
    /// </summary>
    public async Task CleanupAsync()
    {
        try
        {
            await _webView.ExecuteScriptAsync("if (window.cleanupMathExport) { window.cleanupMathExport(); }");
            _logger.LogDebug("Math export container cleaned up");
        }
        catch (Exception ex)
        {
            _logger.LogWarning($"Failed to cleanup math export container: {ex.Message}");
        }
    }

    /// <summary>
    /// Generates the JavaScript command to render a single LaTeX expression in WebView2.
    /// </summary>
    private string GenerateRenderScript(string latex, bool displayMode)
    {
        // Escape content for JavaScript.
        var escapedLatex = System.Text.Json.JsonSerializer.Serialize(latex);
        var displayModeLiteral = displayMode ? "true" : "false";

        return $@"
            (function() {{
                try {{
                    if (window.renderMathForExport) {{
                        window.renderMathForExport({escapedLatex}, {displayModeLiteral}, 'light');
                    }} else {{
                        throw new Error('renderMathForExport function not available');
                    }}
                }} catch (error) {{
                    console.error('Math render error:', error);
                    window.chrome.webview.postMessage({{
                        type: 'renderError',
                        error: error.message
                    }});
                }}
            }})();
        ";
    }

    /// <summary>
    /// Captures a screenshot from WebView2 of the rendered KaTeX output.
    /// </summary>
    private async Task CaptureWebView2Screenshot(string outputPath, CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogDebug("Attempting WebView2 screenshot capture for math expression");

            // Use WebView2's built-in screenshot capability.
            using var stream = new MemoryStream();

            // Get the CoreWebView2 from our wrapper.
            var coreWebView2 = ((CoreWebView2Wrapper)_webView).CoreWebView2;

            await coreWebView2.CapturePreviewAsync(
                Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,
                stream.AsRandomAccessStream());

            stream.Position = 0;

            // Save the screenshot to the output file.
            using var fileStream = File.Create(outputPath);
            await stream.CopyToAsync(fileStream, cancellationToken);

            _logger.LogDebug($"WebView2 math screenshot saved to {outputPath}");
        }
        catch (Exception ex)
        {
            _logger.LogError($"Failed to capture WebView2 math screenshot: {ex.Message}", ex);
            throw new InvalidOperationException($"WebView2 screenshot capture failed: {ex.Message}", ex);
        }
    }
}
