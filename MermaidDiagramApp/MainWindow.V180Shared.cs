// v1.8 helpers shared by the drill-down, style, icon, publish, co-edit and snapshot partials:
// active-document text and diagram lookup, the docId guard for page messages, page script calls and
// the rendered SVG of one diagram (window.getDiagramSvgAt, decorations stripped by the page).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        private SubDiagramNavigationService? _subDiagramNavigation;

        /// <summary>The DI singleton (it shares the v1.7 cross-file link resolver).</summary>
        private SubDiagramNavigationService SubDiagramNavigation =>
            _subDiagramNavigation ??= ResolveAppService<SubDiagramNavigationService>()
                ?? new SubDiagramNavigationService(ResolveAppService<CrossFileLinkResolverService>() ?? new CrossFileLinkResolverService());

        /// <summary>The active editor text with <c>\n</c> line breaks (the form every v1.8 service expects).</summary>
        private string GetEditorText() => string.Join("\n", CodeEditor.Lines);

        /// <summary>1-based caret line of the editor.</summary>
        private int GetCaretLine() =>
            (CodeEditor.CursorPosition?.LineNumber ?? System.Math.Max(0, CodeEditor.CurrentLineIndex)) + 1;

        /// <summary>
        /// The diagram block at the caret (or the nearest one above it, else the first); -1 when the
        /// document has no diagram.
        /// </summary>
        private int GetDiagramIndexAtCaret()
        {
            try
            {
                var blocks = MermaidElementLocator.EnumerateBlocks(GetEditorText(), IsActiveDocumentMarkdown());
                if (blocks.Count == 0) return -1;
                var line = GetCaretLine();
                var containing = blocks.LastOrDefault(b => b.FenceLine <= line && line <= (b.CloseFenceLine ?? b.ContentEndLine));
                if (containing != null) return containing.Index;
                var above = blocks.LastOrDefault(b => b.FenceLine <= line);
                return (above ?? blocks[0]).Index;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Diagram at caret not found: {ex.Message}");
                return -1;
            }
        }

        /// <summary>"#1 System Overview" choices for every diagram of the active document (titles from DeriveTitle).</summary>
        private IReadOnlyList<DiagramChoiceItem> GetDiagramChoices()
        {
            var result = new List<DiagramChoiceItem>();
            try
            {
                var text = GetEditorText();
                var isMarkdown = IsActiveDocumentMarkdown();
                var path = _tabService.ActiveTab?.FilePath;
                foreach (var block in MermaidElementLocator.EnumerateBlocks(text, isMarkdown))
                {
                    result.Add(new DiagramChoiceItem(block.Index, SubDiagramNavigation.DeriveTitle(text, isMarkdown, block.Index, path)));
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Diagram list not built: {ex.Message}");
            }
            return result;
        }

        /// <summary>
        /// Guard for v1.8 page messages: not closed, not presenting, and the message's docId is the
        /// active tab (unlike the canvas guard, Canvas Edit doesn't have to be on).
        /// </summary>
        private bool IsV180MessageForActiveTab(string? docId)
        {
            if (_presentation.IsActive || _walkthrough.IsActive || _isClosed) return false;
            var active = _tabService.ActiveTab;
            if (active == null) return false;
            if (!string.IsNullOrEmpty(docId) && !string.Equals(docId, active.Id.ToString("N"), StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogDebug("v1.8 page message for another document ignored");
                return false;
            }
            return true;
        }

        /// <summary>
        /// Calls a page hook (<c>window.setDrillTrail(json)</c> etc.) when the renderer is ready; the call is
        /// guarded with <c>window.fn &amp;&amp;</c> so an older page never throws. Fire-and-forget.
        /// </summary>
        private async void CallPageFunction(string functionName, string? jsonArgument)
        {
            try
            {
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null || _isClosed) return;
                var arg = jsonArgument ?? "null";
                await PreviewBrowser.ExecuteScriptAsync($"window.{functionName} && window.{functionName}({arg})");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Page call {functionName} failed: {ex.Message}");
            }
        }

        /// <summary>
        /// The rendered SVG of diagram <paramref name="index"/> (0-based) through <c>window.getDiagramSvgAt</c>:
        /// serialized by the page with canvas, drill and presence decorations stripped and icon tiles
        /// inlined. Empty when the renderer isn't ready or the diagram isn't rendered.
        /// </summary>
        private async Task<string> GetDiagramSvgAtAsync(int index)
        {
            try
            {
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null || index < 0) return string.Empty;
                await EnsureAllDiagramsRenderedAsync();
                var json = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(
                    $"window.getDiagramSvgAt ? window.getDiagramSvgAt({index}) : ''");
                return JsonSerializer.Deserialize<string>(json) ?? string.Empty;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Diagram SVG not captured: {ex.Message}");
                return string.Empty;
            }
        }
    }
}
