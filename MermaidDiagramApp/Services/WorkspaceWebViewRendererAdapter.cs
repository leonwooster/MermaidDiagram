using System;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// GUI <see cref="IWorkspaceDiagramRenderer"/> for the v2.1 workspace export (spec §3.4 / §10.2): Mermaid → SVG through
    /// the preview WebView2's export renderer and SVG → PNG through the diagram export service. The host passes the two
    /// delegates (they marshal to the UI thread themselves), so this adapter has no WebView2 reference and stays testable.
    /// </summary>
    public sealed class WorkspaceWebViewRendererAdapter : IWorkspaceDiagramRenderer
    {
        private readonly Func<string, string, CancellationToken, Task<string>> _renderSvg;
        private readonly Func<string, int, CancellationToken, Task<byte[]>> _rasterizePng;

        /// <param name="renderSvg">(mermaid code, theme, ct) → SVG markup.</param>
        /// <param name="rasterizePng">(svg, scale 1..4, ct) → PNG bytes.</param>
        public WorkspaceWebViewRendererAdapter(Func<string, string, CancellationToken, Task<string>> renderSvg,
                                               Func<string, int, CancellationToken, Task<byte[]>> rasterizePng)
        {
            _renderSvg = renderSvg ?? throw new ArgumentNullException(nameof(renderSvg));
            _rasterizePng = rasterizePng ?? throw new ArgumentNullException(nameof(rasterizePng));
        }

        public async Task<string> RenderSvgAsync(string mermaidCode, string theme, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var svg = await _renderSvg(mermaidCode ?? string.Empty, theme ?? string.Empty, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(svg)) throw new InvalidOperationException("The diagram renderer returned no SVG.");
            return svg;
        }

        public async Task<byte[]> RasterizePngAsync(string svg, int scale, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var bytes = await _rasterizePng(svg ?? string.Empty, System.Math.Clamp(scale, 1, 4), ct).ConfigureAwait(false);
            if (bytes == null || bytes.Length == 0) throw new InvalidOperationException("PNG rasterization produced no data.");
            return bytes;
        }
    }
}
