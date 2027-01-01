// MainWindow.Presentation.cs
// Partial class for MainWindow containing Presentation Mode (F5 from slide 1, Shift+F5 from the
// slide containing the caret, View menu): the active document is split into slides (SlideSplitter:
// --- separators, else one slide per Mermaid diagram with its heading, else H1/H2, else one slide)
// and shown full screen by the preview page (window.enterPresentation) on top of Focus Mode, which
// supplies the chrome hiding and the exact restore. Slide keys are handled in the page; the window
// mirrors them (TryHandlePresentationKey) for when focus is outside the WebView. Esc (page:
// presentationExit, window: TryExitPresentationOnEscape) leaves Presentation Mode before Focus Mode,
// and the editor then jumps to the last slide shown. State lives in PresentationModeController.

using System;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Presentation Mode (F5)

        private const string PresentationHint = "Presentation · ← → to navigate · Esc to exit";

        /// <summary>A page state message older than this after a start belongs to the previous presentation.</summary>
        private static readonly TimeSpan StaleStateWindow = TimeSpan.FromSeconds(1);

        private readonly PresentationModeController _presentation = new();
        private long _presentationStartedTicks;

        private void PresentFromCurrentSlide_Click(object sender, RoutedEventArgs e) => TogglePresentationMode(true);

        /// <summary>
        /// Starts Presentation Mode (from slide 1, or with <paramref name="fromCurrent"/> from the slide
        /// containing the caret line), or stops it when it is running.
        /// </summary>
        private void TogglePresentationMode(bool fromCurrent)
        {
            if (_presentation.IsActive)
            {
                StopPresentation();
            }
            else
            {
                StartPresentation(fromCurrent);
            }
        }

        private async void StartPresentation(bool fromCurrent)
        {
            try
            {
                if (_presentation.IsActive || IsContentDialogOpen()) return;
                if (_walkthrough.IsActive) StopWalkthrough(); // v2.0: one full-screen mode at a time
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null)
                {
                    ShowToast("The preview is still loading. Try again in a moment.");
                    return;
                }
                if (_isBuilderVisible)
                {
                    ShowToast("Presentation Mode is unavailable in Diagram Builder");
                    return;
                }

                SyncEditorToActiveTab();
                var deck = SlideSplitter.Split(CodeEditor.Text, _currentContentType);
                if (deck.IsEmpty)
                {
                    ShowToast("There is nothing to present: the document is empty.");
                    return;
                }

                var caretLine = System.Math.Max(0, CodeEditor.CurrentLineIndex) + 1;
                var startIndex = fromCurrent ? SlideSplitter.FindSlideForLine(deck, caretLine) : 0;

                // Focus Mode hides the chrome and goes full screen; it is restored exactly on exit
                var focusAlreadyActive = _focusMode.IsActive;
                if (!focusAlreadyActive)
                {
                    EnterFocusMode();
                    if (!_focusMode.IsActive) return;
                }
                if (!_presentation.Start(deck, startIndex, focusAlreadyActive)) return;
                ApplyAiCopilotLayout(); // the AI Copilot panel stays hidden while presenting
                ApplyToolDrawerLayout(); // v1.8: the Tool Drawer hides while presenting
                SetDrillChromeVisible(false); // v1.8: no breadcrumb bar / drill badges in a presentation
                _presentationStartedTicks = Environment.TickCount64;

                DiagramInspectorFlyout.Hide();
                var theme = PreviewTheme == ThemeMode.Light ? "light" : "dark";
                var preset = CurrentPreviewThemeConfig;
                var payload = PresentationModeController.BuildEnterPayloadJson(
                    deck, startIndex, theme, _tabService.ActiveTab?.FilePath, preset.IsDefaultTheme ? null : preset);

                await PreviewBrowser.ExecuteScriptAsync($"window.enterPresentation && window.enterPresentation({payload})");
                PreviewBrowser.Focus(FocusState.Programmatic);
                ShowFocusModeHint(PresentationHint);
                _logger.LogInformation($"Presentation started: {deck.Count} slide(s) ({deck.Mode}), from slide {startIndex + 1}");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to start Presentation Mode: {ex.Message}", ex);
                StopPresentation();
            }
        }

        /// <summary>
        /// Leaves Presentation Mode: the page tears the slides down, Focus Mode is left when it was
        /// entered for the presentation, and the editor jumps to the last slide shown.
        /// </summary>
        private void StopPresentation()
        {
            if (!_presentation.IsActive) return;

            var (exitFocusMode, jumpLine) = _presentation.Stop();
            _ = ExitPagePresentationAsync();
            HideFocusModeHint();

            if (exitFocusMode && _focusMode.IsActive)
            {
                ExitFocusMode();
            }
            if (jumpLine is > 0 && !_focusMode.IsActive)
            {
                JumpToEditorLine(jumpLine.Value);
            }
            ApplyAiCopilotLayout(); // restores the AI Copilot panel unless Focus Mode still hides it
            ApplyToolDrawerLayout(); // v1.8: restores the Tool Drawer unless Focus Mode still hides it
            SetDrillChromeVisible(true);
            _logger.LogInformation("Presentation stopped");
        }

        private async System.Threading.Tasks.Task ExitPagePresentationAsync()
        {
            try
            {
                if (PreviewBrowser?.CoreWebView2 == null) return;
                await PreviewBrowser.ExecuteScriptAsync("window.exitPresentation && window.exitPresentation()");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"exitPresentation failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Esc while presenting (focus outside the page): exits Presentation Mode unless a dialog,
        /// flyout or overlay should take Esc first. Returns true if it exited.
        /// </summary>
        private bool TryExitPresentationOnEscape()
        {
            if (!_presentation.IsActive || IsModalUiOpen()) return false;
            StopPresentation();
            return true;
        }

        /// <summary>
        /// F5 / Shift+F5 (Ctrl+F5 stays Refresh Preview), and while presenting the slide keys:
        /// → ↓ PgDn Space Enter next, ← ↑ PgUp Shift+Space Backspace previous, Home / End first / last.
        /// </summary>
        private bool TryHandlePresentationKey(KeyRoutedEventArgs e)
        {
            var ctrl = IsKeyDown(VirtualKey.Control);
            var alt = IsKeyDown(VirtualKey.Menu);
            var shift = IsKeyDown(VirtualKey.Shift);

            if (e.Key == VirtualKey.F5)
            {
                if (ctrl || alt || IsContentDialogOpen()) return false;
                TogglePresentationMode(fromCurrent: shift && !_presentation.IsActive);
                return true;
            }

            if (!_presentation.IsActive || ctrl || alt || IsContentDialogOpen()) return false;

            switch (e.Key)
            {
                case VirtualKey.Right:
                case VirtualKey.Down:
                case VirtualKey.PageDown:
                case VirtualKey.Enter:
                    PresentationStep(1);
                    return true;
                case VirtualKey.Space:
                    PresentationStep(shift ? -1 : 1);
                    return true;
                case VirtualKey.Left:
                case VirtualKey.Up:
                case VirtualKey.PageUp:
                case VirtualKey.Back:
                    PresentationStep(-1);
                    return true;
                case VirtualKey.Home:
                    PresentationGoTo(0);
                    return true;
                case VirtualKey.End:
                    PresentationGoTo(_presentation.Total - 1);
                    return true;
                default:
                    return false;
            }
        }

        private void PresentationStep(int delta) => PresentationGoTo(_presentation.Index + delta);

        private async void PresentationGoTo(int index)
        {
            try
            {
                if (!_presentation.GoTo(index)) return;
                if (PreviewBrowser?.CoreWebView2 == null) return;
                await PreviewBrowser.ExecuteScriptAsync($"window.presentationGoTo && window.presentationGoTo({_presentation.Index})");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Slide navigation failed: {ex.Message}");
            }
        }

        /// <summary>presentationState from the page: every slide change (and active:false on teardown).</summary>
        private void HandlePresentationStateMessage(WebMessage message)
        {
            if (!_presentation.IsActive) return;
            if (!message.GetBoolean("active", defaultValue: true))
            {
                // A quick F5, F5: the previous presentation's teardown message can arrive after the restart
                if (Environment.TickCount64 - _presentationStartedTicks < StaleStateWindow.TotalMilliseconds) return;

                // The page left the presentation by itself (e.g. a reload): follow it
                StopPresentation();
                return;
            }

            // v2.0 fragments: step/stepTotal only arrive for slides with walkthrough steps
            var fragment = WalkthroughWebMessages.ReadPresentationStep(message);
            _presentation.OnStateMessage(
                message.GetInt32("index") ?? 0,
                message.GetInt32("total") ?? _presentation.Total,
                message.GetInt32("startLine") ?? 0,
                fragment?.Step,
                fragment?.StepTotal);
        }

        /// <summary>
        /// The active document was reloaded from disk while presenting: the deck is rebuilt from the
        /// new text and re-sent, keeping the current slide (clamped).
        /// </summary>
        private async System.Threading.Tasks.Task ResendPresentationDeckAsync()
        {
            try
            {
                if (!_presentation.IsActive || PreviewBrowser?.CoreWebView2 == null) return;
                var deck = SlideSplitter.Split(CodeEditor.Text, _currentContentType);
                if (deck.IsEmpty) return;

                var index = System.Math.Clamp(_presentation.Index, 0, deck.Count - 1);
                var focusWasActive = !_presentation.EnteredFocusMode;
                _presentation.Stop();
                _presentation.Start(deck, index, focusWasActive);
                _presentationStartedTicks = Environment.TickCount64;

                var theme = PreviewTheme == ThemeMode.Light ? "light" : "dark";
                var preset = CurrentPreviewThemeConfig;
                var payload = PresentationModeController.BuildEnterPayloadJson(
                    deck, index, theme, _tabService.ActiveTab?.FilePath, preset.IsDefaultTheme ? null : preset);
                await PreviewBrowser.ExecuteScriptAsync($"window.enterPresentation && window.enterPresentation({payload})");
                _logger.LogInformation($"Presentation deck re-sent after a reload: {deck.Count} slide(s), slide {index + 1}");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Presentation deck not re-sent: {ex.Message}");
            }
        }

        /// <summary>Focus Mode is leaving (F11, closing): the slides go too, without a second Focus Mode exit.</summary>
        private void StopPresentationForFocusModeExit()
        {
            if (!_presentation.IsActive) return;
            _presentation.Stop();
            _ = ExitPagePresentationAsync();
            _logger.LogInformation("Presentation stopped with Focus Mode");
        }

        #endregion
    }
}
