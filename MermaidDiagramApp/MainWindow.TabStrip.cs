// MainWindow.TabStrip.cs
// Partial class for MainWindow containing the custom tab strip shown in its own row under the
// menu bar: tab elements (updated in place), horizontal scrolling with scroll buttons and the
// mouse wheel, revealing the active tab, the "All open tabs" menu and Ctrl+Tab cycling.
// Pure layout/cycling math lives in TabStripNavigation.

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Tab strip

        /// <summary>Tab elements by tab ID, reused across tab bar updates.</summary>
        private readonly Dictionary<Guid, TabStripItem> _tabStripItems = new();

        /// <summary>Active tab when the strip was last synchronized (reveals it when it changes).</summary>
        private Guid? _tabStripActiveId;

        /// <summary>Set while the active tab still has to be scrolled into view.</summary>
        private bool _revealActiveTabPending;
        private bool _revealActiveTabWaitingForLayout;

        /// <summary>
        /// Offset of an animated scroll that is still running, so repeated button clicks and
        /// wheel notches accumulate instead of restarting from the intermediate position.
        /// </summary>
        private double? _tabScrollTargetOffset;

        private ulong _lastTabWheelTimestamp;
        private long _lastXamlTabCycleTicks;

        private void InitializeTabStrip()
        {
            TabScrollViewer.ViewChanged += TabScrollViewer_ViewChanged;
            TabScrollViewer.SizeChanged += TabStrip_SizeChanged;
            TabStripPanel.SizeChanged += TabStrip_SizeChanged;

            // The ScrollViewer and buttons may mark wheel events handled, so listen with
            // handledEventsToo. The panel (inside the ScrollViewer) sees the event first and
            // marks it handled so the ScrollViewer doesn't scroll a second time.
            var wheelHandler = new PointerEventHandler(TabBar_PointerWheelChanged);
            TabStripPanel.AddHandler(UIElement.PointerWheelChangedEvent, wheelHandler, true);
            TabBarGrid.AddHandler(UIElement.PointerWheelChangedEvent, wheelHandler, true);
        }

        /// <summary>
        /// Adds, removes, reorders and updates tab elements in place to match <paramref name="tabs"/>.
        /// Only properties that changed are touched.
        /// </summary>
        private void UpdateTabStripItems(IReadOnlyList<TabState> tabs, Guid? activeId)
        {
            var children = TabStripPanel.Children;

            if (_tabStripItems.Count > 0)
            {
                var wantedIds = new HashSet<Guid>(tabs.Select(t => t.Id));
                foreach (var closedId in _tabStripItems.Keys.Where(id => !wantedIds.Contains(id)).ToList())
                {
                    children.Remove(_tabStripItems[closedId].Root);
                    _tabStripItems.Remove(closedId);
                }
            }

            for (var index = 0; index < tabs.Count; index++)
            {
                var tab = tabs[index];
                if (!_tabStripItems.TryGetValue(tab.Id, out var item))
                {
                    item = new TabStripItem(tab.Id, TabBarGrid.Resources, OnTabStripItemSelected, OnTabStripItemCloseRequested);
                    _tabStripItems[tab.Id] = item;
                    children.Insert(System.Math.Min(index, children.Count), item.Root);
                }
                else if (index >= children.Count || !ReferenceEquals(children[index], item.Root))
                {
                    children.Remove(item.Root);
                    children.Insert(System.Math.Min(index, children.Count), item.Root);
                }

                item.Update(tab, tab.Id == activeId);
            }

            var countText = TabStripNavigation.FormatTabCount(tabs.Count);
            if (AllTabsCountText.Text != countText)
            {
                AllTabsCountText.Text = countText;
                var toolTip = TabStripNavigation.FormatAllTabsToolTip(tabs.Count);
                ToolTipService.SetToolTip(AllTabsButton, toolTip);
                AutomationProperties.SetName(AllTabsButton, toolTip);
            }

            // Switching, opening or closing the active tab scrolls the new active tab into view;
            // dirty-indicator and other same-tab updates keep the user's scroll position.
            if (activeId != _tabStripActiveId)
            {
                _tabStripActiveId = activeId;
                RequestRevealActiveTab();
            }
        }

        /// <summary>
        /// Updates a single tab element (e.g. its dirty indicator) without touching the others
        /// or the scroll position.
        /// </summary>
        private void UpdateTabStripItem(TabState tab)
        {
            if (_tabStripItems.TryGetValue(tab.Id, out var item))
            {
                item.Update(tab, tab.Id == _tabService.ActiveTab?.Id);
            }
        }

        private void OnTabStripItemSelected(Guid tabId)
        {
            var tab = _tabService.Tabs.FirstOrDefault(t => t.Id == tabId);
            if (tab != null)
            {
                SwitchToTab(tab);
            }
        }

        private async void OnTabStripItemCloseRequested(Guid tabId)
        {
            try
            {
                var tab = _tabService.Tabs.FirstOrDefault(t => t.Id == tabId);
                if (tab == null) return;

                await CloseTabAsync(tab);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error closing tab: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Ctrl+Tab / Ctrl+Shift+Tab: activates the next / previous tab, wrapping around.
        /// Repeated presses continue from a switch that is still in progress.
        /// </summary>
        private void CycleTabs(bool backwards)
        {
            if (IsContentDialogOpen()) return;

            var tabs = _tabService.Tabs;
            var currentId = _pendingTabSwitchId ?? _tabService.ActiveTab?.Id;
            var currentIndex = -1;
            for (var i = 0; i < tabs.Count; i++)
            {
                if (tabs[i].Id == currentId)
                {
                    currentIndex = i;
                    break;
                }
            }

            var nextIndex = TabStripNavigation.GetCycledIndex(currentIndex, tabs.Count, backwards);
            if (nextIndex < 0) return;

            SwitchToTab(tabs[nextIndex]);
        }

        private bool IsContentDialogOpen()
        {
            var xamlRoot = Content?.XamlRoot;
            return xamlRoot != null
                && VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot).Any(p => p.Child is ContentDialog);
        }

        private static bool IsKeyDown(VirtualKey key) =>
            InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

        /// <summary>
        /// Handles Ctrl+Tab / Ctrl+Shift+Tab from the window's tunneling PreviewKeyDown, before
        /// the editor sees the key (plain Tab still indents). Returns true if handled.
        /// </summary>
        private bool TryHandleTabCycleKey(KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Tab || !IsKeyDown(VirtualKey.Control) || IsKeyDown(VirtualKey.Menu))
            {
                return false;
            }

            _lastXamlTabCycleTicks = Environment.TickCount64;
            CycleTabs(backwards: IsKeyDown(VirtualKey.Shift));
            return true;
        }

        /// <summary>
        /// Ctrl+Tab forwarded by the preview page's script. Ignored if XAML just handled the
        /// same key press, in case WebView2 also routed it to the window.
        /// </summary>
        private void CycleTabsFromPreview(bool backwards)
        {
            if (Environment.TickCount64 - _lastXamlTabCycleTicks < 150) return;
            CycleTabs(backwards);
        }

        #endregion

        #region Tab strip scrolling

        private double CurrentTabScrollOffset =>
            TabStripNavigation.ClampOffset(
                _tabScrollTargetOffset ?? TabScrollViewer.HorizontalOffset,
                TabScrollViewer.ExtentWidth,
                TabScrollViewer.ViewportWidth);

        /// <summary>
        /// Scrolls the active tab into view once layout has run (new tabs have no position
        /// until then). Does nothing if it is already fully visible.
        /// </summary>
        private void RequestRevealActiveTab()
        {
            _revealActiveTabPending = true;
            if (_revealActiveTabWaitingForLayout) return;

            // Force a layout pass so LayoutUpdated is raised even if nothing else changed
            _revealActiveTabWaitingForLayout = true;
            TabStripPanel.LayoutUpdated += TabStripPanel_LayoutUpdated;
            TabStripPanel.InvalidateMeasure();
        }

        private void TabStripPanel_LayoutUpdated(object? sender, object e)
        {
            TabStripPanel.LayoutUpdated -= TabStripPanel_LayoutUpdated;
            _revealActiveTabWaitingForLayout = false;

            // Scroll outside the layout callback
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                TryRevealActiveTab();
                UpdateTabScrollButtons();
            });
        }

        /// <summary>
        /// Scrolls the active tab into view if a reveal is pending and the strip is laid out;
        /// otherwise leaves the request pending for the next size change.
        /// </summary>
        private void TryRevealActiveTab()
        {
            if (!_revealActiveTabPending) return;

            var activeId = _tabService.ActiveTab?.Id;
            if (activeId is not Guid id || !_tabStripItems.TryGetValue(id, out var item))
            {
                _revealActiveTabPending = false;
                return;
            }

            var root = item.Root;
            if (TabScrollViewer.ViewportWidth <= 0 || root.ActualWidth <= 0 || root.XamlRoot == null) return;

            double itemStart;
            try
            {
                itemStart = root.TransformToVisual(TabStripPanel).TransformPoint(new Point(0, 0)).X;
            }
            catch (ArgumentException)
            {
                return; // not in the panel's visual tree yet
            }

            _revealActiveTabPending = false;
            var target = TabStripNavigation.GetOffsetToReveal(
                itemStart, root.ActualWidth, CurrentTabScrollOffset,
                TabScrollViewer.ViewportWidth, TabScrollViewer.ExtentWidth);
            if (target is double offset)
            {
                ScrollTabsTo(offset, animate: true);
            }
        }

        private void ScrollTabsTo(double offset, bool animate)
        {
            offset = TabStripNavigation.ClampOffset(offset, TabScrollViewer.ExtentWidth, TabScrollViewer.ViewportWidth);
            if (System.Math.Abs(offset - TabScrollViewer.HorizontalOffset) < 0.5)
            {
                // Already there: no ViewChanged will follow to clear the target
                _tabScrollTargetOffset = null;
                UpdateTabScrollButtons();
                return;
            }

            _tabScrollTargetOffset = offset;
            TabScrollViewer.ChangeView(offset, null, null, !animate);
            UpdateTabScrollButtons();
        }

        /// <summary>
        /// Shows the scroll buttons only while the tabs overflow and disables each at its end.
        /// </summary>
        private void UpdateTabScrollButtons()
        {
            var state = TabStripNavigation.GetScrollButtonState(
                CurrentTabScrollOffset, TabScrollViewer.ViewportWidth, TabScrollViewer.ExtentWidth);

            var visibility = state.IsOverflowing ? Visibility.Visible : Visibility.Collapsed;
            if (TabScrollLeftButton.Visibility != visibility)
            {
                TabScrollLeftButton.Visibility = visibility;
                TabScrollRightButton.Visibility = visibility;
            }

            if (TabScrollLeftButton.IsEnabled != state.CanScrollLeft)
            {
                TabScrollLeftButton.IsEnabled = state.CanScrollLeft;
            }
            if (TabScrollRightButton.IsEnabled != state.CanScrollRight)
            {
                TabScrollRightButton.IsEnabled = state.CanScrollRight;
            }
        }

        private void TabScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
        {
            if (!e.IsIntermediate)
            {
                _tabScrollTargetOffset = null;
            }
            UpdateTabScrollButtons();
        }

        /// <summary>
        /// Window resize, panel layout changes and tabs being added, removed or renamed all
        /// change the viewport or extent.
        /// </summary>
        private void TabStrip_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateTabScrollButtons();
            TryRevealActiveTab();
        }

        private void TabScrollLeftButton_Click(object sender, RoutedEventArgs e)
        {
            ScrollTabsTo(TabStripNavigation.GetPageScrollOffset(
                CurrentTabScrollOffset, TabScrollViewer.ViewportWidth, TabScrollViewer.ExtentWidth, towardsEnd: false), animate: true);
        }

        private void TabScrollRightButton_Click(object sender, RoutedEventArgs e)
        {
            ScrollTabsTo(TabStripNavigation.GetPageScrollOffset(
                CurrentTabScrollOffset, TabScrollViewer.ViewportWidth, TabScrollViewer.ExtentWidth, towardsEnd: true), animate: true);
        }

        /// <summary>
        /// Mouse wheel over the tab bar scrolls the tabs horizontally (vertical wheel and
        /// horizontal tilt) and is marked handled so no other pane scrolls.
        /// </summary>
        private void TabBar_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(TabBarGrid);

            // Registered on both the panel and the bar: process each event once
            if (point.Timestamp == _lastTabWheelTimestamp && e.Handled) return;
            _lastTabWheelTimestamp = point.Timestamp;
            e.Handled = true;

            var delta = point.Properties.MouseWheelDelta;
            if (delta == 0) return;

            var target = TabStripNavigation.GetWheelScrollOffset(
                CurrentTabScrollOffset, delta, point.Properties.IsHorizontalMouseWheel,
                TabScrollViewer.ViewportWidth, TabScrollViewer.ExtentWidth);

            // Animate whole wheel notches; follow precision touchpad deltas directly
            ScrollTabsTo(target, animate: System.Math.Abs(delta) >= 120);
        }

        #endregion

        #region All open tabs menu

        /// <summary>
        /// Builds the "All open tabs" menu when it opens, so it always reflects the current
        /// tabs, active tab and dirty state.
        /// </summary>
        private void AllTabsFlyout_Opening(object sender, object e)
        {
            var items = AllTabsFlyout.Items;
            items.Clear();

            var activeId = _tabService.ActiveTab?.Id;
            foreach (var tab in _tabService.Tabs)
            {
                var isActive = tab.Id == activeId;
                var menuItem = new MenuFlyoutItem
                {
                    Text = TabStripNavigation.FormatMenuItemText(tab.FileName, tab.IsDirty),
                    Tag = tab.Id
                };
                if (isActive)
                {
                    menuItem.Icon = new FontIcon { Glyph = "" }; // checkmark
                    menuItem.FontWeight = FontWeights.SemiBold;
                }

                ToolTipService.SetToolTip(menuItem, TabStripNavigation.FormatToolTip(tab.FileName, tab.FilePath, tab.IsDirty));
                AutomationProperties.SetName(menuItem, TabStripNavigation.FormatAccessibleName(tab.FileName, tab.IsDirty, isActive));
                menuItem.Click += AllTabsMenuItem_Click;
                items.Add(menuItem);
            }
        }

        private void AllTabsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuFlyoutItem { Tag: Guid tabId })
            {
                OnTabStripItemSelected(tabId);
            }
        }

        #endregion

        /// <summary>
        /// One tab in the strip: a select button (dirty dot + trimmed file name) and a close
        /// button, inside a border sized between <see cref="TabStripNavigation.MinTabWidth"/> and
        /// <see cref="TabStripNavigation.MaxTabWidth"/>. The close button sits in an Auto column so
        /// it is never clipped; the name gets the remaining (finite) width and is trimmed.
        /// </summary>
        private sealed class TabStripItem
        {
            private readonly ResourceDictionary _resources;
            private readonly Button _selectButton;
            private readonly Button _closeButton;
            private readonly TextBlock _nameText;
            private readonly TextBlock _dirtyDot;

            private string? _fileName;
            private string? _filePath;
            private bool? _isDirty;
            private bool? _isActive;

            public TabStripItem(Guid tabId, ResourceDictionary resources, Action<Guid> select, Action<Guid> close)
            {
                TabId = tabId;
                _resources = resources;

                _dirtyDot = new TextBlock
                {
                    Style = (Style)resources["TabStripDirtyDotStyle"],
                    Visibility = Visibility.Collapsed
                };
                _nameText = new TextBlock
                {
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap,
                    VerticalAlignment = VerticalAlignment.Center
                };

                var content = new Grid();
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(_nameText, 1);
                content.Children.Add(_dirtyDot);
                content.Children.Add(_nameText);

                _selectButton = new Button { Content = content };
                _selectButton.Click += (_, _) => select(TabId);

                _closeButton = new Button
                {
                    Style = (Style)resources["TabStripCloseButtonStyle"],
                    Content = new FontIcon { Glyph = "", FontSize = 10 }
                };
                _closeButton.Click += (_, _) => close(TabId);

                var layout = new Grid();
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(_closeButton, 1);
                layout.Children.Add(_selectButton);
                layout.Children.Add(_closeButton);

                Root = new Border
                {
                    Child = layout,
                    MinWidth = TabStripNavigation.MinTabWidth,
                    MaxWidth = TabStripNavigation.MaxTabWidth
                };
            }

            public Guid TabId { get; }

            public Border Root { get; }

            /// <summary>
            /// Applies the tab's name, path, dirty flag and active state, touching only what changed.
            /// </summary>
            public void Update(TabState tab, bool isActive)
            {
                var fileName = tab.FileName;
                var filePath = tab.FilePath;
                var isDirty = tab.IsDirty;

                if (_isActive != isActive)
                {
                    Root.Style = (Style)_resources[isActive ? "TabStripActiveItemBorderStyle" : "TabStripItemBorderStyle"];
                    _selectButton.Style = (Style)_resources[isActive ? "TabStripActiveItemButtonStyle" : "TabStripItemButtonStyle"];
                }

                if (_fileName != fileName)
                {
                    _nameText.Text = fileName;
                    var closeLabel = $"Close {fileName}";
                    ToolTipService.SetToolTip(_closeButton, closeLabel);
                    AutomationProperties.SetName(_closeButton, closeLabel);
                }

                if (_isDirty != isDirty)
                {
                    _dirtyDot.Visibility = isDirty ? Visibility.Visible : Visibility.Collapsed;
                }

                if (_fileName != fileName || _filePath != filePath || _isDirty != isDirty)
                {
                    ToolTipService.SetToolTip(_selectButton, TabStripNavigation.FormatToolTip(fileName, filePath, isDirty));
                }

                if (_fileName != fileName || _isDirty != isDirty || _isActive != isActive)
                {
                    AutomationProperties.SetName(_selectButton, TabStripNavigation.FormatAccessibleName(fileName, isDirty, isActive));
                }

                _fileName = fileName;
                _filePath = filePath;
                _isDirty = isDirty;
                _isActive = isActive;
            }
        }
    }
}
