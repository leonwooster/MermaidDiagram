// MainWindow.PanelLayout.cs
// Partial class for MainWindow containing the editor/preview panel layout toggle
// (Split View → Editor Only → Preview Only), its menu-bar button, View menu items,
// and the F8 shortcut. Mode/width bookkeeping lives in PanelLayoutState. While the preview is
// hidden (Editor Only) renders are deferred and caught up as soon as it is shown again.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Panel Layout

        private readonly PanelLayoutState _panelLayout = new();

        private void PanelLayoutButton_Click(object sender, RoutedEventArgs e)
        {
            CyclePanelLayout();
        }

        private void CyclePanelLayout_Click(object sender, RoutedEventArgs e)
        {
            CyclePanelLayout();
        }

        private void PanelLayoutMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string tag }
                && System.Enum.TryParse<PanelLayoutMode>(tag, out var mode))
            {
                SetPanelLayoutMode(mode);
            }
        }

        private void CyclePanelLayout()
        {
            SetPanelLayoutMode(_panelLayout.NextMode);
        }

        private void SetPanelLayoutMode(PanelLayoutMode mode)
        {
            // Full screen / presentation own the layout; the selected mode is restored on exit.
            if (_isFullScreen || _isPresentationMode)
            {
                UpdatePanelLayoutControls();
                return;
            }

            // The zoom panel pins the editor to a pixel width; close it first so the
            // user's real splitter widths are captured when leaving Split view.
            if (ZoomPanelBorder.Visibility == Visibility.Visible)
            {
                _zoomPanelService.Close();
                HideZoomPanel();
            }

            if (_panelLayout.SetMode(mode, ToPanelWidth(EditorColumn.Width), ToPanelWidth(PreviewColumn.Width)))
            {
                ApplyPanelLayout();
                SaveViewLayout();
            }
            else
            {
                UpdatePanelLayoutControls();
            }
        }

        /// <summary>
        /// Applies the current mode to the editor/preview columns and splitter,
        /// restoring the remembered split widths when in Split view.
        /// </summary>
        private void ApplyPanelLayout()
        {
            EditorColumn.Width = ToGridLength(_panelLayout.EditorWidth);
            PreviewColumn.Width = ToGridLength(_panelLayout.PreviewWidth);
            EditorPreviewSplitter.Visibility = _panelLayout.IsSplitterVisible ? Visibility.Visible : Visibility.Collapsed;
            UpdatePanelLayoutControls();
            CatchUpDeferredPreview();

            // Split Compare sits beside the visible document column (MainWindow.SplitCompare.cs)
            UpdateSplitCompareLayout();
        }

        /// <summary>
        /// True when the preview panel is on screen: Split / Preview Only, or full screen /
        /// presentation mode (which always show the preview).
        /// </summary>
        private bool IsPreviewVisible => _isFullScreen || _isPresentationMode || _panelLayout.IsPreviewVisible;

        /// <summary>
        /// Renders immediately if edits were made while the preview was hidden (Editor Only).
        /// Call whenever the preview may have become visible.
        /// </summary>
        private void CatchUpDeferredPreview()
        {
            if (!_previewRenderDeferred || !IsPreviewVisible) return;

            DispatcherQueue.TryEnqueue(async () =>
            {
                if (!_previewRenderDeferred || !IsPreviewVisible) return;
                try
                {
                    await UpdatePreview();
                }
                catch (System.Exception ex)
                {
                    _logger.LogError($"Deferred preview render failed: {ex.Message}", ex);
                }
            });
        }

        /// <summary>
        /// Re-hides the hidden panel after other code (builder, zoom panel) has reset the
        /// editor/preview column widths. In Split view the widths set by that code are kept.
        /// </summary>
        private void ReapplyPanelLayout()
        {
            if (_panelLayout.Mode == PanelLayoutMode.Split || _isFullScreen || _isPresentationMode) return;
            ApplyPanelLayout();
        }

        /// <summary>
        /// Remembers the current split widths before full screen / presentation mode
        /// overwrites the columns.
        /// </summary>
        private void CapturePanelSplitWidths()
        {
            // While the zoom panel is open the editor is pinned to a pixel width; skip it
            if (ZoomPanelBorder.Visibility == Visibility.Visible) return;

            _panelLayout.CaptureSplitWidths(ToPanelWidth(EditorColumn.Width), ToPanelWidth(PreviewColumn.Width));
        }

        private void UpdatePanelLayoutControls()
        {
            PanelLayoutIcon.Glyph = _panelLayout.Glyph;
            PanelLayoutLabel.Text = _panelLayout.Label;
            ToolTipService.SetToolTip(PanelLayoutButton, _panelLayout.ToolTip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PanelLayoutButton, $"Panel layout: {_panelLayout.DisplayName}");

            SplitViewMenuItem.IsChecked = _panelLayout.Mode == PanelLayoutMode.Split;
            EditorOnlyMenuItem.IsChecked = _panelLayout.Mode == PanelLayoutMode.EditorOnly;
            PreviewOnlyMenuItem.IsChecked = _panelLayout.Mode == PanelLayoutMode.PreviewOnly;
        }

        private static GridLength ToGridLength(PanelWidth width) => width.Unit switch
        {
            PanelWidthUnit.Auto => GridLength.Auto,
            PanelWidthUnit.Star => new GridLength(width.Value, GridUnitType.Star),
            _ => new GridLength(width.Value, GridUnitType.Pixel)
        };

        private static PanelWidth ToPanelWidth(GridLength length) => length.GridUnitType switch
        {
            GridUnitType.Auto => new PanelWidth(0, PanelWidthUnit.Auto),
            GridUnitType.Star => PanelWidth.Star(length.Value),
            _ => PanelWidth.Pixel(length.Value)
        };

        #endregion
    }
}
