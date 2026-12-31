// MainWindow.Tabs.cs
// Partial class for MainWindow containing tab-related UI logic:
// tab selection changes, tab close with dirty-check dialog,
// incremental tab bar synchronization, dirty indicators, and scroll position save/restore.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        /// <summary>
        /// Guard flag to prevent re-entrant handling of SelectionChanged
        /// while we are programmatically updating the tab bar.
        /// </summary>
        private bool _isSyncingTabs;

        /// <summary>
        /// Incremented on every tab activation; an activation that resumes after a newer one
        /// started (rapid tab clicks while a render is awaited) stops instead of overwriting it.
        /// </summary>
        private int _tabActivationSequence;

        /// <summary>
        /// Handles tab selection changes. Saves outgoing tab state and loads
        /// the incoming tab state into the CodeEditor and preview.
        /// </summary>
        private async void PreviewTabView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingTabs) return;

            try
            {
                if (e.AddedItems.Count == 0 || e.AddedItems[0] is not TabViewItem { Tag: Guid incomingId })
                {
                    return;
                }

                var incomingTab = _tabService.Tabs.FirstOrDefault(t => t.Id == incomingId);
                if (incomingTab == null || incomingTab.Id == _tabService.ActiveTab?.Id)
                {
                    return;
                }

                // Save outgoing tab state (editor text and preview scroll) before switching
                var outgoingTab = _tabService.ActiveTab;
                await SaveActiveTabStateAsync();

                // Keep anything typed while the scroll position was being read
                if (outgoingTab != null && outgoingTab.Id == _tabService.ActiveTab?.Id)
                {
                    SyncEditorToActiveTab();
                }

                await ActivateTabAsync(incomingTab);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error switching tabs: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Handles the tab close request. If the tab is dirty, shows a
        /// Save / Discard / Cancel dialog. Otherwise closes immediately.
        /// </summary>
        private async void PreviewTabView_TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
        {
            try
            {
                if (args.Tab?.Tag is not Guid tabId) return;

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
        /// Closes <paramref name="tab"/>, asking to save first if it has unsaved changes.
        /// Returns false if the user cancelled (or the save did not complete).
        /// </summary>
        private async Task<bool> CloseTabAsync(TabState tab)
        {
            // Make sure the tab holds the latest editor text before deciding/saving
            SyncEditorToActiveTab();

            if (tab.IsDirty && !await ConfirmSaveBeforeCloseAsync(tab))
            {
                return false;
            }

            var wasActive = _tabService.ActiveTab?.Id == tab.Id;
            _tabService.RemoveTab(tab.Id);

            if (_tabService.Tabs.Count == 0)
            {
                // No tabs remain — create a fresh Untitled tab
                var untitledTab = _tabService.AddTab(string.Empty, string.Empty, ContentType.Unknown);
                _tabService.SetActiveTab(untitledTab.Id);
                SyncTabBarFromService();

                _tabActivationSequence++;
                SetEditorTextProgrammatically(string.Empty);
                _currentFilePath = string.Empty;
                _currentContentType = ContentType.Unknown;
                _lastPreviewedCode = null;
                RebindFileWatcherToActiveTab();
                UpdateWindowTitle();

                await UpdatePreview();
                // Explicitly clear the preview (also drops stale click-to-navigate markers),
                // even if the preview is currently hidden
                if (_isWebViewReady)
                {
                    await ClearPreviewAsync();
                }
            }
            else
            {
                SyncTabBarFromService();

                // Closing a background tab leaves the editor alone; closing the active tab loads
                // the newly active one (SyncTabBarFromService suppresses SelectionChanged).
                var newActive = _tabService.ActiveTab;
                if (wasActive && newActive != null)
                {
                    await ActivateTabAsync(newActive);
                }
            }

            _logger.LogInformation($"Closed tab '{tab.FileName}'");
            return true;
        }

        /// <summary>
        /// Shows Save / Discard / Cancel for a dirty tab and awaits the save when chosen.
        /// Returns true if the tab may be closed.
        /// </summary>
        private async Task<bool> ConfirmSaveBeforeCloseAsync(TabState tab)
        {
            var dialog = new ContentDialog
            {
                Title = "Unsaved Changes",
                Content = $"'{tab.FileName}' has unsaved changes. Do you want to save before closing?",
                PrimaryButtonText = "Save",
                SecondaryButtonText = "Discard",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.Content.XamlRoot
            };

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.None)
            {
                return false; // Cancel — keep the tab open
            }

            if (result == ContentDialogResult.Primary)
            {
                // Save — close only once the save actually succeeded (not cancelled/failed)
                return await SaveTabAsync(tab);
            }

            return true; // Discard
        }

        /// <summary>
        /// Makes <paramref name="tab"/> the active tab and loads it into the editor and preview.
        /// The editor shows the tab's in-memory text (including unsaved edits) and its dirty flag
        /// is kept. The file watcher is re-bound to the tab's file.
        /// </summary>
        private async Task ActivateTabAsync(TabState tab)
        {
            var activation = ++_tabActivationSequence;

            _tabService.SetActiveTab(tab.Id);
            SyncTabBarFromService();

            // Load incoming tab state into the editor (not a user edit: keeps the dirty flag)
            SetEditorTextProgrammatically(tab.EditorContent);
            _currentContentType = tab.ContentType;
            _currentFilePath = tab.FilePath;

            // Update window title and file watcher to reflect the new tab
            UpdateWindowTitle();
            RebindFileWatcherToActiveTab();

            // Render immediately (bypassing the typing debounce)
            _lastPreviewedCode = null;
            await UpdatePreview();
            if (activation != _tabActivationSequence) return;

            // Restore scroll position after render
            await RestoreTabScrollPosition();
        }

        /// <summary>
        /// Stores the editor text and preview scroll position in the active tab.
        /// Call before switching tabs or opening another file.
        /// </summary>
        private async Task SaveActiveTabStateAsync()
        {
            var activeTab = _tabService.ActiveTab;
            if (activeTab == null) return;

            SyncEditorToActiveTab();
            await SaveTabScrollPositionAsync(activeTab.Id);
        }

        /// <summary>
        /// Copies the editor text into the active tab's state (no-op when unchanged).
        /// </summary>
        private void SyncEditorToActiveTab()
        {
            SyncActiveTabContent(CodeEditor.Text);
        }

        /// <summary>
        /// Updates the TabView items to match <see cref="ITabService.Tabs"/> incrementally:
        /// existing items are reused (only changed headers are updated), closed tabs are removed,
        /// new tabs inserted, and the selection is set to the active tab.
        /// </summary>
        internal void SyncTabBarFromService()
        {
            _isSyncingTabs = true;
            try
            {
                var tabs = _tabService.Tabs;
                var items = PreviewTabView.TabItems;
                var wantedIds = new HashSet<Guid>(tabs.Select(t => t.Id));

                // Remove items whose tabs were closed (or that have no tab ID)
                for (var i = items.Count - 1; i >= 0; i--)
                {
                    if (items[i] is not TabViewItem { Tag: Guid id } || !wantedIds.Contains(id))
                    {
                        items.RemoveAt(i);
                    }
                }

                var existing = new Dictionary<Guid, TabViewItem>();
                foreach (var item in items.OfType<TabViewItem>())
                {
                    if (item.Tag is Guid id) existing[id] = item;
                }

                // Insert new tabs and fix ordering, touching only what differs
                for (var index = 0; index < tabs.Count; index++)
                {
                    var tab = tabs[index];
                    if (!existing.TryGetValue(tab.Id, out var tabItem))
                    {
                        tabItem = new TabViewItem { Tag = tab.Id, IsClosable = true };
                        items.Insert(index, tabItem);
                    }
                    else if (!ReferenceEquals(items[index], tabItem))
                    {
                        items.Remove(tabItem);
                        items.Insert(index, tabItem);
                    }

                    var header = FormatTabHeader(tab);
                    if (!Equals(tabItem.Header, header))
                    {
                        tabItem.Header = header;
                    }
                }

                // Select the active tab
                var activeTab = _tabService.ActiveTab;
                if (activeTab != null)
                {
                    var activeItem = FindTabViewItem(activeTab.Id);
                    if (activeItem != null && !ReferenceEquals(PreviewTabView.SelectedItem, activeItem))
                    {
                        PreviewTabView.SelectedItem = activeItem;
                    }
                }
            }
            finally
            {
                _isSyncingTabs = false;
            }
        }

        /// <summary>
        /// Updates the header of a single tab to reflect its dirty state.
        /// </summary>
        internal void UpdateTabDirtyIndicator(Guid tabId)
        {
            var tab = _tabService.Tabs.FirstOrDefault(t => t.Id == tabId);
            if (tab == null) return;

            var tabItem = FindTabViewItem(tabId);
            if (tabItem != null)
            {
                var header = FormatTabHeader(tab);
                if (!Equals(tabItem.Header, header))
                {
                    tabItem.Header = header;
                }
            }
        }

        private static string FormatTabHeader(TabState tab) =>
            tab.IsDirty ? $"● {tab.FileName}" : tab.FileName;

        private TabViewItem? FindTabViewItem(Guid tabId)
        {
            foreach (var item in PreviewTabView.TabItems)
            {
                if (item is TabViewItem { Tag: Guid id } tabItem && id == tabId)
                {
                    return tabItem;
                }
            }
            return null;
        }

        /// <summary>
        /// Reads the preview scroll position with a single script call and stores it in the
        /// given tab's state.
        /// </summary>
        private async Task SaveTabScrollPositionAsync(Guid tabId)
        {
            if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return;

            try
            {
                var json = await PreviewBrowser.ExecuteScriptAsync("[window.scrollX, window.scrollY]");
                var (scrollX, scrollY) = ParseScrollPosition(json);
                _tabService.UpdateScrollPosition(tabId, scrollY, scrollX);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to save scroll position: {ex.Message}");
                _tabService.UpdateScrollPosition(tabId, 0, 0);
            }
        }

        /// <summary>
        /// Parses the "[x, y]" JSON returned by the scroll script; invalid input yields (0, 0).
        /// </summary>
        private static (double X, double Y) ParseScrollPosition(string? json)
        {
            if (string.IsNullOrEmpty(json)) return (0, 0);
            try
            {
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() >= 2
                    && root[0].TryGetDouble(out var x) && root[1].TryGetDouble(out var y)
                    && double.IsFinite(x) && double.IsFinite(y))
                {
                    return (x, y);
                }
            }
            catch (JsonException)
            {
                // Fall through to the default
            }
            return (0, 0);
        }

        /// <summary>
        /// Restores the active tab's saved scroll position in the WebView2 preview.
        /// </summary>
        private async Task RestoreTabScrollPosition()
        {
            var activeTab = _tabService.ActiveTab;
            if (activeTab == null || !_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return;

            try
            {
                var scrollX = activeTab.ScrollLeft.ToString(CultureInfo.InvariantCulture);
                var scrollY = activeTab.ScrollTop.ToString(CultureInfo.InvariantCulture);
                await PreviewBrowser.ExecuteScriptAsync($"window.scrollTo({scrollX}, {scrollY})");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to restore scroll position: {ex.Message}");
            }
        }
    }
}
