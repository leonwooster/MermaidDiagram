// MainWindow.Tabs.cs
// Partial class for MainWindow containing tab-related UI logic:
// tab switching, tab close with dirty-check dialog, incremental tab bar synchronization,
// dirty indicators, and scroll position save/restore. The tab strip UI is in MainWindow.TabStrip.cs.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        /// <summary>
        /// Incremented on every tab activation; an activation that resumes after a newer one
        /// started (rapid tab clicks while a render is awaited) stops instead of overwriting it.
        /// </summary>
        private int _tabActivationSequence;

        /// <summary>
        /// Incremented on every tab switch request; a switch that resumes after a newer one
        /// started (rapid clicks / Ctrl+Tab while the outgoing state is saved) stops.
        /// </summary>
        private int _tabSwitchSequence;

        /// <summary>
        /// Target of a tab switch that is still saving the outgoing tab, so Ctrl+Tab presses in
        /// quick succession keep moving forward instead of repeating the same target.
        /// </summary>
        private Guid? _pendingTabSwitchId;

        /// <summary>
        /// Switches to <paramref name="incomingTab"/> (tab click, "All open tabs" menu, Ctrl+Tab),
        /// logging any failure. Re-selecting the active tab just scrolls it into view.
        /// </summary>
        private async void SwitchToTab(TabState incomingTab)
        {
            try
            {
                await SwitchToTabAsync(incomingTab);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error switching tabs: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Saves the outgoing tab state (editor text and preview scroll) and loads the incoming
        /// tab into the editor and preview.
        /// </summary>
        private async Task SwitchToTabAsync(TabState incomingTab)
        {
            var request = ++_tabSwitchSequence;

            if (incomingTab.Id == _tabService.ActiveTab?.Id)
            {
                _pendingTabSwitchId = null;
                RequestRevealActiveTab();
                return;
            }

            _pendingTabSwitchId = incomingTab.Id;
            try
            {
                // Save outgoing tab state (editor text and preview scroll) before switching
                var outgoingTab = _tabService.ActiveTab;
                await SaveActiveTabStateAsync();

                // A newer switch (or an activation from elsewhere) took over meanwhile
                if (request != _tabSwitchSequence) return;
                if (!_tabService.Tabs.Contains(incomingTab)) return;

                // Keep anything typed while the scroll position was being read
                if (outgoingTab != null && outgoingTab.Id == _tabService.ActiveTab?.Id)
                {
                    SyncEditorToActiveTab();
                }

                await ActivateTabAsync(incomingTab);
            }
            finally
            {
                if (request == _tabSwitchSequence)
                {
                    _pendingTabSwitchId = null;
                }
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

            // v1.8 co-edit: closing the shared tab stops (host) or leaves (guest) the session first
            if (!await ConfirmCloseCoEditTabAsync(tab))
            {
                return false;
            }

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
                UpdateExternalChangeBar();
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
                // the newly active one and scrolls it into view.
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
                RequestedTheme = DialogTheme,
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
        /// is kept. Every open file is watched (MainWindow.FileWatch.cs), so nothing is re-bound here.
        /// </summary>
        private async Task ActivateTabAsync(TabState tab)
        {
            _tabActivationsInFlight++;
            try
            {
                var activation = ++_tabActivationSequence;

                // Supersedes any tab switch still saving its outgoing tab
                _tabSwitchSequence++;
                _pendingTabSwitchId = null;

                _tabService.SetActiveTab(tab.Id);
                SyncTabBarFromService();

                // Diagram History belongs to one tab (MainWindow.DiagramHistory.cs)
                CloseDiagramHistoryForTabSwitch(tab.Id);

                // Opening, switching to or re-selecting a tab scrolls it into view
                RequestRevealActiveTab();

                // Load incoming tab state into the editor (not a user edit: keeps the dirty flag) and
                // put its caret / scroll back where the tab was left
                SetEditorTextProgrammatically(tab.EditorContent);
                RestoreEditorViewState(tab);
                ApplyCoEditEditorState();
                _currentContentType = tab.ContentType;
                _currentFilePath = tab.FilePath;

                // Error diagnostics belong to the previous tab's render; the new render reports its own
                ClearDiagnostics();

                // Update window title and the external-change bar (shown per tab) for the new tab
                UpdateWindowTitle();
                UpdateExternalChangeBar();

                // Render immediately (bypassing the typing debounce)
                _lastPreviewedCode = null;
                await UpdatePreview();
                if (activation != _tabActivationSequence) return;

                // Restore scroll position after render
                await RestoreTabScrollPosition();
            }
            finally
            {
                _tabActivationsInFlight--;
            }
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
            CaptureEditorViewState(activeTab);
            await SaveTabScrollPositionAsync(activeTab.Id);
        }

        /// <summary>Stores the editor caret line and vertical scroll offset in <paramref name="tab"/>.</summary>
        private void CaptureEditorViewState(TabState tab)
        {
            try
            {
                var scroll = (double)CodeEditor.VerticalScroll;
                tab.EditorVerticalScroll = double.IsFinite(scroll) && scroll > 0 ? scroll : 0;
                tab.EditorFirstLine = System.Math.Max(0, CodeEditor.CurrentLineIndex);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Could not read the editor position: {ex.Message}");
            }
        }

        /// <summary>
        /// Puts the editor caret and scroll offset back to what <paramref name="tab"/> remembers
        /// (clamped to the document). Applied now and again after layout, since the editor only
        /// knows its scroll extent once the new text has been measured.
        /// </summary>
        private void RestoreEditorViewState(TabState tab)
        {
            var tabId = tab.Id;
            var line = tab.EditorFirstLine;
            var scroll = tab.EditorVerticalScroll;
            if (line <= 0 && scroll <= 0) return;

            void Apply()
            {
                if (_isClosed || _tabService.ActiveTab?.Id != tabId) return;
                try
                {
                    var clampedLine = ReloadViewState.ClampLine(line, CodeEditor.NumberOfLines);
                    if (clampedLine > 0)
                    {
                        CodeEditor.SetCursorPosition(clampedLine, 0, false, true);
                    }
                    if (scroll > 0)
                    {
                        CodeEditor.VerticalScroll = scroll;
                    }
                    else if (clampedLine > 0)
                    {
                        CodeEditor.ScrollLineIntoView(clampedLine);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug($"Could not restore the editor position: {ex.Message}");
                }
            }

            Apply();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Apply);
        }

        /// <summary>
        /// Copies the editor text into the active tab's state (no-op when unchanged).
        /// </summary>
        private void SyncEditorToActiveTab()
        {
            SyncActiveTabContent(CodeEditor.Text);
        }

        /// <summary>
        /// Updates the tab strip to match <see cref="ITabService.Tabs"/> incrementally:
        /// existing tab elements are reused (only changed names, dirty dots and active styling are
        /// updated), closed tabs are removed, new tabs inserted, and the active tab is highlighted
        /// (and scrolled into view when it changed).
        /// </summary>
        internal void SyncTabBarFromService()
        {
            UpdateTabStripItems(_tabService.Tabs, _tabService.ActiveTab?.Id);
        }

        /// <summary>
        /// Updates a single tab to reflect its dirty state (keeps the tab strip scroll position).
        /// </summary>
        internal void UpdateTabDirtyIndicator(Guid tabId)
        {
            var tab = _tabService.Tabs.FirstOrDefault(t => t.Id == tabId);
            if (tab == null) return;

            UpdateTabStripItem(tab);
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
