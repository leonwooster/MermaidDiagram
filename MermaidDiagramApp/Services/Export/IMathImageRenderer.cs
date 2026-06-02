using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services.Export;

/// <summary>
/// Interface for rendering a single LaTeX math expression to an image file.
/// </summary>
public interface IMathImageRenderer
{
    /// <summary>
    /// Renders a single LaTeX expression to a PNG file via WebView2 and a screenshot capture
    /// of the rendered KaTeX output.
    /// </summary>
    /// <param name="latex">The inner LaTeX expression to render (delimiters already stripped).</param>
    /// <param name="displayMode">
    /// <c>true</c> to render the expression as block (display) math; <c>false</c> to render it as inline math.
    /// </param>
    /// <param name="outputPath">The path where the PNG image will be saved.</param>
    /// <param name="cancellationToken">Cancellation token for the async operation.</param>
    /// <returns>The path to the rendered image file.</returns>
    /// <remarks>
    /// Throws on failure (for example, when the expression cannot be rendered or the screenshot
    /// cannot be captured) so the caller can fall back to embedding the literal LaTeX source text.
    /// </remarks>
    Task<string> RenderToImageAsync(
        string latex,
        bool displayMode,
        string outputPath,
        CancellationToken cancellationToken);

    /// <summary>
    /// Cleans up the math export overlay in the WebView after all expressions have been rendered.
    /// Should be called after the render loop completes to restore the normal preview.
    /// </summary>
    Task CleanupAsync();
}
