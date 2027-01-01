// MainWindow.ScrollSync.cs
// Partial class for MainWindow containing synchronized scrolling: editor click -> preview
// highlight, preview click -> editor line, continuous Sync Scroll (View > Sync Scroll, persisted)
// in both directions, and the render options (render ID, document ID, diagram line map) that let
// the renderer stamp data-line attributes while it renders. The line <-> fraction math lives in
// ScrollSyncMapper and the echo/loop guard in ScrollSyncController.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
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

        /// <summary>
        /// TextControlBox 1.1.5 has no scroll event, so the editor's VerticalScroll is sampled at
        /// this interval (a property read; nothing happens while it is unchanged).
        /// </summary>
        private static readonly TimeSpan EditorScrollPollInterval = TimeSpan.FromMilliseconds(80);

        /// <summary>After a tab switch the editor restores its own scroll; that is not a user scroll to mirror.</summary>
        private static readonly TimeSpan EditorScrollQuietAfterTabSwitch = TimeSpan.FromMilliseconds(600);

        /// <summary>
        /// TextControlBox internals (decompiled 1.1.5): line height = RenderedFontSize + 2 px and
        /// VerticalScroll = pixel offset / 4, so the top line is VerticalScroll * 4 / line height.
        /// </summary>
        private const double EditorScrollUnitsPerPixel = 4.0;
        private const double EditorLineSpacingExtra = 2.0;

        private readonly ScrollSyncController _scrollSyncController = new();
        private IReadOnlyList<ScrollSyncAnchor> _previewScrollAnchors = Array.Empty<ScrollSyncAnchor>();
        private DispatcherTimer? _editorScrollPollTimer;
        private double _lastEditorVerticalScroll = double.NaN;
        private DateTime _editorScrollQuietUntilUtc = DateTime.MinValue;

        private void InitializeSynchronizedScrolling()
        {
            try
            {
                // Hook into the code editor's mouse click event (editor -> preview).
                // Preview -> editor clicks are handled by a delegated listener installed once
                // in UnifiedRenderer.html, reported through the 'scrollToLine' web message.
                CodeEditor.PointerPressed += CodeEditor_PointerPressed;

                // Continuous Sync Scroll: editor scroll polling (editor -> preview); the page
                // reports user scrolls as 'previewScroll' messages (preview -> editor)
                _editorScrollPollTimer = new DispatcherTimer { Interval = EditorScrollPollInterval };
                _editorScrollPollTimer.Tick += EditorScrollPollTimer_Tick;
                _tabService.ActiveTabChanged += OnActiveTabChangedForScrollSync;
                _logger.LogDebug("Synchronized scrolling initialized (click + sync scroll)");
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

        #region Sync Scroll (continuous, both directions)

        private bool IsSyncScrollEnabled => _scrollSyncController.IsEnabled;

        /// <summary>Both panes are on screen side by side (no point mirroring a hidden pane).</summary>
        private bool CanSyncScroll =>
            _scrollSyncController.IsEnabled
            && _isWebViewReady
            && PreviewBrowser?.CoreWebView2 != null
            && !_isFullScreen
            && !_isPresentationMode
            && !_isBuilderVisible
            && _panelLayout.Mode == PanelLayoutMode.Split;

        /// <summary>Applies the saved Sync Scroll toggle (called from RestoreViewLayout).</summary>
        private void ApplySyncScrollSetting(bool enabled)
        {
            _scrollSyncController.SetEnabled(enabled);
            SyncScrollMenuItem.IsChecked = enabled;
            _lastEditorVerticalScroll = double.NaN;
            if (enabled)
            {
                _editorScrollPollTimer?.Start();
            }
            else
            {
                _editorScrollPollTimer?.Stop();
            }
        }

        /// <summary>View &gt; Sync Scroll: turns continuous syncing on/off and remembers the choice.</summary>
        private void SyncScrollMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var enabled = SyncScrollMenuItem.IsChecked;
            ApplySyncScrollSetting(enabled);
            _viewLayoutSettings.SaveSyncScrollEnabled(enabled);
            ShowStatusNote(enabled ? "Sync Scroll on" : "Sync Scroll off");
            if (enabled)
            {
                // Line the preview up with the editor right away
                _ = SyncPreviewToEditorScrollAsync(force: true);
            }
        }

        private void OnActiveTabChangedForScrollSync(object? sender, TabChangedEventArgs e)
        {
            _scrollSyncController.Reset();
            _previewScrollAnchors = Array.Empty<ScrollSyncAnchor>();
            _lastEditorVerticalScroll = double.NaN;
            _editorScrollQuietUntilUtc = DateTime.UtcNow + EditorScrollQuietAfterTabSwitch;
        }

        private void CleanupSynchronizedScrolling()
        {
            if (_editorScrollPollTimer != null)
            {
                _editorScrollPollTimer.Stop();
                _editorScrollPollTimer.Tick -= EditorScrollPollTimer_Tick;
            }
            _tabService.ActiveTabChanged -= OnActiveTabChangedForScrollSync;
        }

        /// <summary>Editor line height in pixels (TextControlBox: zoomed font size + 2).</summary>
        private double EditorLineHeight
        {
            get
            {
                var fontSize = (double)CodeEditor.RenderedFontSize;
                return double.IsFinite(fontSize) && fontSize > 0 ? fontSize + EditorLineSpacingExtra : 0;
            }
        }

        /// <summary>First visible editor line (0-based) and the number of lines that fit.</summary>
        private (int TopLine, int VisibleLines) GetEditorViewport()
        {
            var lineHeight = EditorLineHeight;
            if (lineHeight <= 0) return (System.Math.Max(0, CodeEditor.CurrentLineIndex), 1);

            var scroll = CodeEditor.VerticalScroll;
            var top = double.IsFinite(scroll) ? (int)(scroll * EditorScrollUnitsPerPixel / lineHeight) : 0;
            var visible = System.Math.Max(1, (int)(CodeEditor.ActualHeight / lineHeight));
            return (System.Math.Clamp(top, 0, System.Math.Max(0, CodeEditor.NumberOfLines - 1)), visible);
        }

        private void EditorScrollPollTimer_Tick(object? sender, object e)
        {
            try
            {
                var scroll = CodeEditor.VerticalScroll;
                if (!double.IsFinite(scroll)) return;

                var changed = double.IsNaN(_lastEditorVerticalScroll) || System.Math.Abs(scroll - _lastEditorVerticalScroll) >= 0.5;
                var isFirstSample = double.IsNaN(_lastEditorVerticalScroll);
                _lastEditorVerticalScroll = scroll;
                if (!changed || isFirstSample || DateTime.UtcNow < _editorScrollQuietUntilUtc) return;

                _ = SyncPreviewToEditorScrollAsync(force: false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Editor scroll poll failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Editor -> preview: maps the editor's top line to a preview scroll fraction (through the
        /// preview's heading/block anchors when known) and asks the page to scroll there.
        /// </summary>
        private async Task SyncPreviewToEditorScrollAsync(bool force)
        {
            if (!CanSyncScroll) return;
            if (!force && !_scrollSyncController.TryBeginSync(ScrollSyncSource.Editor)) return;

            try
            {
                var (topLine, visibleLines) = GetEditorViewport();
                var fraction = ScrollSyncMapper.MapLineToFractionWithAnchors(
                    topLine, CodeEditor.NumberOfLines, _previewScrollAnchors, visibleLines);
                var script = string.Create(CultureInfo.InvariantCulture,
                    $"window.syncPreviewScrollFraction ? window.syncPreviewScrollFraction({fraction:0.#####}) : 'unavailable'");
                await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(script);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Sync preview scroll failed: {ex.Message}");
            }
        }

        /// <summary>Preview -> editor: the user scrolled the preview ('previewScroll' web message).</summary>
        private void HandlePreviewScrollMessage(WebMessage message)
        {
            var fraction = message.GetDouble("fraction");
            if (fraction == null) return;
            var topLine = message.GetInt32("topLine") ?? 0;

            DispatcherQueue.TryEnqueue(() =>
            {
                if (!CanSyncScroll || !_scrollSyncController.TryBeginSync(ScrollSyncSource.Preview)) return;
                ScrollEditorToFraction(fraction.Value, topLine);
            });
        }

        private void HandlePreviewScrollAnchorsMessage(WebMessage message)
        {
            var anchors = message.GetScrollSyncAnchors("anchors");
            DispatcherQueue.TryEnqueue(() => _previewScrollAnchors = anchors);
        }

        /// <summary>Scrolls the editor so the line mapped from the preview fraction is at the top.</summary>
        private void ScrollEditorToFraction(double fraction, int previewTopLine)
        {
            try
            {
                var lineHeight = EditorLineHeight;
                var totalLines = CodeEditor.NumberOfLines;
                if (lineHeight <= 0 || totalLines <= 0) return;

                var (_, visibleLines) = GetEditorViewport();
                var line = _previewScrollAnchors.Count > 0 || previewTopLine <= 0
                    ? ScrollSyncMapper.MapFractionToLineWithAnchors(fraction, totalLines, _previewScrollAnchors, visibleLines)
                    : System.Math.Clamp(previewTopLine - 1, 0, totalLines - 1);

                var target = line * lineHeight / EditorScrollUnitsPerPixel;
                if (System.Math.Abs(target - CodeEditor.VerticalScroll) < 0.5) return;

                CodeEditor.VerticalScroll = target;
                // Our own scroll: the poll must not mirror it back to the preview
                _lastEditorVerticalScroll = CodeEditor.VerticalScroll;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Sync editor scroll failed: {ex.Message}");
            }
        }

        #endregion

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

            // Click-to-jump Diagram Inspector: element ids / kinds per diagram (data-inspect-id tags)
            var inspectMapJson = "[]";
            try
            {
                inspectMapJson = MermaidElementLocator.SerializeInspectMap(content, isMarkdown);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Inspect map not built: {ex.Message}");
            }

            // Canvas Edit: flowchart edges per diagram (data-edge-from/-to/-occ tags), cheap to build
            var edgeMapJson = BuildEdgeMapJson(content, isMarkdown);

            // v1.7 Canvas Edit: sequence / ER / class element maps ("[]" while Canvas Edit is off)
            var canvasMapJson = BuildCanvasMapJson(content, isMarkdown);

            // v1.8: sub-diagram drill badges (MainWindow.SubDiagrams.cs) and %% @icon overlays (MainWindow.IconPacks.cs)
            var drillMapJson = BuildDrillMapJson(content, isMarkdown);
            var iconMapJson = BuildIconMapJson(content, isMarkdown);

            return $"{{\"renderId\":{ticket.RenderId},\"docId\":{docIdJson},\"scroll\":{scrollJson},\"lineMap\":{lineMapJson},\"inspectMap\":{inspectMapJson},\"edgeMap\":{edgeMapJson},\"canvasMap\":{canvasMapJson},\"drillMap\":{drillMapJson},\"iconMap\":{iconMapJson}}}";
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
