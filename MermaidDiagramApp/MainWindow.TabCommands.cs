// MainWindow.TabCommands.cs
// Partial class for MainWindow containing the v1.5 tab commands: the tab context menu (Close,
// Close Others, Close Tabs to the Right, Reopen Closed Tab, Compare with Active Tab, Copy Path,
// Reveal in File Explorer), middle-click to close, and Reopen Closed Tab (Ctrl+Shift+T, File menu).
// Which tabs a batch closes comes from TabBatchClosePlanner; the closed-file history (saved in
// session.json as "recentlyClosed") is ClosedTabHistory.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Tab commands and Reopen Closed Tab

        private readonly ClosedTabHistory _closedTabHistory = new();

        /// <summary>The tab the context menu was opened on (Target.Tag).</summary>
        private Guid? _contextTabId;

        private bool _isBatchClosingTabs;

        private void InitializeTabCommands()
        {
            _tabService.TabClosed += OnTabClosedForHistory;
            _closedTabHistory.Changed += ClosedTabHistory_Changed;
            UpdateReopenClosedTabCommands();
        }

        private void CleanupTabCommands()
        {
            _tabService.TabClosed -= OnTabClosedForHistory;
            _closedTabHistory.Changed -= ClosedTabHistory_Changed;
        }

        private void ClosedTabHistory_Changed(object? sender, EventArgs e)
        {
            UpdateReopenClosedTabCommands();
            SaveSessionSoon();
        }

        private void UpdateReopenClosedTabCommands()
        {
            var canReopen = !_closedTabHistory.IsEmpty;
            ReopenClosedTabMenuItem.IsEnabled = canReopen;
            TabReopenClosedMenuItem.IsEnabled = canReopen;
        }

        /// <summary>
        /// Records a closed file tab (never Untitled) with its strip position and scroll state. The
        /// tab element is still in the strip when the service raises TabClosed, so its index is known.
        /// </summary>
        private void OnTabClosedForHistory(object? sender, TabChangedEventArgs e)
        {
            var tab = e.Tab;
            if (tab == null || string.IsNullOrEmpty(tab.FilePath) || tab.IsTransient || _isClosed || _isRestoringSession) return;

            try
            {
                var index = _tabStripItems.TryGetValue(tab.Id, out var item) ? TabStripPanel.Children.IndexOf(item.Root) : -1;
                if (index < 0) index = _tabService.Tabs.Count;

                // The editor still shows the closing tab when it was the active one
                if (tab.Id == _tabStripActiveId)
                {
                    CaptureEditorViewState(tab);
                }
                _closedTabHistory.Push(tab, index);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Closed tab not recorded for reopening: {ex.Message}");
            }
        }

        /// <summary>Ctrl+Shift+T: Reopen Closed Tab. Returns true if handled.</summary>
        private bool TryHandleTabCommandKey(KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.T) return false;
            if (!IsKeyDown(VirtualKey.Control) || !IsKeyDown(VirtualKey.Shift) || IsKeyDown(VirtualKey.Menu)) return false;
            if (IsContentDialogOpen()) return false;

            _ = ReopenClosedTabAsync();
            return true;
        }

        private void ReopenClosedTab_Click(object sender, RoutedEventArgs e) => _ = ReopenClosedTabAsync();

        /// <summary>
        /// Reopens the newest closed file that still exists at its old strip position (clamped) and
        /// restores its editor / preview scroll. Missing files are dropped with a status note; a file
        /// already open is just activated.
        /// </summary>
        private async Task ReopenClosedTabAsync()
        {
            try
            {
                if (!_closedTabHistory.TryPopReopenable(SessionService.IsReadableFile, out var entry, out var dropped))
                {
                    ShowToast(ClosedTabHistory.DescribeDropped(dropped) ?? ClosedTabHistory.NothingToReopenMessage);
                    return;
                }

                var droppedNote = ClosedTabHistory.DescribeDropped(dropped);
                if (droppedNote != null)
                {
                    _logger.LogInformation($"Reopen Closed Tab skipped {dropped.Count} missing file(s)");
                }

                var existing = _tabService.FindTabByFilePath(entry.FilePath);
                if (existing != null)
                {
                    SwitchToTab(existing);
                    if (droppedNote != null) ShowToast(droppedNote);
                    return;
                }

                if (!await ConfirmBuilderChangesHandledAsync()) return;
                await OpenFileInTabAsync(entry.FilePath);

                var reopened = _tabService.FindTabByFilePath(entry.FilePath);
                if (reopened == null) return;

                var target = ClosedTabHistory.GetReinsertIndex(entry, _tabService.Tabs.Count - 1);
                if (_tabService.Tabs.ToList().IndexOf(reopened) != target && _tabService.MoveTab(reopened.Id, target))
                {
                    SyncTabBarFromService();
                }

                // Scroll positions as they were when the tab was closed
                reopened.EditorFirstLine = entry.EditorFirstLine;
                reopened.EditorVerticalScroll = entry.EditorVerticalScroll;
                reopened.ScrollLeft = entry.PreviewScrollX;
                reopened.ScrollTop = entry.PreviewScrollY;
                if (_tabService.ActiveTab?.Id == reopened.Id)
                {
                    RestoreEditorViewState(reopened);
                    await RestoreTabScrollPosition();
                }

                ShowToast(droppedNote ?? $"Reopened {reopened.FileName}");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Reopen Closed Tab failed: {ex.Message}", ex);
            }
        }

        /// <summary>Gives a new tab element its context menu and middle-click close (from UpdateTabStripItems).</summary>
        private void AttachTabCommands(TabStripItem item)
        {
            item.Root.PointerPressed += (sender, e) =>
            {
                if (sender is UIElement element && e.GetCurrentPoint(element).Properties.IsMiddleButtonPressed)
                {
                    e.Handled = true;
                    OnTabStripItemCloseRequested(item.TabId);
                }
            };
        }

        private TabState? GetContextTab() =>
            _contextTabId is Guid id ? _tabService.Tabs.FirstOrDefault(t => t.Id == id) : null;

        /// <summary>Sets which tab the menu is for and which commands apply to it.</summary>
        private void TabContextFlyout_Opening(object sender, object e)
        {
            _contextTabId = (TabContextFlyout.Target as FrameworkElement)?.Tag as Guid?;
            var tab = GetContextTab();
            if (tab == null)
            {
                _contextTabId = null;
                return;
            }

            var tabs = _tabService.Tabs;
            var (canCloseOthers, canCloseToRight) = TabBatchClosePlanner.GetAvailability(tabs, tab.Id);
            TabCloseOthersMenuItem.IsEnabled = canCloseOthers;
            TabCloseToRightMenuItem.IsEnabled = canCloseToRight;
            TabReopenClosedMenuItem.IsEnabled = !_closedTabHistory.IsEmpty;

            var isActive = tab.Id == _tabService.ActiveTab?.Id;
            var compareVisibility = isActive ? Visibility.Collapsed : Visibility.Visible;
            TabCompareMenuItem.Visibility = compareVisibility;
            TabCompareSeparator.Visibility = compareVisibility;
            TabCompareMenuItem.IsEnabled = SplitCompareController.CanOpen(_isBuilderVisible);

            var pathVisibility = string.IsNullOrEmpty(tab.FilePath) ? Visibility.Collapsed : Visibility.Visible;
            TabCopyPathMenuItem.Visibility = pathVisibility;
            TabRevealMenuItem.Visibility = pathVisibility;
            TabPathSeparator.Visibility = pathVisibility;
        }

        private void TabCloseMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (GetContextTab() is { } tab)
            {
                OnTabStripItemCloseRequested(tab.Id);
            }
        }

        private void TabCloseOthersMenuItem_Click(object sender, RoutedEventArgs e) => _ = CloseTabsAroundAsync(TabCloseScope.Others);

        private void TabCloseToRightMenuItem_Click(object sender, RoutedEventArgs e) => _ = CloseTabsAroundAsync(TabCloseScope.ToRight);

        private async Task CloseTabsAroundAsync(TabCloseScope scope)
        {
            var anchor = GetContextTab();
            if (anchor == null) return;

            try
            {
                var ids = TabBatchClosePlanner.Plan(_tabService.Tabs, anchor.Id, scope);
                await CloseTabsAsync(ids);

                // The tab the command was run on becomes active
                if (_tabService.Tabs.Contains(anchor) && _tabService.ActiveTab?.Id != anchor.Id)
                {
                    await SwitchToTabAsync(anchor);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Closing tabs failed: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Closes the tabs in order (right to left from the planner). Cancel on any save prompt stops
        /// the rest of the batch; tabs already closed stay closed. Returns how many were closed.
        /// </summary>
        private async Task<int> CloseTabsAsync(IReadOnlyList<Guid> ids)
        {
            if (_isBatchClosingTabs) return 0;
            _isBatchClosingTabs = true;
            var closed = 0;
            try
            {
                foreach (var id in ids)
                {
                    var tab = _tabService.Tabs.FirstOrDefault(t => t.Id == id);
                    if (tab == null) continue;
                    if (!await CloseTabAsync(tab))
                    {
                        _logger.LogInformation($"Batch close stopped at '{tab.FileName}' ({closed} closed)");
                        break;
                    }
                    closed++;
                }
            }
            finally
            {
                _isBatchClosingTabs = false;
            }
            return closed;
        }

        private void TabCompareMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (GetContextTab() is { } tab)
            {
                OpenSplitCompareWith(tab.Id);
            }
        }

        private async void TabCopyPathMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var tab = GetContextTab();
            if (tab == null || string.IsNullOrEmpty(tab.FilePath)) return;
            if (await _clipboardService.CopyTextToClipboardAsync(tab.FilePath))
            {
                ShowStatusNote("Path copied");
            }
        }

        private void TabRevealMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var tab = GetContextTab();
            if (tab == null || string.IsNullOrEmpty(tab.FilePath)) return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{tab.FilePath}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Could not reveal '{tab.FilePath}': {ex.Message}");
            }
        }

        #endregion
    }
}
