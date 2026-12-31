// MainWindow.ViewLayout.cs
// Partial class for MainWindow that remembers the Outline toggle, the panel layout toggle
// (Split View / Editor Only / Preview Only, plus the Split view ratio) and View > Sync Scroll
// across launches (Sync Scroll is saved on its own when toggled, MainWindow.ScrollSync.cs).
// The layout is restored in the constructor, before any file is loaded, and saved whenever
// either toggle changes (toolbar, View menu, keyboard shortcuts) and again when the window closes.
// Reading/writing and validation live in ViewLayoutSettingsService.

using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region View Layout Persistence

        private readonly ViewLayoutSettingsService _viewLayoutSettings = new();

        /// <summary>
        /// Applies the saved Outline and panel layout state to the toolbar buttons, View menu and
        /// the actual columns. Runs once from the constructor, so the first frame is already in the
        /// saved layout no matter how the app was launched.
        /// </summary>
        private void RestoreViewLayout()
        {
            var syncScrollEnabled = ViewLayoutSettings.Default.IsSyncScrollEnabled;
            try
            {
                var settings = _viewLayoutSettings.Load();
                syncScrollEnabled = settings.IsSyncScrollEnabled;

                ViewLayoutSettingsService.ApplyTo(settings, _panelLayout);
                ApplyPanelLayout();

                _isOutlineOpen = settings.IsOutlineOpen;
                _outlineSnapshot = null;
                UpdateOutlineVisibility();
                // The heading list is built once the editor has content (or shows the empty state)
                ScheduleOutlineRefresh();

                _logger.LogInformation(
                    $"Restored view layout: outline={(settings.IsOutlineOpen ? "open" : "closed")}, " +
                    $"panels={settings.PanelMode}, split={settings.SplitEditorRatio}, " +
                    $"syncScroll={(settings.IsSyncScrollEnabled ? "on" : "off")}");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to restore view layout, using defaults: {ex.Message}");
            }

            // View > Sync Scroll (default on); starts or stops the editor scroll sampling
            ApplySyncScrollSetting(syncScrollEnabled);

            // Splitter drags change the columns directly; remember the new ratio when a drag ends
            EditorPreviewSplitter.AddHandler(UIElement.ManipulationCompletedEvent,
                new ManipulationCompletedEventHandler(EditorPreviewSplitter_ManipulationCompleted), true);
            EditorPreviewSplitter.AddHandler(UIElement.KeyUpEvent,
                new KeyEventHandler(EditorPreviewSplitter_KeyUp), true);
        }

        private void EditorPreviewSplitter_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            SaveViewLayout(captureSplitWidths: true);
        }

        private void EditorPreviewSplitter_KeyUp(object sender, KeyRoutedEventArgs e)
        {
            SaveViewLayout(captureSplitWidths: true);
        }

        /// <summary>
        /// Writes the current Outline / panel layout state to the settings file (only values that
        /// changed are rewritten). With <paramref name="captureSplitWidths"/> the live column widths
        /// are read first, unless full screen / presentation mode, the builder or the zoom panel own them.
        /// </summary>
        private void SaveViewLayout(bool captureSplitWidths = false)
        {
            try
            {
                if (captureSplitWidths && !_isFullScreen && !_isPresentationMode && !_isBuilderVisible)
                {
                    CapturePanelSplitWidths();
                }

                _viewLayoutSettings.Save(ViewLayoutSettingsService.Capture(_isOutlineOpen, _panelLayout));
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to save view layout: {ex.Message}");
            }
        }

        #endregion
    }
}
