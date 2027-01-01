// MainWindow.FocusMode.cs
// Partial class for MainWindow containing Focus Mode (F11, View menu; v1.5 Presentation Mode reuses it): the
// window goes full screen and the menu bar, toolbar, tab bar, sidebar and status bar are hidden
// so the rendered document fills the screen. F11 or Esc (when no dialog, overlay or Find bar is
// open) restores the exact prior window presenter, chrome and panel layout. The state machine
// lives in FocusModeController; the saved view layout (settings.json) is never touched, because
// the panel layout state and sidebar toggle keep their values while Focus Mode only overrides
// what is shown.

using System;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Focus / Presentation Mode

        private static readonly TimeSpan FocusModeHintDuration = TimeSpan.FromSeconds(2.5);

        private readonly FocusModeController _focusMode = new();
        private DispatcherTimer? _focusModeHintTimer;

        /// <summary>The window presenter before Focus Mode (re-applied as is, so a maximized window stays maximized).</summary>
        private AppWindowPresenter? _focusModePriorPresenter;
        private OverlappedPresenterState? _focusModePriorOverlappedState;

        private void FocusMode_Click(object sender, RoutedEventArgs e) => ToggleFocusMode();

        private void ToggleFocusMode()
        {
            if (_focusMode.IsActive)
            {
                ExitFocusMode();
            }
            else
            {
                EnterFocusMode();
            }
        }

        /// <summary>
        /// F11 without modifiers toggles Focus Mode (also while the menu bar is hidden). Since v1.5
        /// F5 is Presentation Mode (MainWindow.Presentation.cs), no longer a Focus Mode alias.
        /// </summary>
        private bool TryHandleFocusModeKey(KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.F11) return false;
            if (IsKeyDown(VirtualKey.Control) || IsKeyDown(VirtualKey.Shift) || IsKeyDown(VirtualKey.Menu)) return false;
            if (IsContentDialogOpen()) return false;

            ToggleFocusMode();
            return true;
        }

        /// <summary>
        /// Esc leaves Focus Mode unless something Esc should close first is open (a dialog or
        /// flyout, Quick Open / Search, the Find bar). Returns true if Focus Mode was exited.
        /// </summary>
        private bool TryExitFocusModeOnEscape()
        {
            if (!_focusMode.ShouldExitOnEscape(IsModalUiOpen(), IsFindBarOpen)) return false;

            ExitFocusMode();
            return true;
        }

        private bool IsModalUiOpen()
        {
            if (IsCommandOverlayOpen) return true;

            var xamlRoot = Content?.XamlRoot;
            return xamlRoot != null
                && Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot).Count > 0;
        }

        private void EnterFocusMode()
        {
            if (_focusMode.IsActive) return;

            try
            {
                // The windowed full-screen preview (Ctrl+F11) gives its layout back first
                if (_isFullScreen)
                {
                    ToggleFullScreen_Click(this, new RoutedEventArgs());
                }
                CloseCommandOverlay();

                // The zoom panel pins the editor to a pixel width; close it so the split widths stay real
                if (ZoomPanelBorder.Visibility == Visibility.Visible)
                {
                    _zoomPanelService.Close();
                    HideZoomPanel();
                }

                var appWindow = GetAppWindowForCurrentWindow();
                var focused = _focusMode.Enter(CaptureFocusModeLayout(appWindow));
                if (focused == null) return;

                _focusModePriorPresenter = appWindow.Presenter;
                _focusModePriorOverlappedState = (appWindow.Presenter as OverlappedPresenter)?.State;

                CapturePanelSplitWidths();
                _isPresentationMode = true;

                ApplyFocusModeChrome(focused);
                ShowOnlyPreviewColumn();
                UpdateOutlineVisibility();
                ApplyAiCopilotLayout(); // hides the AI Copilot panel; restored on exit
                ApplyToolDrawerLayout(); // v1.8: hides the Tool Drawer; restored on exit
                SetPresenter(appWindow, focused.PresenterKind, null);

                CatchUpDeferredPreview();
                PreviewBrowser.Focus(FocusState.Programmatic);
                ShowFocusModeHint(FocusModeController.EnterHint);
                _logger.LogInformation("Entered Focus Mode");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to enter Focus Mode: {ex.Message}", ex);
                ExitFocusMode();
            }
        }

        private void ExitFocusMode()
        {
            // Presentation Mode runs on top of Focus Mode: its slides close with it
            StopPresentationForFocusModeExit();
            StopWalkthroughForFocusModeExit(); // v2.0

            var prior = _focusMode.Exit();
            if (prior == null) return;

            try
            {
                _isPresentationMode = false;
                HideFocusModeHint();

                SetPresenter(GetAppWindowForCurrentWindow(), FocusModeController.GetRestorePresenter(prior), _focusModePriorPresenter);
                if (_focusModePriorOverlappedState == OverlappedPresenterState.Maximized
                    && GetAppWindowForCurrentWindow().Presenter is OverlappedPresenter overlapped
                    && overlapped.State != OverlappedPresenterState.Maximized)
                {
                    overlapped.Maximize();
                }

                ApplyFocusModeChrome(prior);

                // Panel mode and sidebar can't change while Focus Mode is on; put them back exactly anyway
                if (_panelLayout.Mode != prior.PanelMode)
                {
                    _panelLayout.Restore(prior.PanelMode, _panelLayout.SplitEditorWidth, _panelLayout.SplitPreviewWidth);
                }
                UpdateBuilderVisibility();
                ApplyPanelLayout();
                ApplyAiCopilotLayout(); // the AI Copilot panel comes back when it was open
                ApplyToolDrawerLayout(); // v1.8: the Tool Drawer comes back when it was open

                if (_isOutlineOpen != prior.IsSidebarOpen)
                {
                    SetOutlineOpen(prior.IsSidebarOpen);
                }
                UpdateOutlineVisibility();

                if (_panelLayout.IsEditorVisible && !_isBuilderVisible)
                {
                    CodeEditor.Focus(FocusState.Programmatic);
                }
                _logger.LogInformation("Exited Focus Mode");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to restore the layout after Focus Mode: {ex.Message}", ex);
            }
            finally
            {
                _focusModePriorPresenter = null;
                _focusModePriorOverlappedState = null;
            }
        }

        /// <summary>
        /// Leaves Focus Mode before the window closes so the saved window size/position is the
        /// normal window, not the full-screen one.
        /// </summary>
        private void ExitFocusModeBeforeClose()
        {
            if (!_focusMode.IsActive) return;
            try
            {
                ExitFocusMode();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Could not leave Focus Mode before closing: {ex.Message}");
            }
        }

        private FocusModeLayout CaptureFocusModeLayout(AppWindow appWindow) => new(
            appWindow.Presenter?.Kind ?? AppWindowPresenterKind.Overlapped,
            MainMenuBar.Visibility == Visibility.Visible,
            ToolbarPanel.Visibility == Visibility.Visible,
            TabBarGrid.Visibility == Visibility.Visible,
            _isOutlineOpen,
            _panelLayout.Mode,
            StatusBar.Visibility == Visibility.Visible);

        private void ApplyFocusModeChrome(FocusModeLayout layout)
        {
            MainMenuBar.Visibility = ToVisibility(layout.IsMenuBarVisible);
            ToolbarPanel.Visibility = ToVisibility(layout.IsToolbarVisible);
            TabBarGrid.Visibility = ToVisibility(layout.IsTabStripVisible);
            StatusBar.Visibility = ToVisibility(layout.IsStatusBarVisible);
        }

        private static Visibility ToVisibility(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

        private void SetPresenter(AppWindow appWindow, AppWindowPresenterKind kind, AppWindowPresenter? presenter)
        {
            if (presenter != null && presenter.Kind == kind)
            {
                try
                {
                    appWindow.SetPresenter(presenter);
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogDebug($"Could not re-apply the previous presenter, using a new {kind} one: {ex.Message}");
                }
            }

            try
            {
                if (appWindow.Presenter?.Kind != kind)
                {
                    appWindow.SetPresenter(kind);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Could not switch the window presenter to {kind}: {ex.Message}");
            }
        }

        /// <summary>
        /// Shows a short, non-interactive note over the preview (the status bar is hidden in Focus Mode).
        /// </summary>
        private void ShowFocusModeHint(string message)
        {
            FocusModeHintText.Text = message;
            FocusModeHint.Visibility = Visibility.Visible;

            if (_focusModeHintTimer == null)
            {
                _focusModeHintTimer = new DispatcherTimer { Interval = FocusModeHintDuration };
                _focusModeHintTimer.Tick += FocusModeHintTimer_Tick;
            }
            _focusModeHintTimer.Stop();
            _focusModeHintTimer.Start();
        }

        private void FocusModeHintTimer_Tick(object? sender, object e) => HideFocusModeHint();

        private void HideFocusModeHint()
        {
            _focusModeHintTimer?.Stop();
            FocusModeHint.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// Brief, non-blocking note: the status bar, or the overlay hint while Focus Mode hides it.
        /// </summary>
        private void ShowToast(string message)
        {
            if (_focusMode.IsActive)
            {
                ShowFocusModeHint(message);
            }
            else
            {
                ShowStatusNote(message);
            }
        }

        private void CleanupFocusMode()
        {
            if (_focusModeHintTimer != null)
            {
                _focusModeHintTimer.Stop();
                _focusModeHintTimer.Tick -= FocusModeHintTimer_Tick;
            }
        }

        #endregion
    }
}
