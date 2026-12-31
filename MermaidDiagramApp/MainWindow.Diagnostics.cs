// MainWindow.Diagnostics.cs
// Partial class for MainWindow containing click-to-jump Mermaid error diagnostics. When a diagram
// fails to render, the preview shows "Syntax error on line N — Click to jump to editor" and posts
// a 'diagramError' message; the status bar then shows a clickable "Mermaid error on line N".
// Clicking either one ('jumpToLine' from the preview) makes the editor visible (Preview Only →
// Split, leaving Focus Mode / full screen), scrolls to the line, selects it and focuses the
// editor. Line mapping lives in MermaidErrorDiagnosticParser.

using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Mermaid error diagnostics

        /// <summary>The error shown in the status bar (first error by document line of the latest render).</summary>
        private MermaidErrorDiagnostic? _activeDiagnostic;
        private long _activeDiagnosticRenderId;

        /// <summary>
        /// Handles 'diagramError' (record + status bar) and 'jumpToLine' (go to the line now).
        /// The editor position is recomputed from the current editor text and the diagram index;
        /// the page's own line (docLine) is only a fallback.
        /// </summary>
        private void HandleDiagramErrorMessage(WebMessage message, bool jumpToLine)
        {
            var diagnostic = BuildDiagnostic(message);
            if (diagnostic == null)
            {
                _logger.LogDebug("Diagram error without a usable position");
                return;
            }

            if (jumpToLine)
            {
                JumpToDiagnostic(diagnostic);
                return;
            }

            var renderId = message.GetInt64("renderId") ?? 0;
            if (renderId > 0 && renderId < _renderTracker.LatestRenderId)
            {
                return; // error from a superseded render
            }

            // Several broken diagrams: keep pointing at the first one in the document
            if (_activeDiagnostic != null && _activeDiagnosticRenderId == renderId
                && _activeDiagnostic.DocumentLine <= diagnostic.DocumentLine)
            {
                return;
            }

            _activeDiagnostic = diagnostic;
            _activeDiagnosticRenderId = renderId;
            _logger.LogDebug($"Mermaid diagram {diagnostic.DiagramIndex} error at document line {diagnostic.DocumentLine}");
            UpdateDiagnosticIndicator();
        }

        private MermaidErrorDiagnostic? BuildDiagnostic(WebMessage message)
        {
            var diagramIndex = message.GetInt32("diagramIndex") ?? 0;
            var error = message.GetString("error");
            var fenceLine = message.GetInt32("fenceLine") ?? 0;

            // A whole-document diagram (.mmd, or text rendered in Mermaid mode) has no fence
            var isStandalone = _currentContentType == ContentType.Mermaid || fenceLine <= 0;
            var diagnostic = MermaidErrorDiagnosticParser.Diagnose(CodeEditor.Text, isStandalone, diagramIndex, error, fenceLine);
            if (diagnostic != null) return diagnostic;

            var docLine = message.GetInt32("docLine") ?? 0;
            return docLine > 0
                ? new MermaidErrorDiagnostic(diagramIndex, message.GetInt32("line"), message.GetInt32("column"), docLine,
                    string.IsNullOrWhiteSpace(error) ? "Mermaid syntax error" : error!)
                : null;
        }

        /// <summary>A successful render (or a newer one) clears errors reported for older renders.</summary>
        private void ClearDiagnosticsFromOlderRenders(long completedRenderId)
        {
            if (_activeDiagnostic != null && _activeDiagnosticRenderId != completedRenderId)
            {
                ClearDiagnostics();
            }
        }

        private void ClearDiagnostics()
        {
            _activeDiagnostic = null;
            _activeDiagnosticRenderId = 0;
            UpdateDiagnosticIndicator();
        }

        private void UpdateDiagnosticIndicator()
        {
            var diagnostic = _activeDiagnostic;

            // v1.7 "Fix with AI" next to the indicator: only with an error and AiCopilot.ShowFixButton on
            StatusFixWithAiButton.Visibility = _activeDiagnostic != null && IsAiFixButtonEnabled() ? Visibility.Visible : Visibility.Collapsed;

            if (diagnostic == null)
            {
                DiagnosticIndicatorButton.Visibility = Visibility.Collapsed;
                return;
            }

            DiagnosticIndicatorText.Text = diagnostic.StatusText;
            ToolTipService.SetToolTip(DiagnosticIndicatorButton, $"{diagnostic.Summary}\nClick to jump to line {diagnostic.DocumentLine}");
            DiagnosticIndicatorButton.Visibility = Visibility.Visible;
        }

        private void DiagnosticIndicator_Click(object sender, RoutedEventArgs e)
        {
            if (_activeDiagnostic != null)
            {
                JumpToDiagnostic(_activeDiagnostic);
            }
        }

        private void JumpToDiagnostic(MermaidErrorDiagnostic diagnostic)
        {
            _logger.LogInformation($"Jumping to Mermaid error at line {diagnostic.DocumentLine}");
            JumpToEditorLine(diagnostic.DocumentLine);
        }

        /// <summary>
        /// Shows the editor if needed (Preview Only → Split; Split / Editor Only are kept; Focus Mode
        /// and full screen are left), then scrolls to, selects and focuses the 1-based line once the
        /// layout has updated.
        /// </summary>
        private void JumpToEditorLine(int lineNumber)
        {
            try
            {
                EnsureEditorVisible();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Could not show the editor: {ex.Message}");
            }

            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => RevealAndHighlightEditorLine(lineNumber));
        }

        private void EnsureEditorVisible()
        {
            if (_focusMode.IsActive)
            {
                ExitFocusMode();
            }
            if (_isFullScreen)
            {
                ToggleFullScreen_Click(this, new RoutedEventArgs());
            }
            if (_panelLayout.Mode == PanelLayoutMode.PreviewOnly)
            {
                SetPanelLayoutMode(PanelLayoutMode.Split);
            }
        }

        /// <summary>
        /// Moves the caret to a 1-based line, selects the whole line, centers it and focuses the editor.
        /// </summary>
        private void RevealAndHighlightEditorLine(int lineNumber)
        {
            try
            {
                var lineCount = CodeEditor.NumberOfLines;
                if (lineCount <= 0) return;

                var lineIndex = System.Math.Clamp(lineNumber - 1, 0, lineCount - 1);
                CodeEditor.GoToLine(lineIndex);
                CodeEditor.SelectLine(lineIndex);
                CodeEditor.ScrollLineToCenter(lineIndex);
                CodeEditor.Focus(FocusState.Programmatic);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to reveal editor line {lineNumber}: {ex.Message}", ex);
            }
        }

        #endregion
    }
}
