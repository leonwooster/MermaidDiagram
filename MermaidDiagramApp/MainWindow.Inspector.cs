// MainWindow.Inspector.cs
// Partial class for MainWindow containing the click-to-jump Diagram Inspector (View > Click to
// Inspect Diagram Elements, on by default, saved as Preview.ClickToInspect). Clicking a node,
// subgraph, participant / actor, state or class in the preview or the pan/zoom lightbox posts
// diagramElementClick: the element is re-resolved against the current editor text
// (MermaidElementLocator), the editor jumps to it and selects its label, the page outlines it, and
// DiagramInspectorFlyout opens at the element to rename it or set its click link. Edits come from
// MermaidSourceEditService and are applied as one SetSelection + SelectedText replacement (one undo
// step), refused when the source changed since the click.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.System;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Diagram Inspector

        private const string SourceChangedMessage = "The source changed. Click the element again.";

        private readonly InspectorSettingsService _inspectorSettings = ResolveAppService<InspectorSettingsService>() ?? new InspectorSettingsService();
        private bool _isClickToInspectEnabled = InspectorSettingsService.DefaultClickToInspect;

        /// <summary>The element the popover edits (resolved against the editor text at click time).</summary>
        private ElementLocation? _inspectorLocation;
        private int _inspectorDiagramIndex;
        private string _inspectorInitialLabel = string.Empty;
        private string _inspectorInitialLink = string.Empty;
        private string _inspectorInitialTooltip = string.Empty;
        private bool _isPopulatingInspector;

        private void InitializeInspector()
        {
            _isClickToInspectEnabled = _inspectorSettings.LoadClickToInspect();
            ClickToInspectMenuItem.IsChecked = _isClickToInspectEnabled;
        }

        /// <summary>View > Click to Inspect Diagram Elements. Off restores the v1.4 click behaviour exactly.</summary>
        private async void ClickToInspectMenuItem_Click(object sender, RoutedEventArgs e)
        {
            _isClickToInspectEnabled = ClickToInspectMenuItem.IsChecked;
            _inspectorSettings.SaveClickToInspect(_isClickToInspectEnabled);
            if (!_isClickToInspectEnabled) DiagramInspectorFlyout.Hide();

            try
            {
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return;
                await PreviewBrowser.ExecuteScriptAsync($"window.setClickToInspect && window.setClickToInspect({(_isClickToInspectEnabled ? "true" : "false")})");
                if (!_isClickToInspectEnabled)
                {
                    await PreviewBrowser.ExecuteScriptAsync("window.clearInspectedElement && window.clearInspectedElement()");
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Click to Inspect not pushed to the preview: {ex.Message}");
            }
        }

        /// <summary>
        /// diagramElementClick from the main preview (normal view or lightbox). Ignored when Click to
        /// Inspect is off, while presenting, or when it belongs to another tab's render.
        /// </summary>
        private void HandleDiagramElementClick(WebMessage message)
        {
            try
            {
                if (!_isClickToInspectEnabled || _presentation.IsActive || _walkthrough.IsActive || _isClosed) return;

                var docId = message.GetString("docId", 64);
                var active = _tabService.ActiveTab;
                if (active == null) return;
                if (!string.IsNullOrEmpty(docId) && !string.Equals(docId, active.Id.ToString("N"), StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogDebug("Inspector click for another document ignored");
                    return;
                }

                var diagramIndex = message.GetInt32("diagramIndex") ?? 0;
                var id = message.GetString("elementId", 500) ?? string.Empty;
                var kind = message.GetString("kind", 32) ?? string.Empty;
                var fallbackLine = message.GetInt32("line") ?? 0;
                if (string.IsNullOrEmpty(id)) return;

                var text = string.Join("\n", CodeEditor.Lines);
                var location = MermaidElementLocator.Locate(text, IsMarkdownContent(_currentContentType), diagramIndex, id, kind)
                    ?? MermaidElementLocator.Locate(text, diagramIndex, id, kind);
                _logger.LogDebug($"Inspector: {LogSanitizer.Sanitize(kind, 32)} '{LogSanitizer.Sanitize(id, 80)}' in diagram {diagramIndex}");

                // 1–2. Jump the editor and select the label (the preview may lag behind edits: re-resolved above)
                var line = location?.Line ?? fallbackLine;
                if (line > 0)
                {
                    RevealInspectedElement(line, location, text, showEditor: false);
                }

                // 3. Accent outline in the page
                _ = HighlightInspectedElementAsync(diagramIndex, id);

                // 4. The popover at the element, after the editor selection (queued at the same low
                // priority, so the editor's focus call runs first and the popover keeps the focus)
                if (location != null)
                {
                    var anchor = message.GetRect("anchor");
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                        () => ShowInspectorFlyout(location, diagramIndex, anchor));
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Diagram Inspector failed: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Scrolls to the line and selects the label span (or the id token for implicit elements).
        /// A preview click (<paramref name="showEditor"/> false) never changes the layout: with the
        /// editor hidden (Preview Only, Focus Mode) only the selection moves, so the popover anchor
        /// stays valid. Go to source (true) shows the editor and focuses it.
        /// </summary>
        private void RevealInspectedElement(int line, ElementLocation? location, string text, bool showEditor)
        {
            if (showEditor || (_panelLayout.IsEditorVisible && !_focusMode.IsActive && !_isBuilderVisible))
            {
                JumpToEditorLine(line);
            }

            if (location == null) return;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try
                {
                    var lineStart = MermaidElementLocator.GetLineStartOffset(text, location.Line);
                    if (location.LabelLength > 0)
                    {
                        CodeEditor.SetSelection(lineStart + location.LabelStart, location.LabelLength);
                    }
                    else if (location.IdStart >= 0)
                    {
                        CodeEditor.SetSelection(lineStart + location.IdStart, location.Id.Length);
                    }
                    CodeEditor.ScrollLineToCenter(System.Math.Max(0, location.Line - 1));
                }
                catch (Exception ex)
                {
                    _logger.LogDebug($"Inspector selection failed: {ex.Message}");
                }
            });
        }

        private async System.Threading.Tasks.Task HighlightInspectedElementAsync(int diagramIndex, string id)
        {
            try
            {
                if (PreviewBrowser?.CoreWebView2 == null) return;
                await PreviewBrowser.ExecuteScriptAsync(
                    $"window.highlightInspectedElement && window.highlightInspectedElement({diagramIndex}, {JsonSerializer.Serialize(id)})");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Inspector highlight failed: {ex.Message}");
            }
        }

        private void ShowInspectorFlyout(ElementLocation location, int diagramIndex, InspectAnchor? anchor)
        {
            _inspectorLocation = location;
            _inspectorDiagramIndex = diagramIndex;

            _isPopulatingInspector = true;
            try
            {
                var kindName = DescribeInspectorKind(location.Kind);
                InspectorKindIcon.Glyph = location.Kind switch
                {
                    "subgraph" => "",
                    "participant" or "actor" => "",
                    "state" => "",
                    "class" => "",
                    _ => ""
                };
                InspectorTitleText.Text = $"{kindName} · {location.Id}";
                InspectorLineButton.Content = $"Line {location.Line}";

                _inspectorInitialLabel = location.Label ?? string.Empty;
                InspectorLabelTextBox.Text = _inspectorInitialLabel;

                var supportsLinks = MermaidSourceEditService.SupportsLinks(location.DiagramType) && location.Kind is "node" or "class";
                InspectorLinkPanel.Visibility = supportsLinks ? Visibility.Visible : Visibility.Collapsed;
                InspectorLinkUnsupportedText.Visibility = supportsLinks ? Visibility.Collapsed : Visibility.Visible;
                var (link, tooltip) = supportsLinks ? FindExistingClickLink(location) : (string.Empty, string.Empty);
                _inspectorInitialLink = link;
                _inspectorInitialTooltip = tooltip;
                InspectorLinkTextBox.Text = link;
                InspectorLinkTooltipTextBox.Text = tooltip;

                // Canvas quick actions: flowchart nodes only, regardless of Canvas Edit mode
                InspectorCanvasActionsPanel.Visibility = location.Kind == "node" && location.DiagramType == "flowchart"
                    ? Visibility.Visible
                    : Visibility.Collapsed;

                // v1.8 (C19): Drill In / Create & Link for link-capable nodes, Style… for flowchart nodes and subgraphs
                UpdateInspectorV180Actions(location, diagramIndex, supportsLinks);

                InspectorErrorText.Text = string.Empty;
                InspectorErrorText.Visibility = Visibility.Collapsed;
                InspectorApplyButton.IsEnabled = false;
            }
            finally
            {
                _isPopulatingInspector = false;
            }

            // Bottom centre of the element, in preview DIPs; out of bounds → top centre of the preview
            var width = PreviewBrowser.ActualWidth;
            var height = PreviewBrowser.ActualHeight;
            var position = new Point(width / 2, 8);
            if (anchor != null)
            {
                var x = anchor.X + anchor.Width / 2;
                var y = anchor.Y + anchor.Height;
                if (double.IsFinite(x) && double.IsFinite(y) && x >= 0 && y >= 0 && x <= width && y <= height)
                {
                    position = new Point(x, y);
                }
            }

            DiagramInspectorFlyout.ShowAt(PreviewBrowser, new FlyoutShowOptions
            {
                Position = position,
                Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
                ShowMode = FlyoutShowMode.Standard
            });

            // v1.8: a visible Style tab follows the inspected element (MainWindow.StyleInspector.cs)
            FollowInspectedElementForStyle(location, diagramIndex);
        }

        /// <summary>
        /// Shows InspectorV180ActionsPanel: "Drill In" when the node has a resolvable sub-diagram link,
        /// "Create &amp; Link Sub-Diagram…" for flowchart / class nodes, "Style…" for flowchart nodes and
        /// subgraphs (the handlers live in MainWindow.SubDiagrams.cs / MainWindow.StyleInspector.cs).
        /// </summary>
        private void UpdateInspectorV180Actions(ElementLocation location, int diagramIndex, bool supportsLinks)
        {
            try
            {
                var canStyle = location.DiagramType == "flowchart" && location.Kind is "node" or "subgraph";
                InspectorDrillInButton.Visibility = supportsLinks && HasResolvableSubDiagramLink(diagramIndex, location.Id)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                InspectorCreateLinkButton.Visibility = supportsLinks ? Visibility.Visible : Visibility.Collapsed;
                InspectorStyleButton.Visibility = canStyle ? Visibility.Visible : Visibility.Collapsed;
                InspectorV180ActionsPanel.Visibility = supportsLinks || canStyle ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Inspector v1.8 actions not updated: {ex.Message}");
                InspectorV180ActionsPanel.Visibility = Visibility.Collapsed;
            }
        }

        private static string DescribeInspectorKind(string? kind) => kind switch
        {
            "subgraph" => "Subgraph",
            "participant" => "Participant",
            "actor" => "Actor",
            "state" => "State",
            "class" => "Class",
            _ => "Node"
        };

        /// <summary>The URL / tooltip of an existing <c>click id …</c> line in the element's diagram.</summary>
        private (string Link, string Tooltip) FindExistingClickLink(ElementLocation location)
        {
            try
            {
                var lines = CodeEditor.Lines.ToList();
                var pattern = new Regex(@"^\s*click\s+" + Regex.Escape(location.Id) + @"\s+(?:href\s+)?""([^""]*)""(?:\s+""([^""]*)"")?",
                    RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                for (var line = location.Block.ContentStartLine; line <= location.Block.ContentEndLine && line <= lines.Count; line++)
                {
                    var match = pattern.Match(lines[line - 1]);
                    if (match.Success)
                    {
                        return (match.Groups[1].Value, match.Groups[2].Success ? match.Groups[2].Value.Replace("#quot;", "\"", StringComparison.Ordinal) : string.Empty);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Existing click link not read: {ex.Message}");
            }
            return (string.Empty, string.Empty);
        }

        private void InspectorField_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingInspector) return;
            InspectorApplyButton.IsEnabled = HasInspectorChanges();
            InspectorErrorText.Visibility = Visibility.Collapsed;
        }

        private bool HasInspectorChanges() =>
            !string.Equals(InspectorLabelTextBox.Text, _inspectorInitialLabel, StringComparison.Ordinal)
            || (InspectorLinkPanel.Visibility == Visibility.Visible
                && (!string.Equals(InspectorLinkTextBox.Text?.Trim(), _inspectorInitialLink, StringComparison.Ordinal)
                    || !string.Equals(InspectorLinkTooltipTextBox.Text?.Trim(), _inspectorInitialTooltip, StringComparison.Ordinal)));

        /// <summary>Enter applies (Esc is handled by the flyout itself).</summary>
        private void InspectorTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            if (InspectorApplyButton.IsEnabled) ApplyInspectorChanges();
        }

        private void InspectorApply_Click(object sender, RoutedEventArgs e) => ApplyInspectorChanges();

        private void InspectorLineButton_Click(object sender, RoutedEventArgs e) => GoToInspectedSource();

        private void InspectorGoToSource_Click(object sender, RoutedEventArgs e) => GoToInspectedSource();

        /// <summary>Closes the popover and focuses the editor at the label.</summary>
        private void GoToInspectedSource()
        {
            DiagramInspectorFlyout.Hide();
            if (_inspectorLocation is not { } location) return;

            var text = string.Join("\n", CodeEditor.Lines);
            if (_focusMode.IsActive) ExitFocusMode();
            RevealInspectedElement(location.Line, location, text, showEditor: true);
        }

        private void DiagramInspectorFlyout_Closed(object sender, object e)
        {
            InspectorErrorText.Visibility = Visibility.Collapsed;
        }

        /// <summary>Applies the rename and / or link change; each edit is one undo step.</summary>
        private void ApplyInspectorChanges()
        {
            if (_inspectorLocation is not { } location) return;

            try
            {
                var labelChanged = !string.Equals(InspectorLabelTextBox.Text, _inspectorInitialLabel, StringComparison.Ordinal);
                var linkVisible = InspectorLinkPanel.Visibility == Visibility.Visible;
                var newLink = InspectorLinkTextBox.Text?.Trim() ?? string.Empty;
                var newTooltip = InspectorLinkTooltipTextBox.Text?.Trim() ?? string.Empty;
                var linkChanged = linkVisible
                    && (!string.Equals(newLink, _inspectorInitialLink, StringComparison.Ordinal)
                        || !string.Equals(newTooltip, _inspectorInitialTooltip, StringComparison.Ordinal));

                if (labelChanged)
                {
                    var text = string.Join("\n", CodeEditor.Lines);
                    if (!MermaidSourceEditService.TryRenameLabel(text, location, InspectorLabelTextBox.Text, out var edit, out var error) || edit == null)
                    {
                        ShowInspectorError(error ?? SourceChangedMessage);
                        return;
                    }
                    if (!ApplyInspectorEdit(edit)) return;
                    _inspectorInitialLabel = InspectorLabelTextBox.Text ?? string.Empty;
                }

                if (linkChanged)
                {
                    // Re-resolve after a rename: line numbers may have moved
                    var text = string.Join("\n", CodeEditor.Lines);
                    var current = MermaidElementLocator.Locate(text, IsMarkdownContent(_currentContentType), _inspectorDiagramIndex, location.Id, location.Kind) ?? location;
                    SourceEdit? edit;
                    string? error;
                    var ok = string.IsNullOrEmpty(newLink)
                        ? MermaidSourceEditService.TryRemoveClickLink(text, current.Block, current.Id, out edit, out error)
                        : MermaidSourceEditService.TrySetClickLink(text, current.Block, current.Id, newLink, newTooltip, out edit, out error);
                    if (!ok)
                    {
                        ShowInspectorError(error ?? SourceChangedMessage);
                        return;
                    }
                    if (edit != null && !ApplyInspectorEdit(edit)) return;
                    _inspectorInitialLink = newLink;
                    _inspectorInitialTooltip = newTooltip;
                }

                DiagramInspectorFlyout.Hide();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Inspector edit failed: {ex.Message}", ex);
                ShowInspectorError("The change could not be applied.");
            }
        }

        /// <summary>
        /// Applies <paramref name="edit"/> to the editor as one selection replacement (one undo step),
        /// after checking the affected lines still read as they did when the edit was computed.
        /// </summary>
        private bool ApplyInspectorEdit(SourceEdit edit)
        {
            if (!TryApplySourceEdit(edit, out _))
            {
                ShowInspectorError(SourceChangedMessage);
                return false;
            }

            _logger.LogInformation($"Inspector edit applied at line {edit.StartLine}");
            return true;
        }

        /// <summary>Quick action: change the flowchart node's shape (one undo step), then close the popover.</summary>
        private void InspectorShape_Click(object sender, RoutedEventArgs e)
        {
            if (_inspectorLocation is not { } location) return;
            if (!MermaidCanvasEditService.TryParseShape((sender as FrameworkElement)?.Tag as string, out var shape)) return;

            try
            {
                var text = string.Join("\n", CodeEditor.Lines);
                var result = MermaidCanvasEditService.ChangeNodeShape(text, _inspectorDiagramIndex, location.Id, shape, IsMarkdownContent(_currentContentType));
                ApplyInspectorCanvasResult(result);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Inspector shape change failed: {ex.Message}", ex);
                ShowInspectorError("The change could not be applied.");
            }
        }

        /// <summary>Quick action: delete the node and its edges (one undo step).</summary>
        private void InspectorDeleteNode_Click(object sender, RoutedEventArgs e)
        {
            if (_inspectorLocation is not { } location) return;

            try
            {
                var text = string.Join("\n", CodeEditor.Lines);
                var result = MermaidCanvasEditService.DeleteNode(text, _inspectorDiagramIndex, location.Id, IsMarkdownContent(_currentContentType));
                ApplyInspectorCanvasResult(result, undoHint: true);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Inspector delete failed: {ex.Message}", ex);
                ShowInspectorError("The change could not be applied.");
            }
        }

        /// <summary>Quick action: turns Canvas Edit on and starts Connect with this node as the source.</summary>
        private async void InspectorConnect_Click(object sender, RoutedEventArgs e)
        {
            if (_inspectorLocation is not { } location) return;
            DiagramInspectorFlyout.Hide();

            try
            {
                if (!_isCanvasEditEnabled) SetCanvasEdit(true);
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return;
                await PreviewBrowser.ExecuteScriptAsync(
                    $"window.canvasBeginConnect && window.canvasBeginConnect({_inspectorDiagramIndex}, {JsonSerializer.Serialize(location.Id)})");
                PreviewBrowser.Focus(FocusState.Programmatic);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Inspector connect failed: {ex.Message}");
            }
        }

        private void ApplyInspectorCanvasResult(CanvasEditResult result, bool undoHint = false)
        {
            if (!result.Success)
            {
                ShowInspectorError(result.ErrorMessage ?? SourceChangedMessage);
                return;
            }
            if (result.Edit != null && !ApplyInspectorEdit(result.Edit)) return;

            DiagramInspectorFlyout.Hide();
            ShowToast(undoHint && result.Edit != null ? result.Summary + ". Press Ctrl+Z to undo." : result.Summary);
        }

        private void ShowInspectorError(string message)
        {
            InspectorErrorText.Text = message;
            InspectorErrorText.Visibility = Visibility.Visible;
        }

        #endregion
    }
}
