// MainWindow.Theme.cs
// Partial class for MainWindow: the unified System / Light / Dark theme (View > Theme, toolbar
// toggle) applied to the whole window (root RequestedTheme → menu, tab bar, Outline, Find &
// Replace, status bar, dialogs), the title bar, the editor and the WebView2 preview; plus the
// persisted preview zoom and editor font size (Ctrl+= / Ctrl+- / Ctrl+0, Ctrl+wheel, View > Zoom).
// Persistence and the pure theme/zoom rules live in AppThemeService / EditorViewSettingsService.

using System;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.UI.ViewManagement;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Theme

        private enum ZoomTarget
        {
            Preview,
            Editor
        }

        private readonly AppThemeService _themeService = new();
        private readonly EditorViewSettingsService _editorViewSettingsService = new();
        private AppThemePreference _themePreference = AppThemePreference.System;
        private bool _isDarkTheme = true;

        /// <summary>Kept alive so ColorValuesChanged keeps firing (System theme follows Windows live).</summary>
        private UISettings? _uiSettings;

        /// <summary>Theme forced on the preview while exporting PDF/HTML (light palette); null otherwise.</summary>
        private ThemeMode? _previewThemeOverride;

        private double _previewZoom = EditorViewSettingsService.DefaultPreviewZoom;
        private double _editorFontSize = EditorViewSettingsService.DefaultEditorFontSize;
        private ZoomTarget _lastZoomTarget = ZoomTarget.Preview;
        private bool _isSettingEditorZoom;

        /// <summary>Theme passed to the renderer for the next render.</summary>
        private ThemeMode PreviewTheme => _previewThemeOverride ?? (_isDarkTheme ? ThemeMode.Dark : ThemeMode.Light);

        /// <summary>Effective WinUI theme for dialogs created in code (popups don't inherit the root theme).</summary>
        private ElementTheme DialogTheme => _isDarkTheme ? ElementTheme.Dark : ElementTheme.Light;

        /// <summary>Background behind the preview / exported diagrams for the current theme.</summary>
        private string PreviewBackgroundHex => AppThemeService.PreviewBackground(_isDarkTheme);

        /// <summary>
        /// Loads the saved theme, zoom and font size and applies them before the window is shown
        /// (no light flash before a dark preview, no font jump after a file opens).
        /// </summary>
        private void InitializeThemeAndZoom()
        {
            try
            {
                _themePreference = _themeService.Load();
                try
                {
                    _uiSettings = new UISettings();
                    _uiSettings.ColorValuesChanged += UiSettings_ColorValuesChanged;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning($"System theme notifications unavailable: {ex.Message}");
                    _uiSettings = null;
                }

                ApplyTheme(rerenderPreview: false);

                var viewSettings = _editorViewSettingsService.Load();
                _previewZoom = viewSettings.PreviewZoom;
                _editorFontSize = viewSettings.EditorFontSize;
                ApplyEditorFontSize();

                CodeEditor.ZoomChanged += CodeEditor_ZoomChanged;
                CodeEditor.GotFocus += CodeEditor_GotFocusForZoom;
                PreviewBrowser.GotFocus += PreviewBrowser_GotFocusForZoom;

                _logger.LogInformation(
                    $"Appearance: theme={AppThemeService.ToStoredValue(_themePreference)} ({(_isDarkTheme ? "dark" : "light")}), " +
                    $"preview zoom={EditorViewSettingsService.FormatPercent(_previewZoom)}, editor font={_editorFontSize.ToString(CultureInfo.InvariantCulture)}");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to apply theme / zoom settings: {ex.Message}");
            }
        }

        private void CleanupThemeAndZoom()
        {
            if (_uiSettings != null)
            {
                _uiSettings.ColorValuesChanged -= UiSettings_ColorValuesChanged;
                _uiSettings = null;
            }
            CodeEditor.ZoomChanged -= CodeEditor_ZoomChanged;
            CodeEditor.GotFocus -= CodeEditor_GotFocusForZoom;
            PreviewBrowser.GotFocus -= PreviewBrowser_GotFocusForZoom;
        }

        // Raised on a background thread when the Windows app mode / accent changes
        private void UiSettings_ColorValuesChanged(UISettings sender, object args)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isClosed) return;
                // The accent colour (--mdd-accent highlight) follows Windows whatever the theme preference
                _ = PushHostTokensAsync();
                if (_themePreference != AppThemePreference.System) return;
                ApplyTheme(rerenderPreview: true);
            });
        }

        /// <summary>True when Windows is in dark app mode (light text on a dark background).</summary>
        private bool IsSystemDark()
        {
            try
            {
                var settings = _uiSettings ?? new UISettings();
                var background = settings.GetColorValue(UIColorType.Background);
                return background.R + background.G + background.B < 382;
            }
            catch
            {
                return Application.Current?.RequestedTheme != ApplicationTheme.Light;
            }
        }

        private void SetThemePreference(AppThemePreference preference)
        {
            if (preference == _themePreference)
            {
                UpdateThemeControls();
                return;
            }

            _themePreference = preference;
            _themeService.Save(preference);
            ApplyTheme(rerenderPreview: true);
            ShowStatusNote($"Theme: {AppThemeService.DisplayName(preference)}");
        }

        /// <summary>
        /// Applies the effective theme everywhere: root content (all chrome and Mica), XAML
        /// dialogs, title bar caption buttons, editor, WebView2 background / color scheme and the
        /// rendered preview (re-rendered so Mermaid uses its matching theme).
        /// </summary>
        private void ApplyTheme(bool rerenderPreview)
        {
            var wasDark = _isDarkTheme;
            _isDarkTheme = AppThemeService.ResolveIsDark(_themePreference, IsSystemDark());
            var elementTheme = DialogTheme;

            if (Content is FrameworkElement root)
            {
                root.RequestedTheme = elementTheme;
            }

            foreach (var dialog in new[]
                     {
                         PngExportDialog, RestartDialog, AboutDialog, ExportProgressDialog,
                         SnippetPickerDialog, SaveSnippetDialog, GitDiffDialog, BatchExportDialog,
                         ThemeStudioDialog
                     })
            {
                if (dialog != null) dialog.RequestedTheme = elementTheme;
            }

            try
            {
                CodeEditor.RequestedTheme = elementTheme;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Editor theme not applied: {ex.Message}");
            }

            ApplyTitleBarTheme();
            ApplyPreviewThemeColors();
            UpdateThemeControls();
            if (ZoomPanelBorder?.Visibility == Visibility.Visible)
            {
                _ = ApplyZoomPanelThemeAsync();
            }

            if (rerenderPreview && wasDark != _isDarkTheme)
            {
                _ = RerenderPreviewForThemeAsync();
                ScheduleCompareRender(immediate: true);
            }
        }

        private void ApplyTitleBarTheme()
        {
            try
            {
                var titleBar = GetAppWindowForCurrentWindow().TitleBar;
                titleBar.PreferredTheme = _themePreference switch
                {
                    AppThemePreference.Light => TitleBarTheme.Light,
                    AppThemePreference.Dark => TitleBarTheme.Dark,
                    _ => TitleBarTheme.UseDefaultAppMode
                };
            }
            catch (Exception ex)
            {
                // Older runtimes: the caption buttons keep the system colours
                _logger.LogDebug($"Title bar theme not applied: {ex.Message}");
            }
        }

        private void ApplyPreviewThemeColors()
        {
            try
            {
                var background = _isDarkTheme
                    ? Windows.UI.Color.FromArgb(255, 0x20, 0x20, 0x20)
                    : Windows.UI.Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
                PreviewBrowser.DefaultBackgroundColor = background;

                if (PreviewBrowser.CoreWebView2 != null)
                {
                    PreviewBrowser.CoreWebView2.Profile.PreferredColorScheme = _isDarkTheme
                        ? CoreWebView2PreferredColorScheme.Dark
                        : CoreWebView2PreferredColorScheme.Light;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Preview colours not applied: {ex.Message}");
            }
        }

        /// <summary>Switches the page palette at once, then re-renders (Mermaid caches each theme, so switching back is fast).</summary>
        private async Task RerenderPreviewForThemeAsync()
        {
            try
            {
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return;
                var theme = PreviewTheme == ThemeMode.Light ? "light" : "dark";
                await PreviewBrowser.ExecuteScriptAsync($"window.setAppTheme && window.setAppTheme('{theme}')");
                // The diagram theme preset's variant follows the app theme (MainWindow.ThemeStudio.cs)
                await PushDiagramThemePresetAsync(PreviewBrowser, CurrentPreviewThemeConfig);
                await SaveTabScrollPositionAsync(_tabService.ActiveTab?.Id ?? Guid.Empty);
                _lastPreviewedCode = null;
                await UpdatePreview();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to re-render preview for theme change: {ex.Message}");
            }
        }

        private async Task LoadZoomPanelDiagramAsync(string svgContent)
        {
            try
            {
                await ZoomPanelControl.LoadDiagramAsync(svgContent);
                await ApplyZoomPanelThemeAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to load the zoom panel diagram: {ex.Message}");
            }
        }

        /// <summary>The diagram zoom panel page follows the app theme too.</summary>
        private async Task ApplyZoomPanelThemeAsync()
        {
            try
            {
                await ZoomPanelControl.SetTheme(_isDarkTheme ? "dark" : "light");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Zoom panel theme not applied: {ex.Message}");
            }
        }

        /// <summary>Re-sends the Windows accent colour (--mdd-accent) to the preview after it changed.</summary>
        private async Task PushHostTokensAsync()
        {
            try
            {
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return;
                await PreviewBrowser.ExecuteScriptAsync(
                    $"window.setHostTokens && window.setHostTokens({System.Text.Json.JsonSerializer.Serialize(new System.Collections.Generic.Dictionary<string, string> { ["accent"] = GetAccentHex() })})");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Accent tokens not applied: {ex.Message}");
            }
        }

        /// <summary>Called once the renderer page is ready: page palette, zoom and colour scheme.</summary>
        private async Task ApplyPreviewAppearanceAsync()
        {
            try
            {
                ApplyPreviewThemeColors();
                if (PreviewBrowser?.CoreWebView2 == null) return;
                var theme = PreviewTheme == ThemeMode.Light ? "light" : "dark";
                await PreviewBrowser.ExecuteScriptAsync($"window.setAppTheme && window.setAppTheme('{theme}')");
                await PushDiagramThemePresetAsync(PreviewBrowser, CurrentPreviewThemeConfig);
                await PreviewBrowser.ExecuteScriptAsync($"window.setClickToInspect && window.setClickToInspect({(_isClickToInspectEnabled ? "true" : "false")})");
                await ApplyPreviewZoomAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to apply preview appearance: {ex.Message}");
            }
        }

        /// <summary>Toolbar toggle glyph / tooltip and the View &gt; Theme radio items.</summary>
        private void UpdateThemeControls()
        {
            if (ThemeToggleIcon != null) ThemeToggleIcon.Glyph = AppThemeService.Glyph(_themePreference);
            if (ThemeToggleButton != null)
            {
                var tip = AppThemeService.ToggleToolTip(_themePreference);
                ToolTipService.SetToolTip(ThemeToggleButton, tip);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ThemeToggleButton, tip);
            }
            if (ThemeSystemMenuItem != null) ThemeSystemMenuItem.IsChecked = _themePreference == AppThemePreference.System;
            if (ThemeLightMenuItem != null) ThemeLightMenuItem.IsChecked = _themePreference == AppThemePreference.Light;
            if (ThemeDarkMenuItem != null) ThemeDarkMenuItem.IsChecked = _themePreference == AppThemePreference.Dark;
        }

        private void ThemeToggleButton_Click(object sender, RoutedEventArgs e) =>
            SetThemePreference(AppThemeService.Next(_themePreference));

        private void ThemeMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element && AppThemeService.TryParse(element.Tag as string, out var preference))
            {
                SetThemePreference(preference);
            }
        }

        /// <summary>Sets XamlRoot and the current theme on a dialog created in code.</summary>
        private T PrepareDialog<T>(T dialog) where T : ContentDialog
        {
            if (Content is FrameworkElement root)
            {
                dialog.XamlRoot = root.XamlRoot;
            }
            dialog.RequestedTheme = DialogTheme;
            return dialog;
        }

        #endregion

        #region Preview zoom and editor font size

        private void CodeEditor_GotFocusForZoom(TextControlBoxNS.TextControlBox sender) => _lastZoomTarget = ZoomTarget.Editor;

        private void PreviewBrowser_GotFocusForZoom(object sender, RoutedEventArgs e) => _lastZoomTarget = ZoomTarget.Preview;

        /// <summary>
        /// Ctrl+= / Ctrl++ (zoom in), Ctrl+- (zoom out), Ctrl+0 (reset) from the window (tunneling,
        /// so the editor never sees them). Acts on the editor when it has focus, else the preview.
        /// Keys pressed inside the preview arrive through <see cref="HandleForwardedKey"/>.
        /// </summary>
        private bool TryHandleZoomKey(KeyRoutedEventArgs e)
        {
            var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            var alt = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Menu)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (!ctrl || alt) return false;

            int direction;
            switch ((int)e.Key)
            {
                case 187: // VK_OEM_PLUS ("=" / "+")
                case (int)Windows.System.VirtualKey.Add:
                    direction = 1;
                    break;
                case 189: // VK_OEM_MINUS
                case (int)Windows.System.VirtualKey.Subtract:
                    direction = -1;
                    break;
                case (int)Windows.System.VirtualKey.Number0:
                case (int)Windows.System.VirtualKey.NumberPad0:
                    direction = 0;
                    break;
                default:
                    return false;
            }

            var target = IsEditorFocused() ? ZoomTarget.Editor : _lastZoomTarget;
            StepZoom(target, direction);
            return true;
        }

        private bool IsEditorFocused()
        {
            try
            {
                if (Content?.XamlRoot == null) return false;
                var focused = FocusManager.GetFocusedElement(Content.XamlRoot) as DependencyObject;
                while (focused != null)
                {
                    if (ReferenceEquals(focused, CodeEditor)) return true;
                    if (ReferenceEquals(focused, PreviewBrowser)) return false;
                    focused = VisualTreeHelper.GetParent(focused);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Focus check failed: {ex.Message}");
            }
            return false;
        }

        private void StepZoom(ZoomTarget target, int direction)
        {
            if (target == ZoomTarget.Editor)
            {
                SetEditorFontSize(EditorViewSettingsService.StepEditorFontSize(_editorFontSize, direction));
            }
            else
            {
                SetPreviewZoom(EditorViewSettingsService.StepPreviewZoom(_previewZoom, direction));
            }
        }

        private void SetPreviewZoom(double zoom)
        {
            var clamped = EditorViewSettingsService.ClampPreviewZoom(zoom);
            _lastZoomTarget = ZoomTarget.Preview;
            if (System.Math.Abs(clamped - _previewZoom) > 0.0001)
            {
                _previewZoom = clamped;
                SaveEditorViewSettings();
                _ = ApplyPreviewZoomAsync();
            }
            ShowStatusNote($"Preview zoom {EditorViewSettingsService.FormatPercent(_previewZoom)}");
        }

        private async Task ApplyPreviewZoomAsync()
        {
            try
            {
                if (PreviewBrowser?.CoreWebView2 == null) return;
                var zoom = _previewZoom.ToString(CultureInfo.InvariantCulture);
                await PreviewBrowser.ExecuteScriptAsync($"window.setPreviewZoom && window.setPreviewZoom({zoom})");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to apply preview zoom: {ex.Message}");
            }
        }

        private void SetEditorFontSize(double size)
        {
            var clamped = EditorViewSettingsService.ClampEditorFontSize(size);
            _lastZoomTarget = ZoomTarget.Editor;
            if (System.Math.Abs(clamped - _editorFontSize) > 0.0001)
            {
                _editorFontSize = clamped;
                ApplyEditorFontSize();
                SaveEditorViewSettings();
            }
            ShowStatusNote($"Editor font size {_editorFontSize.ToString("0.#", CultureInfo.InvariantCulture)}");
        }

        /// <summary>
        /// The editor's base font stays at the default size and is scaled through its ZoomFactor,
        /// so Ctrl+wheel inside the editor (which changes ZoomFactor) and our shortcuts share one value.
        /// </summary>
        private void ApplyEditorFontSize()
        {
            try
            {
                _isSettingEditorZoom = true;
                CodeEditor.FontSize = (int)EditorViewSettingsService.DefaultEditorFontSize;
                CodeEditor.ZoomFactor = EditorViewSettingsService.FontSizeToZoomPercent(_editorFontSize);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to apply editor font size: {ex.Message}");
            }
            finally
            {
                _isSettingEditorZoom = false;
            }
        }

        private void CodeEditor_ZoomChanged(TextControlBoxNS.TextControlBox sender, int zoomFactor)
        {
            if (_isSettingEditorZoom) return;
            var size = EditorViewSettingsService.ZoomPercentToFontSize(zoomFactor);
            if (System.Math.Abs(size - _editorFontSize) < 0.0001) return;
            _editorFontSize = size;
            _lastZoomTarget = ZoomTarget.Editor;
            SaveEditorViewSettings();
        }

        private void SaveEditorViewSettings()
        {
            _editorViewSettingsService.Save(new EditorViewSettings(_previewZoom, _editorFontSize));
        }

        private void ZoomInMenuItem_Click(object sender, RoutedEventArgs e) => StepZoom(_lastZoomTarget, 1);

        private void ZoomOutMenuItem_Click(object sender, RoutedEventArgs e) => StepZoom(_lastZoomTarget, -1);

        private void ZoomResetMenuItem_Click(object sender, RoutedEventArgs e) => StepZoom(_lastZoomTarget, 0);

        #endregion

        #region Status notes

        private DispatcherTimer? _statusNoteTimer;
        private string? _statusNoteFolder;

        /// <summary>
        /// Shows a short, non-blocking note in the status bar (export finished, file reloaded,
        /// session files skipped, zoom level). With <paramref name="folderToOpen"/> an
        /// "Open folder" link is shown next to it.
        /// </summary>
        private void ShowStatusNote(string message, TimeSpan? duration = null, string? folderToOpen = null)
        {
            try
            {
                if (StatusNoteText == null) return;
                StatusNoteText.Text = message;
                StatusNoteText.Visibility = Visibility.Visible;
                _statusNoteFolder = folderToOpen;
                if (StatusNoteOpenFolderButton != null)
                {
                    StatusNoteOpenFolderButton.Visibility = string.IsNullOrEmpty(folderToOpen) ? Visibility.Collapsed : Visibility.Visible;
                }

                _statusNoteTimer ??= CreateStatusNoteTimer();
                _statusNoteTimer.Stop();
                _statusNoteTimer.Interval = duration ?? (folderToOpen != null ? TimeSpan.FromSeconds(8) : TimeSpan.FromSeconds(2.5));
                _statusNoteTimer.Start();
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Status note not shown: {ex.Message}");
            }
        }

        private DispatcherTimer CreateStatusNoteTimer()
        {
            var timer = new DispatcherTimer();
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                if (StatusNoteText != null) StatusNoteText.Visibility = Visibility.Collapsed;
                if (StatusNoteOpenFolderButton != null) StatusNoteOpenFolderButton.Visibility = Visibility.Collapsed;
                _statusNoteFolder = null;
            };
            return timer;
        }

        private async void StatusNoteOpenFolderButton_Click(object sender, RoutedEventArgs e)
        {
            var folder = _statusNoteFolder;
            if (string.IsNullOrEmpty(folder)) return;
            try
            {
                var storageFolder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(folder);
                await Windows.System.Launcher.LaunchFolderAsync(storageFolder);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Could not open folder '{folder}': {ex.Message}");
            }
        }

        #endregion
    }
}
