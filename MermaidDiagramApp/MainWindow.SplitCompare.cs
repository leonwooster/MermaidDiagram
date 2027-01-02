// MainWindow.SplitCompare.cs
// Partial class for MainWindow containing Split Compare (Ctrl+\, View > Split Compare, tab menu
// "Compare with Active Tab"): a read-only reference pane appended to MainGrid after the zoom panel
// (CompareSplitterColumn / CompareColumn, so no Grid.Column index moves). It shows another open tab
// (rendered from its in-memory text, so unsaved edits show) or a reference file that is never added
// to the tab service, as a rendered preview (a second, lazily created WebView2 on the same
// environment) or as source. Which tab is compared, swap / close rules and the pane ratio live in
// SplitCompareController; the session (splitCompare) is captured in MainWindow.Session.cs.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Pickers;
using Windows.System;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.Services.Rendering;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Split Compare

        /// <summary>Ctrl+\ (VK_OEM_5 on US layouts; the page matches e.code 'Backslash').</summary>
        private const VirtualKey SplitCompareKey = (VirtualKey)220;

        private static readonly TimeSpan CompareRenderDelay = TimeSpan.FromMilliseconds(400);
        private const int CompareMruSize = 10;

        private readonly SplitCompareController _splitCompare = new();
        private readonly List<Guid> _compareMru = new();
        private DispatcherTimer? _compareRenderTimer;
        private bool _comparePreviewInitStarted;
        private bool _isComparePreviewReady;
        private bool _isPopulatingCompareTargets;
        private long _compareRenderId;
        private string? _compareReferenceText;
        /// <summary>Watches the reference file (a separate set from the open tabs, which never includes it).</summary>
        private FileChangeMonitor? _compareReferenceMonitor;

        private void InitializeSplitCompare()
        {
            _compareRenderTimer = new DispatcherTimer { Interval = CompareRenderDelay };
            _compareRenderTimer.Tick += CompareRenderTimer_Tick;

            _splitCompare.StateChanged += SplitCompare_StateChanged;
            _tabService.ActiveTabChanged += OnActiveTabChangedForCompare;
            _tabService.TabClosed += OnTabClosedForCompare;
            UpdateSplitCompareUi();
        }

        private void CleanupSplitCompare()
        {
            if (_compareRenderTimer != null)
            {
                _compareRenderTimer.Stop();
                _compareRenderTimer.Tick -= CompareRenderTimer_Tick;
            }
            _splitCompare.StateChanged -= SplitCompare_StateChanged;
            _tabService.ActiveTabChanged -= OnActiveTabChangedForCompare;
            _tabService.TabClosed -= OnTabClosedForCompare;
            StopReferenceFileWatcher();
            if (ComparePreviewBrowser?.CoreWebView2 != null)
            {
                ComparePreviewBrowser.CoreWebView2.WebMessageReceived -= ComparePreview_WebMessageReceived;
            }
        }

        private void SplitCompareMenuItem_Click(object sender, RoutedEventArgs e) => ToggleSplitCompare();

        /// <summary>Ctrl+\: toggles Split Compare. Returns true if handled.</summary>
        private bool TryHandleSplitCompareKey(KeyRoutedEventArgs e)
        {
            if (e.Key != SplitCompareKey) return false;
            if (!IsKeyDown(VirtualKey.Control) || IsKeyDown(VirtualKey.Shift) || IsKeyDown(VirtualKey.Menu)) return false;
            if (IsContentDialogOpen()) return false;

            ToggleSplitCompare();
            return true;
        }

        private void ToggleSplitCompare()
        {
            if (_splitCompare.IsOpen)
            {
                _splitCompare.Close();
            }
            else
            {
                OpenSplitCompareWith(null);
            }
        }

        /// <summary>
        /// Opens the pane on <paramref name="tabId"/> (tab menu), else the last compared tab, else the
        /// most recently active other tab, else the empty state (SplitCompareController.Open).
        /// </summary>
        private void OpenSplitCompareWith(Guid? tabId)
        {
            if (!SplitCompareController.CanOpen(_isBuilderVisible))
            {
                ShowToast(SplitCompareController.BuilderModeMessage);
                UpdateSplitCompareUi();
                return;
            }

            // The zoom panel pins the editor to a pixel width; close it so the widths stay real
            if (ZoomPanelBorder.Visibility == Visibility.Visible)
            {
                _zoomPanelService.Close();
                HideZoomPanel();
            }

            _splitCompare.Open(tabId, _tabService.Tabs, _tabService.ActiveTab?.Id, _compareMru);
        }

        private void CloseCompare_Click(object sender, RoutedEventArgs e) => _splitCompare.Close();

        private void CompareSwap_Click(object sender, RoutedEventArgs e)
        {
            if (_splitCompare.GetSwapTarget() is { } id && _tabService.Tabs.FirstOrDefault(t => t.Id == id) is { } tab)
            {
                // Activating the compared tab puts the previously active one in the pane (OnActiveTabChanged)
                SwitchToTab(tab);
            }
        }

        private void CompareViewToggle_Click(object sender, RoutedEventArgs e)
        {
            var view = ReferenceEquals(sender, CompareViewSourceToggle) ? CompareViewMode.Source : CompareViewMode.Preview;
            _splitCompare.SetView(view);
            // Clicking the already-selected segment must not uncheck it
            UpdateSplitCompareUi();
        }

        private void CompareBrowse_Click(object sender, RoutedEventArgs e) => _ = BrowseReferenceFileAsync();

        private void CompareTargetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingCompareTargets || CompareTargetComboBox.SelectedItem is not CompareTargetItem item) return;

            switch (item.Kind)
            {
                case CompareTargetKind.Browse when !item.IsSeparator:
                    _ = BrowseReferenceFileAsync();
                    break;
                case CompareTargetKind.Tab when item.TabId is { } id && !item.IsSeparator:
                    _splitCompare.SetTargetTab(id, _tabService.ActiveTab?.Id);
                    break;
                default:
                    // The separator or the current reference file: keep showing the current target
                    PopulateCompareTargets();
                    break;
            }
        }

        private void SplitCompare_StateChanged(object? sender, EventArgs e)
        {
            UpdateSplitCompareUi();
            ScheduleCompareRender(immediate: true);
            SaveSessionSoon();
        }

        private void OnActiveTabChangedForCompare(object? sender, TabChangedEventArgs e)
        {
            if (e.Tab != null)
            {
                _compareMru.Remove(e.Tab.Id);
                _compareMru.Insert(0, e.Tab.Id);
                if (_compareMru.Count > CompareMruSize) _compareMru.RemoveAt(_compareMru.Count - 1);
            }

            // Switching to the compared tab swaps the pane to the previously active tab (rule 2)
            // Closing the active tab raises TabClosed first: a removed previous tab can't go in the pane
            var previousId = e.PreviousTab != null && _tabService.Tabs.Any(t => t.Id == e.PreviousTab.Id) ? e.PreviousTab.Id : (Guid?)null;
            if (!_splitCompare.OnActiveTabChanged(e.Tab?.Id, previousId))
            {
                // The picker lists every tab except the active one
                PopulateCompareTargets();
            }
        }

        private void OnTabClosedForCompare(object? sender, TabChangedEventArgs e)
        {
            if (e.Tab == null) return;
            _compareMru.Remove(e.Tab.Id);
            if (!_splitCompare.OnTabClosed(e.Tab.Id))
            {
                PopulateCompareTargets();
            }
        }

        /// <summary>Menu check state, picker, view segment, swap button, which body shows, and the columns.</summary>
        private void UpdateSplitCompareUi()
        {
            SplitCompareMenuItem.IsChecked = _splitCompare.IsOpen;
            SplitCompareMenuItem.IsEnabled = SplitCompareController.CanOpen(_isBuilderVisible) || _splitCompare.IsOpen;

            var source = _splitCompare.View == CompareViewMode.Source;
            CompareViewPreviewToggle.IsChecked = !source;
            CompareViewSourceToggle.IsChecked = source;
            CompareSwapButton.IsEnabled = _splitCompare.CanSwap;

            var empty = _splitCompare.Display == CompareDisplay.Empty;
            CompareEmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            CompareSourceTextBox.Visibility = !empty && source ? Visibility.Visible : Visibility.Collapsed;
            if (ComparePreviewBrowser != null)
            {
                ComparePreviewBrowser.Visibility = !empty && !source ? Visibility.Visible : Visibility.Collapsed;
            }
            if (empty) CompareInfoBar.IsOpen = false;

            PopulateCompareTargets();
            UpdateSplitCompareLayout();
        }

        private void PopulateCompareTargets()
        {
            _isPopulatingCompareTargets = true;
            try
            {
                var items = new List<CompareTargetItem>();
                var candidates = _splitCompare.BuildTargetCandidates(_tabService.Tabs, _tabService.ActiveTab?.Id);
                foreach (var candidate in candidates)
                {
                    // A separator before "Open reference file…"
                    if (candidate.Kind == CompareTargetKind.Browse && items.Count > 0) items.Add(CompareTargetItem.Separator());
                    items.Add(new CompareTargetItem(candidate));
                }
                CompareTargetComboBox.ItemsSource = items;

                CompareTargetItem? selected = _splitCompare.Display switch
                {
                    CompareDisplay.Tab => items.FirstOrDefault(i => i.Kind == CompareTargetKind.Tab && i.TabId == _splitCompare.TargetTabId),
                    CompareDisplay.File => items.FirstOrDefault(i => i.Kind == CompareTargetKind.File),
                    _ => null
                };
                CompareTargetComboBox.SelectedItem = selected;
                ToolTipService.SetToolTip(CompareTargetComboBox, selected?.ToolTip);
            }
            finally
            {
                _isPopulatingCompareTargets = false;
            }
        }

        /// <summary>
        /// Shows / hides the compare columns. Off (or in Focus Mode / full screen, which show only the
        /// preview): collapsed and 0 wide. On: MinWidth 240 and a width that gives the pane
        /// <see cref="SplitCompareController.Ratio"/> of the visible document column.
        /// </summary>
        private void UpdateSplitCompareLayout()
        {
            if (!_splitCompare.IsOpen || _isPresentationMode || _isFullScreen)
            {
                HideSplitCompareColumns();
                return;
            }

            CompareSplitter.Visibility = Visibility.Visible;
            ComparePane.Visibility = Visibility.Visible;
            CompareColumn.MinWidth = SplitCompareController.MinPaneWidth;

            ApplyCompareColumnWidth(_splitCompare.Ratio);
        }

        /// <summary>Sizes the compare column to <paramref name="ratio"/> of the area it shares with the document column.</summary>
        private void ApplyCompareColumnWidth(double ratio)
        {
            // Beside the preview, or beside the editor in Editor Only layout (rule 7)
            var baseWidth = PreviewColumn.Width.Value > 0 ? PreviewColumn.Width : EditorColumn.Width;
            var unit = baseWidth.GridUnitType == GridUnitType.Pixel ? GridUnitType.Pixel : GridUnitType.Star;
            var width = SplitCompareController.GetCompareStarWidth(baseWidth.Value, ratio);
            CompareColumn.Width = new GridLength(width, unit);
        }

        /// <summary>Collapses the pane and its splitter (Focus / Presentation Mode, full screen, closed).</summary>
        private void HideSplitCompareColumns()
        {
            CompareSplitter.Visibility = Visibility.Collapsed;
            ComparePane.Visibility = Visibility.Collapsed;
            CompareColumn.MinWidth = 0;
            CompareColumn.Width = new GridLength(0);
        }

        private double _compareDragDocumentWidth;
        private double _compareDragStartWidth;
        private double? _compareDragRatio;

        /// <summary>Drag handle: remembers the widths the pane and the document column share.</summary>
        private void CompareSplitter_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
        {
            _compareDragDocumentWidth = PreviewColumn.ActualWidth > 0 ? PreviewColumn.ActualWidth : EditorColumn.ActualWidth;
            _compareDragStartWidth = CompareColumn.ActualWidth;
            _compareDragRatio = null;
            e.Handled = true;
        }

        /// <summary>Moves the boundary live (ratio clamped to 0.25–0.75, pane at least 240 px).</summary>
        private void CompareSplitter_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            var total = _compareDragDocumentWidth + _compareDragStartWidth;
            if (total <= 0) return;

            var compare = System.Math.Max(SplitCompareController.MinPaneWidth, _compareDragStartWidth - e.Cumulative.Translation.X);
            var ratio = SplitCompareController.GetRatioFromWidths(total - compare, compare);
            _compareDragRatio = ratio;
            ApplyCompareColumnWidth(ratio);
            e.Handled = true;
        }

        /// <summary>A drag stores the new ratio (saved in the session).</summary>
        private void CompareSplitter_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            if (_compareDragRatio is { } ratio)
            {
                _splitCompare.SetRatio(ratio);
                SaveSessionSoon();
            }
            _compareDragRatio = null;
            e.Handled = true;
        }

        #endregion

        #region Split Compare reference file

        private async Task BrowseReferenceFileAsync()
        {
            try
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                WinRT_InterOp.InitializeWithWindow(picker, this);
                foreach (var extension in new[] { ".md", ".markdown", ".mmd", ".mermaid", ".txt" })
                {
                    picker.FileTypeFilter.Add(extension);
                }

                var file = await picker.PickSingleFileAsync();
                if (file == null)
                {
                    PopulateCompareTargets();
                    return;
                }
                if (!SplitCompareController.CanOpen(_isBuilderVisible))
                {
                    ShowToast(SplitCompareController.BuilderModeMessage);
                    return;
                }

                if (await LoadReferenceFileAsync(file.Path))
                {
                    _splitCompare.OpenReferenceFile(file.Path);
                }
                else
                {
                    PopulateCompareTargets();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Opening a reference file failed: {ex.Message}", ex);
                PopulateCompareTargets();
            }
        }

        /// <summary>Reads a reference file (max 5 MB) and watches it for changes. False when it is too large or unreadable.</summary>
        private async Task<bool> LoadReferenceFileAsync(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    return false;
                }
                if (SplitCompareController.IsReferenceFileTooLarge(info.Length))
                {
                    ShowCompareInfo(SplitCompareController.FileTooLargeMessage);
                    return false;
                }

                _compareReferenceText = await File.ReadAllTextAsync(path);
                CompareInfoBar.IsOpen = false;
                WatchReferenceFile(path);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Reference file '{path}' not readable: {ex.Message}");
                ShowCompareInfo($"The file could not be read: {ex.Message}");
                return false;
            }
        }

        private void ShowCompareInfo(string message)
        {
            CompareInfoBar.Message = message;
            CompareInfoBar.IsOpen = true;
            if (!_splitCompare.IsOpen) ShowToast(message);
        }

        private void WatchReferenceFile(string path)
        {
            try
            {
                if (_compareReferenceMonitor == null)
                {
                    _compareReferenceMonitor = new FileChangeMonitor();
                    _compareReferenceMonitor.FileChanged += ReferenceFileMonitor_FileChanged;
                }
                _compareReferenceMonitor.SetWatchedFiles(new[] { path });
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Reference file not watched: {ex.Message}");
            }
        }

        private void StopReferenceFileWatcher()
        {
            if (_compareReferenceMonitor == null) return;
            _compareReferenceMonitor.FileChanged -= ReferenceFileMonitor_FileChanged;
            _compareReferenceMonitor.Dispose();
            _compareReferenceMonitor = null;
        }

        /// <summary>Raised on a thread-pool thread once a burst of changes settles: reload, or back to the empty state when deleted.</summary>
        private void ReferenceFileMonitor_FileChanged(object? sender, FileChangeEventArgs e)
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                if (_isClosed || _splitCompare.ReferenceFilePath is not { } path) return;
                if (!string.Equals(Path.GetFullPath(path), Path.GetFullPath(e.Path), StringComparison.OrdinalIgnoreCase)) return;

                if (e.Kind == FileChangeKind.Deleted || !File.Exists(path))
                {
                    StopReferenceFileWatcher();
                    _compareReferenceText = null;
                    _splitCompare.OnReferenceFileMissing();
                    ShowToast($"{Path.GetFileName(path)} no longer exists");
                    return;
                }
                if (await LoadReferenceFileAsync(path))
                {
                    ScheduleCompareRender();
                }
            });
        }

        #endregion

        #region Split Compare rendering

        /// <summary>
        /// Re-renders the compared document after <see cref="CompareRenderDelay"/> (or at once): target,
        /// view, theme or preset changes and external reloads.
        /// </summary>
        private void ScheduleCompareRender(bool immediate = false)
        {
            if (_compareRenderTimer == null || !_splitCompare.IsOpen) return;
            _compareRenderTimer.Stop();
            if (immediate)
            {
                _ = RenderCompareAsync();
            }
            else
            {
                _compareRenderTimer.Start();
            }
        }

        /// <summary>A background tab was reloaded from disk: re-render it if it is the compared one (rule 4).</summary>
        private void OnTabContentReloadedForCompare(Guid tabId)
        {
            if (_splitCompare.IsOpen && _splitCompare.Display == CompareDisplay.Tab && _splitCompare.TargetTabId == tabId)
            {
                ScheduleCompareRender();
            }
        }

        private void CompareRenderTimer_Tick(object? sender, object e)
        {
            _compareRenderTimer?.Stop();
            _ = RenderCompareAsync();
        }

        /// <summary>The compared text and its path: the tab's in-memory text, or the reference file.</summary>
        private (string Text, string Path)? GetCompareContent()
        {
            switch (_splitCompare.Display)
            {
                case CompareDisplay.Tab when _splitCompare.TargetTabId is { } id:
                    var tab = _tabService.Tabs.FirstOrDefault(t => t.Id == id);
                    return tab == null ? null : (tab.EditorContent ?? string.Empty, tab.FilePath ?? string.Empty);
                case CompareDisplay.File when _splitCompare.ReferenceFilePath is { } path && _compareReferenceText != null:
                    return (_compareReferenceText, path);
                default:
                    return null;
            }
        }

        private async Task RenderCompareAsync()
        {
            try
            {
                if (!_splitCompare.IsOpen || _isClosed) return;

                // A restored reference file is read on first render
                if (_splitCompare.Display == CompareDisplay.File && _compareReferenceText == null && _splitCompare.ReferenceFilePath is { } reference)
                {
                    if (!await LoadReferenceFileAsync(reference))
                    {
                        _splitCompare.OnReferenceFileMissing();
                        return;
                    }
                }

                var content = GetCompareContent();
                if (content == null) return;

                if (_splitCompare.View == CompareViewMode.Source)
                {
                    CompareSourceTextBox.Text = content.Value.Text;
                    return;
                }

                if (!await EnsureComparePreviewAsync() || !_isComparePreviewReady || ComparePreviewBrowser?.CoreWebView2 == null) return;

                var (text, path) = content.Value;
                var contentType = _contentTypeDetector.DetectContentType(text, Path.GetExtension(path));
                var theme = PreviewTheme == ThemeMode.Light ? "light" : "dark";
                var renderId = ++_compareRenderId;
                var options = $"{{\"renderId\":{renderId},\"docId\":null,\"scroll\":null,\"lineMap\":[]}}";

                var core = ComparePreviewBrowser.CoreWebView2;
                await core.ExecuteScriptAsync($"window.setAppTheme && window.setAppTheme('{theme}')");
                await core.ExecuteScriptAsync("window.setClickToInspect && window.setClickToInspect(false)");
                await PushDiagramThemePresetAsync(ComparePreviewBrowser, CurrentPreviewThemeConfig);

                string script;
                if (contentType == ContentType.Markdown || contentType == ContentType.MarkdownWithMermaid)
                {
                    var markdownRenderer = _renderingOrchestrator.GetRenderer(ContentType.Markdown) as MarkdownRenderer;
                    var styleSettings = _styleSettingsService.LoadSettings();
                    script = markdownRenderer?.GenerateRenderScript(text, true, theme, styleSettings, path, options)
                        ?? $"if (window.renderMarkdown) {{ window.renderMarkdown({JsonSerializer.Serialize(text)}, true, '{theme}', null, {JsonSerializer.Serialize(path)}, {options}); }}";
                }
                else
                {
                    var mermaidRenderer = _renderingOrchestrator.GetRenderer(ContentType.Mermaid) as MermaidRenderer;
                    script = mermaidRenderer?.GenerateRenderScript(text, theme, options)
                        ?? $"if (window.renderMermaid) {{ window.renderMermaid({JsonSerializer.Serialize(text)}, '{theme}', {options}); }}";
                }
                await core.ExecuteScriptAsync(script);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Split Compare render failed: {ex.Message}");
            }
        }

        /// <summary>Realises ComparePreviewBrowser (x:Load="False") and starts its renderer page on first use.</summary>
        private async Task<bool> EnsureComparePreviewAsync()
        {
            if (_comparePreviewInitStarted) return ComparePreviewBrowser != null;
            _comparePreviewInitStarted = true;

            try
            {
                if (ComparePane.FindName("ComparePreviewBrowser") is not WebView2 browser)
                {
                    throw new InvalidOperationException("The compare preview could not be created.");
                }
                ComparePreviewBrowser = browser;
                ComparePreviewBrowser.Visibility = _splitCompare.View == CompareViewMode.Preview ? Visibility.Visible : Visibility.Collapsed;
                await InitializeSecondaryRendererAsync(browser, ComparePreview_WebMessageReceived);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Split Compare preview unavailable, showing source: {ex.Message}");
                _splitCompare.SetView(CompareViewMode.Source);
                return false;
            }
        }

        /// <summary>
        /// The compare page is a read-only reference: only ready, log, forwarded keys and render results
        /// are handled; scrollToLine, diagramElementClick and jumpToLine are ignored.
        /// </summary>
        private void ComparePreview_WebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (!TryParseSecondaryMessage(e, out var message)) return;
            switch (message.Type)
            {
                case WebMessageTypes.Ready:
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        _isComparePreviewReady = true;
                        ScheduleCompareRender(immediate: true);
                    });
                    break;
                case WebMessageTypes.KeyPress:
                    HandleForwardedKey(message.ToKeyboardEvent());
                    break;
                case WebMessageTypes.Log:
                    _logger.LogDebug($"Compare page: {LogSanitizer.Sanitize(message.GetString("message"), 200)}");
                    break;
                case WebMessageTypes.RenderError:
                    _logger.LogDebug($"Compare render error: {LogSanitizer.Sanitize(message.GetString("error"), 200)}");
                    break;
            }
        }

        #endregion

        #region Split Compare session

        /// <summary>splitCompare for session.json; a compared Untitled tab saves as closed.</summary>
        private SplitCompareSession CaptureSplitCompareSession() =>
            _splitCompare.ToSession(id => _tabService.Tabs.FirstOrDefault(t => t.Id == id)?.FilePath);

        /// <summary>
        /// Puts Split Compare back after the session's tabs are in: only when its tab was restored (and is
        /// not the active one) or its reference file is readable. The ratio and view are always kept.
        /// </summary>
        private void RestoreSplitCompareFromSession(SessionState? saved)
        {
            try
            {
                if (saved?.SplitCompare == null) return;

                var restoredPaths = _tabService.Tabs
                    .Where(t => !string.IsNullOrEmpty(t.FilePath))
                    .Select(t => t.FilePath)
                    .ToList();
                var plan = SessionService.PlanSplitCompare(saved, restoredPaths, _tabService.ActiveTab?.FilePath, SessionService.IsReadableFile);
                if (plan != null && !SplitCompareController.CanOpen(_isBuilderVisible)) plan = plan with { IsOpen = false };

                _splitCompare.Restore(plan ?? saved.SplitCompare with { IsOpen = false }, path => _tabService.FindTabByFilePath(path)?.Id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Split Compare not restored: {ex.Message}");
            }
        }

        #endregion
    }
}
