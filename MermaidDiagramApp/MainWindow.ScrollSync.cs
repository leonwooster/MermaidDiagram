// MainWindow.ScrollSync.cs
// Partial class for MainWindow containing synchronized scrolling: editor click -> preview
// highlight, preview click -> editor line, and the render options (render ID, document ID,
// diagram line map) that let the renderer stamp data-line attributes while it renders.

using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Input;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Synchronized Scrolling

        private readonly MermaidCodeParser _codeParser = new MermaidCodeParser();

        private void InitializeSynchronizedScrolling()
        {
            try
            {
                // Hook into the code editor's mouse click event (editor -> preview).
                // Preview -> editor clicks are handled by a delegated listener installed once
                // in UnifiedRenderer.html, reported through the 'scrollToLine' web message.
                CodeEditor.PointerPressed += CodeEditor_PointerPressed;
                _logger.LogDebug("Synchronized scrolling initialized (click-based)");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to initialize synchronized scrolling: {ex.Message}", ex);
            }
        }

        private async void CodeEditor_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            try
            {
                // Small delay to ensure cursor position is updated
                await Task.Delay(50);

                // Get current caret line from TextControlBox
                int currentLine = CodeEditor.CurrentLineIndex;
                if (currentLine >= 0)
                {
                    await SyncPreviewToLine(currentLine);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Click handler error: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Scrolls the preview to (and highlights) the element rendered from the given 0-based
        /// editor line. Elements carry data-line attributes stamped during rendering (markdown-it
        /// token line map for Markdown blocks, the diagram line map for SVG nodes); the page
        /// resolves the nearest element with a binary search over its line index.
        /// </summary>
        private async Task SyncPreviewToLine(int lineIndex)
        {
            if (PreviewBrowser?.CoreWebView2 == null || !_isWebViewReady || !IsPreviewVisible)
            {
                return;
            }

            try
            {
                // Convert 0-based index to 1-based line number
                int lineNumber = lineIndex + 1;
                var result = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(
                    $"window.revealSourceLine ? window.revealSourceLine({lineNumber}) : 'unavailable'");
                _logger.LogDebug($"Sync preview to line {lineNumber}: {result}");
            }
            catch (Exception ex)
            {
                _logger.LogError($"SyncPreviewToLine error: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Builds the options object for window.renderMermaid / window.renderMarkdown: the render
        /// ID and document (tab) the request belongs to, plus the diagram line map used to tag SVG
        /// elements with data-line while rendering.
        /// </summary>
        private string BuildRenderOptionsJson(string content, ContentType contentType, RenderTicket ticket)
        {
            bool isMarkdown = contentType == ContentType.Markdown || contentType == ContentType.MarkdownWithMermaid;
            var lineMapJson = MermaidCodeParser.SerializeLineMap(_codeParser.GetDiagramElements(content, isMarkdown));
            var docIdJson = ticket.DocumentId == Guid.Empty
                ? "null"
                : JsonSerializer.Serialize(ticket.DocumentId.ToString("N"));

            // Saved preview scroll of the tab; applied by the page only when this render
            // switches documents (ordinary edits keep the current scroll position)
            var scrollJson = "null";
            var tab = _tabService.Tabs.FirstOrDefault(t => t.Id == ticket.DocumentId);
            if (tab != null && double.IsFinite(tab.ScrollLeft) && double.IsFinite(tab.ScrollTop))
            {
                scrollJson = string.Create(CultureInfo.InvariantCulture, $"{{\"x\":{tab.ScrollLeft},\"y\":{tab.ScrollTop}}}");
            }

            return $"{{\"renderId\":{ticket.RenderId},\"docId\":{docIdJson},\"scroll\":{scrollJson},\"lineMap\":{lineMapJson}}}";
        }

        /// <summary>
        /// Scrolls the code editor to the specified line number (1-based).
        /// Called when the user clicks on a preview element that has a data-line attribute.
        /// </summary>
        private void ScrollEditorToLine(int lineNumber)
        {
            try
            {
                // Convert 1-based line to 0-based index
                int lineIndex = lineNumber - 1;
                
                if (lineIndex < 0 || lineIndex >= CodeEditor.NumberOfLines)
                {
                    _logger.LogDebug($"ScrollEditorToLine: line {lineNumber} out of range (total: {CodeEditor.NumberOfLines})");
                    return;
                }

                // Use GoToLine to scroll the editor to the target line
                CodeEditor.GoToLine(lineIndex);
                _logger.LogDebug($"Scrolled editor to line {lineNumber}");
            }
            catch (Exception ex)
            {
                _logger.LogError($"ScrollEditorToLine error: {ex.Message}", ex);
            }
        }

        #endregion
    }
}
