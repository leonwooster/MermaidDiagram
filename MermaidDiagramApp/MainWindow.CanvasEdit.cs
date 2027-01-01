// MainWindow.CanvasEdit.cs
// Partial class for MainWindow containing the v1.6 Canvas Edit toolbar (View > Canvas Edit Toolbar,
// Ctrl+Shift+M; session-only, off at every launch). The page's pill bar (UnifiedRenderer.html) adds
// nodes, connects them, changes shapes and deletes nodes / edges of flowcharts by posting
// canvas* messages; each one is recomputed here against the current editor text by
// MermaidCanvasEditService and applied as ONE selection replacement (one editor undo step) through
// TryApplySourceEdit, which the Diagram Inspector shares. Mermaid lays the diagram out: canvas
// actions edit source, never positions. The preview re-renders through the normal TextChanged
// debounce.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Microsoft.UI.Xaml;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Canvas Edit

        private const string CanvasStaleEditMessage = "The source changed. Try again.";

        private readonly CanvasSettingsService _canvasSettings = ResolveAppService<CanvasSettingsService>() ?? new CanvasSettingsService();
        private bool _isCanvasEditEnabled;

        /// <summary>View > Canvas Edit Toolbar.</summary>
        private void CanvasEditMenuItem_Click(object sender, RoutedEventArgs e)
        {
            SetCanvasEdit(CanvasEditMenuItem.IsChecked);
        }

        /// <summary>Ctrl+Shift+M (window and forwarded from the preview).</summary>
        private void ToggleCanvasEdit()
        {
            SetCanvasEdit(!_isCanvasEditEnabled);
        }

        private async void SetCanvasEdit(bool enabled)
        {
            _isCanvasEditEnabled = enabled;
            CanvasEditMenuItem.IsChecked = enabled;
            var firstUse = false;
            if (enabled)
            {
                ShowToast("Canvas Edit on: click nodes to edit (Ctrl+Shift+M to exit)");
                // The "Mermaid lays out the diagram for you" hint shows once
                firstUse = !_canvasSettings.LoadHintShown();
                if (firstUse) _canvasSettings.SaveHintShown(true);
            }

            try
            {
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return;
                var options = JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["shape"] = _canvasSettings.LoadDefaultShape().ToString().ToLowerInvariant(),
                    ["edgeStyle"] = _canvasSettings.LoadEdgeStyle().ToString().ToLowerInvariant(),
                    ["firstUse"] = firstUse,
                    // v1.7 sequence / ER / class tool defaults (MainWindow.CanvasEditExtended.cs)
                    ["seqArrow"] = _canvasSettings.LoadSeqArrow(),
                    ["erLeft"] = ExtendedCanvasWebMessages.GetErCardinalityName(_canvasSettings.LoadErLeft()),
                    ["erRight"] = ExtendedCanvasWebMessages.GetErCardinalityName(_canvasSettings.LoadErRight()),
                    ["erIdentifying"] = _canvasSettings.LoadErIdentifying(),
                    ["classRelation"] = ExtendedCanvasWebMessages.GetClassRelationName(_canvasSettings.LoadClassRelation()),
                    // v1.8 Sub-diagram tool (Create & Link needs a saved file; MainWindow.SubDiagrams.cs)
                    ["subdiagram"] = !string.IsNullOrEmpty(_tabService.ActiveTab?.FilePath)
                });
                await PreviewBrowser.ExecuteScriptAsync(
                    $"window.setCanvasEdit && window.setCanvasEdit({(enabled ? "true" : "false")}, {options})");

                // The render payload's canvasMap is only built while Canvas Edit is on: re-render once
                // so the page can tag sequence / ER / class elements
                if (enabled)
                {
                    _lastPreviewedCode = null;
                    SchedulePreviewRender();
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Canvas Edit not pushed to the preview: {ex.Message}");
            }
        }

        /// <summary>The page's own close button on the pill bar.</summary>
        private void HandleCanvasExit()
        {
            if (!_isCanvasEditEnabled) return;
            _isCanvasEditEnabled = false;
            CanvasEditMenuItem.IsChecked = false;
        }

        /// <summary>The default shape / edge style picked in the pill bar.</summary>
        private void HandleCanvasPreferences(WebMessage message)
        {
            var prefs = CanvasWebMessages.ReadPreferences(message);
            if (prefs != null)
            {
                if (MermaidCanvasEditService.TryParseShape(prefs.Shape, out var shape)) _canvasSettings.SaveDefaultShape(shape);
                if (MermaidCanvasEditService.TryParseEdgeStyle(prefs.EdgeStyle, out var style)) _canvasSettings.SaveEdgeStyle(style);
            }

            // v1.7 sequence / ER / class tool preferences (same message, optional fields)
            HandleExtendedCanvasPreferences(message);
        }

        /// <summary>The render payload's edge map (data-edge-* tags in the page); "[]" on any failure.</summary>
        private string BuildEdgeMapJson(string content, bool isMarkdown)
        {
            try
            {
                return MermaidCanvasEditService.SerializeEdgeMap(content, isMarkdown);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Edge map not built: {ex.Message}");
                return "[]";
            }
        }

        /// <summary>
        /// Common guard for canvas messages: canvas mode on (or the Inspector), not presenting, not
        /// closed, and the message's docId is the active tab.
        /// </summary>
        private bool IsCanvasMessageForActiveTab(string? docId)
        {
            if (!_isCanvasEditEnabled || _presentation.IsActive || _walkthrough.IsActive || _isClosed) return false;
            var active = _tabService.ActiveTab;
            if (active == null) return false;
            if (!string.IsNullOrEmpty(docId) && !string.Equals(docId, active.Id.ToString("N"), StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogDebug("Canvas edit for another document ignored");
                return false;
            }
            return true;
        }

        private void HandleCanvasAddNode(WebMessage message)
        {
            var add = CanvasWebMessages.ReadAddNode(message);
            var docId = add?.DocId;
            if (add == null || !IsCanvasMessageForActiveTab(docId)) return;
            if (!MermaidCanvasEditService.TryParseShape(add.Shape, out var shape))
            {
                PostCanvasEditResult(false, "Unknown shape");
                return;
            }

            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidCanvasEditService.AddNode(text, add.DiagramIndex, add.Label, shape,
                string.IsNullOrWhiteSpace(add.Id) ? null : add.Id, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasConnectNodes(WebMessage message)
        {
            var connect = CanvasWebMessages.ReadConnectNodes(message);
            var docId = connect?.DocId;
            if (connect == null || !IsCanvasMessageForActiveTab(docId)) return;
            if (!MermaidCanvasEditService.TryParseEdgeStyle(connect.EdgeStyle, out var style)) style = CanvasEdgeStyle.Arrow;

            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidCanvasEditService.ConnectNodes(text, connect.DiagramIndex, connect.FromId, connect.ToId, style,
                string.IsNullOrWhiteSpace(connect.Label) ? null : connect.Label, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasChangeNodeShape(WebMessage message)
        {
            var change = CanvasWebMessages.ReadChangeNodeShape(message);
            var docId = change?.DocId;
            if (change == null || !IsCanvasMessageForActiveTab(docId)) return;
            if (!MermaidCanvasEditService.TryParseShape(change.Shape, out var shape))
            {
                PostCanvasEditResult(false, "Unknown shape");
                return;
            }

            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidCanvasEditService.ChangeNodeShape(text, change.DiagramIndex, change.NodeId, shape, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasDeleteNode(WebMessage message)
        {
            var delete = CanvasWebMessages.ReadDeleteNode(message);
            var docId = delete?.DocId;
            if (delete == null || !IsCanvasMessageForActiveTab(docId)) return;

            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidCanvasEditService.DeleteNode(text, delete.DiagramIndex, delete.NodeId, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result, undoHint: true);
        }

        private void HandleCanvasDeleteEdge(WebMessage message)
        {
            var delete = CanvasWebMessages.ReadDeleteEdge(message);
            var docId = delete?.DocId;
            if (delete == null || !IsCanvasMessageForActiveTab(docId)) return;

            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidCanvasEditService.DeleteEdge(text, delete.DiagramIndex, delete.FromId, delete.ToId, delete.Occurrence,
                IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result, undoHint: true);
        }

        /// <summary>
        /// Applies a service result as one undo step (TryApplySourceEdit), reveals the line, shows the
        /// summary and reports back to the page. A stale edit shows "The source changed. Try again."
        /// </summary>
        private void ApplyCanvasEdit(CanvasEditResult result, bool undoHint = false)
        {
            if (!result.Success)
            {
                PostCanvasEditResult(false, result.ErrorMessage ?? "The change could not be applied.");
                return;
            }

            if (result.Edit != null)
            {
                var linesBefore = CodeEditor.Lines.ToList();
                if (!TryApplySourceEdit(result.Edit, out var error))
                {
                    ShowToast(error ?? CanvasStaleEditMessage);
                    PostCanvasEditResult(false, CanvasStaleEditMessage);
                    return;
                }
                RecordSourceEditInJournal(result.Edit, linesBefore);
                if (result.ModifiedLine > 0) RevealSourceLine(result.ModifiedLine);
            }

            var note = result.Summary;
            if (result.Warnings.Count > 0) note += " (" + string.Join("; ", result.Warnings) + ")";
            if (undoHint && result.Edit != null) note += ". Press Ctrl+Z to undo.";
            ShowToast(note);
            PostCanvasEditResult(true, result.Summary, result.NodeId, _pendingCanvasSelect);
            _pendingCanvasSelect = null;
            _logger.LogInformation($"Canvas edit: {LogSanitizer.Sanitize(result.Summary, 120)}");
        }

        /// <summary>
        /// Applies <paramref name="edit"/> to the editor as one selection replacement (one undo step),
        /// after checking the affected lines still read as they did when the edit was computed.
        /// Shared by the Diagram Inspector and Canvas Edit.
        /// </summary>
        private bool TryApplySourceEdit(SourceEdit edit, out string? error)
        {
            error = null;
            var lines = CodeEditor.Lines.ToList();
            if (!MermaidSourceEditService.MatchesExpected(lines, edit))
            {
                error = CanvasStaleEditMessage;
                return false;
            }

            var (start, length, replacement) = edit.GetReplacement(lines);
            CodeEditor.SetSelection(start, length);
            CodeEditor.SelectedText = replacement;
            _logger.LogInformation($"Source edit applied at line {edit.StartLine}");
            return true;
        }

        /// <summary>Moves the editor selection to the start of <paramref name="line"/> without taking focus from the preview.</summary>
        private void RevealSourceLine(int line)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try
                {
                    var text = string.Join("\n", CodeEditor.Lines);
                    CodeEditor.SetSelection(MermaidElementLocator.GetLineStartOffset(text, line), 0);
                    CodeEditor.ScrollLineToCenter(System.Math.Max(0, line - 1));
                }
                catch (Exception ex)
                {
                    _logger.LogDebug($"Canvas reveal failed: {ex.Message}");
                }
            });
        }

        private async void PostCanvasEditResult(bool ok, string message, string? nodeId = null, Dictionary<string, object?>? select = null)
        {
            try
            {
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return;
                var payload = new Dictionary<string, object?> { ["ok"] = ok, ["message"] = message };
                if (!string.IsNullOrEmpty(nodeId)) payload["nodeId"] = nodeId;
                // v2.0: optional selection to restore after the re-render (edge selections survive)
                if (ok && select != null) payload["select"] = select;
                await PreviewBrowser.ExecuteScriptAsync($"window.canvasEditResult && window.canvasEditResult({JsonSerializer.Serialize(payload)})");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Canvas result not posted: {ex.Message}");
            }
        }

        /// <summary>Ctrl+Z forwarded from the preview while Canvas Edit is on.</summary>
        private void CanvasUndo()
        {
            // v2.0 (C12): the per-tab canvas journal first; an empty journal falls back to the editor's own undo
            if (TryCanvasJournalStep(undo: true)) return;
            try
            {
                CodeEditor.Undo();
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Canvas undo failed: {ex.Message}");
                CodeEditor.Focus(FocusState.Programmatic);
                ShowToast("Press Ctrl+Z in the editor to undo");
            }
        }

        /// <summary>Ctrl+Y / Ctrl+Shift+Z forwarded from the preview while Canvas Edit is on.</summary>
        private void CanvasRedo()
        {
            if (TryCanvasJournalStep(undo: false)) return;
            try
            {
                CodeEditor.Redo();
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Canvas redo failed: {ex.Message}");
                CodeEditor.Focus(FocusState.Programmatic);
                ShowToast("Press Ctrl+Y in the editor to redo");
            }
        }

        #endregion
    }
}
