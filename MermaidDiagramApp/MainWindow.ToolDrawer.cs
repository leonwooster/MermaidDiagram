// MainWindow.ToolDrawer.cs
// Partial class for MainWindow containing the v1.8 Tool Drawer: the right-docked panel (appended
// grid columns ToolDrawerSplitterColumn / ToolDrawerColumn, after the AI Copilot) with the Style,
// Icons and Publish tabs. Ctrl+Shift+L / Ctrl+Shift+K toggle it on Style / Icons, Ctrl+Shift+U opens
// it on Publish; the toolbar toggle and the View menu items do the same. Width (280–520 px), last tab
// and open state are saved by StyleInspectorSettingsService. Focus Mode and Presentation Mode hide
// the drawer (0 px, Collapsed) and restore it afterwards, like the AI Copilot.

using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Tool Drawer

        private StyleInspectorSettingsService? _styleInspectorSettings;
        private bool _isToolDrawerOpen;
        private ToolDrawerTab _toolDrawerTab = ToolDrawerTab.Style;
        private double _toolDrawerWidth = StyleInspectorSettingsService.DefaultWidth;
        private double _toolDrawerDragStartWidth;
        private bool _isSelectingToolDrawerTab;

        private StyleInspectorSettingsService StyleInspectorSettings =>
            _styleInspectorSettings ??= ResolveAppService<StyleInspectorSettingsService>() ?? new StyleInspectorSettingsService();

        /// <summary>Open and not hidden by Focus Mode / Presentation Mode.</summary>
        private bool IsToolDrawerVisible => _isToolDrawerOpen && !_focusMode.IsActive && !_presentation.IsActive;

        /// <summary>Restores width, last tab and open state (from MainWindow_Loaded via InitializeSubDiagramsAndStyle).</summary>
        private void InitializeToolDrawer()
        {
            try
            {
                _toolDrawerWidth = StyleInspectorSettings.LoadWidth();
                _toolDrawerTab = ParseToolDrawerTab(StyleInspectorSettings.LoadLastTab());
                _isToolDrawerOpen = StyleInspectorSettings.LoadIsOpen();
                SelectToolDrawerTab(_toolDrawerTab);
                ApplyToolDrawerLayout();
                if (_isToolDrawerOpen)
                {
                    // The Icons / Publish partials initialise after this one: run the tab hook once they have
                    var tab = _toolDrawerTab;
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => OnToolDrawerTabShown(tab, focus: false));
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Tool Drawer state not restored: {ex.Message}");
            }
        }

        /// <summary>Opens the drawer on <paramref name="tab"/>; when that tab is already visible, closes the drawer.</summary>
        private void ToggleToolDrawer(ToolDrawerTab tab)
        {
            if (IsToolDrawerVisible && _toolDrawerTab == tab)
            {
                SetToolDrawerOpen(false);
                return;
            }
            ShowToolDrawer(tab);
        }

        /// <summary>Opens the drawer on <paramref name="tab"/> (never closes).</summary>
        private void ShowToolDrawer(ToolDrawerTab tab)
        {
            if (_presentation.IsActive) return;
            _toolDrawerTab = tab;
            SelectToolDrawerTab(tab);
            StyleInspectorSettings.SaveLastTab(TabSettingName(tab));
            SetToolDrawerOpen(true);

            if (_focusMode.IsActive)
            {
                ShowToast("The drawer opens when you leave Focus Mode");
                return;
            }
            OnToolDrawerTabShown(tab, focus: true);
        }

        private void SetToolDrawerOpen(bool open)
        {
            _isToolDrawerOpen = open;
            StyleInspectorSettings.SaveIsOpen(open);
            ApplyToolDrawerLayout();
            if (!open) ClearPageStyleTarget();
        }

        /// <summary>Applies open/closed/width (hidden during Focus Mode and Presentation Mode).</summary>
        private void ApplyToolDrawerLayout()
        {
            try
            {
                var visible = IsToolDrawerVisible;
                var width = ClampToolDrawerWidth(_toolDrawerWidth);
                ToolDrawerColumn.MinWidth = visible ? StyleInspectorSettingsService.MinWidth : 0;
                ToolDrawerColumn.Width = new GridLength(visible ? width : 0);
                ToolDrawerPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                ToolDrawerSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                ToolDrawerToggleButton.IsChecked = _isToolDrawerOpen;
                StyleInspectorMenuItem.IsChecked = _isToolDrawerOpen && _toolDrawerTab == ToolDrawerTab.Style;
                IconPacksMenuItem.IsChecked = _isToolDrawerOpen && _toolDrawerTab == ToolDrawerTab.Icons;
                ApplyInsightsDockLayout(); // v2.1: Focus / Presentation / Walkthrough hide the Insights Dock too
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Tool Drawer layout not applied: {ex.Message}");
            }
        }

        /// <summary>Shows the tab's panel and selects its SelectorBar item without re-entering the selection handler.</summary>
        private void SelectToolDrawerTab(ToolDrawerTab tab)
        {
            _isSelectingToolDrawerTab = true;
            try
            {
                var name = TabSettingName(tab);
                foreach (var item in ToolDrawerSelectorBar.Items)
                {
                    var selected = string.Equals(item.Tag as string, name, StringComparison.Ordinal);
                    if (item.IsSelected != selected) item.IsSelected = selected;
                }
                StyleInspectorPanel.Visibility = tab == ToolDrawerTab.Style ? Visibility.Visible : Visibility.Collapsed;
                IconPacksPanel.Visibility = tab == ToolDrawerTab.Icons ? Visibility.Visible : Visibility.Collapsed;
                PublishPanel.Visibility = tab == ToolDrawerTab.Publish ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Tool Drawer tab not selected: {ex.Message}");
            }
            finally
            {
                _isSelectingToolDrawerTab = false;
            }
        }

        private void OnToolDrawerTabShown(ToolDrawerTab tab, bool focus)
        {
            if (!IsToolDrawerVisible) return;
            switch (tab)
            {
                case ToolDrawerTab.Style:
                    OnStyleTabShown(focus);
                    break;
                case ToolDrawerTab.Icons:
                    ClearPageStyleTarget();
                    OnIconsTabShown();
                    break;
                default:
                    ClearPageStyleTarget();
                    OnPublishTabShown();
                    break;
            }
        }

        private void ToolDrawerToggleButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isToolDrawerOpen)
            {
                SetToolDrawerOpen(false);
            }
            else
            {
                ShowToolDrawer(_toolDrawerTab);
            }
        }

        private void ToolDrawerSplitter_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
        {
            _toolDrawerDragStartWidth = ToolDrawerColumn.ActualWidth > 0 ? ToolDrawerColumn.ActualWidth : _toolDrawerWidth;
            e.Handled = true;
        }

        /// <summary>Resizes the drawer live (280–520 px); the handle is on its left edge.</summary>
        private void ToolDrawerSplitter_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            _toolDrawerWidth = ClampToolDrawerWidth(_toolDrawerDragStartWidth - e.Cumulative.Translation.X);
            ToolDrawerColumn.Width = new GridLength(_toolDrawerWidth);
            e.Handled = true;
        }

        private void ToolDrawerSplitter_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            StyleInspectorSettings.SaveWidth(_toolDrawerWidth);
            e.Handled = true;
        }

        private void ToolDrawerSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            if (!_isWindowInitialized) return;
            if (_isSelectingToolDrawerTab) return;
            var tab = ParseToolDrawerTab(sender.SelectedItem?.Tag as string);
            if (tab == _toolDrawerTab && IsToolDrawerVisible) return;
            _toolDrawerTab = tab;
            SelectToolDrawerTab(tab);
            StyleInspectorSettings.SaveLastTab(TabSettingName(tab));
            ApplyToolDrawerLayout();
            OnToolDrawerTabShown(tab, focus: false);
        }

        private void ToolDrawerCloseButton_Click(object sender, RoutedEventArgs e) => CloseToolDrawerAndFocusEditor();

        /// <summary>Esc anywhere in the drawer closes it.</summary>
        private void ToolDrawerPanel_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Escape || e.Handled) return;
            e.Handled = true;
            CloseToolDrawerAndFocusEditor();
        }

        private void CloseToolDrawerAndFocusEditor()
        {
            SetToolDrawerOpen(false);
            try
            {
                if (_panelLayout.IsEditorVisible) CodeEditor.Focus(FocusState.Programmatic);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Editor focus after closing the drawer failed: {ex.Message}");
            }
        }

        /// <summary>View > Visual Style Inspector (Ctrl+Shift+L).</summary>
        private void StyleInspectorMenuItem_Click(object sender, RoutedEventArgs e)
        {
            ToggleToolDrawer(ToolDrawerTab.Style);
            ApplyToolDrawerLayout();
        }

        /// <summary>View > Icon &amp; Shape Packs (Ctrl+Shift+K).</summary>
        private void IconPacksMenuItem_Click(object sender, RoutedEventArgs e)
        {
            ToggleToolDrawer(ToolDrawerTab.Icons);
            ApplyToolDrawerLayout();
        }

        private static double ClampToolDrawerWidth(double width)
        {
            if (!double.IsFinite(width)) return StyleInspectorSettingsService.DefaultWidth;
            return System.Math.Clamp(width, StyleInspectorSettingsService.MinWidth, StyleInspectorSettingsService.MaxWidth);
        }

        private static ToolDrawerTab ParseToolDrawerTab(string? name) => name switch
        {
            StyleInspectorSettingsService.IconsTab => ToolDrawerTab.Icons,
            StyleInspectorSettingsService.PublishTab => ToolDrawerTab.Publish,
            _ => ToolDrawerTab.Style
        };

        private static string TabSettingName(ToolDrawerTab tab) => tab switch
        {
            ToolDrawerTab.Icons => StyleInspectorSettingsService.IconsTab,
            ToolDrawerTab.Publish => StyleInspectorSettingsService.PublishTab,
            _ => StyleInspectorSettingsService.StyleTab
        };

        #endregion
    }
}
