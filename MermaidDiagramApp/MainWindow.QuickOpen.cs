// MainWindow.QuickOpen.cs
// Partial class for MainWindow containing the command overlay: Quick Open (Ctrl+P, File menu),
// fuzzy file finder over the workspace folder and open tabs with Up/Down/Enter/Esc, and Search in
// Workspace (Ctrl+Shift+F, Edit menu). Since v1.5 search lives in the sidebar Search view: Match
// case / Whole word / Regex toggles (Alt+C / W / R, saved as Search.*), results grouped by file
// (collapsible header rows, then line + excerpt rows) that open the file and jump to the line.
// Ranking and searching live in WorkspaceIndexService / WorkspaceSearchQuery; the workspace file
// list comes from MainWindow.Workspace.cs. v1.9: the overlay also hosts the Command Palette card
// (MainWindow.CommandPalette.cs); ">" typed first in Quick Open switches to it.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Quick Open and Search in Workspace

        private const int QuickOpenMaxResults = 50;
        private static readonly TimeSpan WorkspaceSearchDelay = TimeSpan.FromMilliseconds(250);

        private readonly ObservableCollection<QuickOpenItem> _quickOpenItems = new();
        /// <summary>Rows of the Search view: WorkspaceSearchFileItem headers, each followed by its WorkspaceSearchItem rows when expanded.</summary>
        private readonly ObservableCollection<object> _workspaceSearchItems = new();
        private IReadOnlyList<WorkspaceSearchFileItem> _workspaceSearchGroups = Array.Empty<WorkspaceSearchFileItem>();
        private readonly SearchOptionsSettingsService _searchOptionsSettings = ResolveAppService<SearchOptionsSettingsService>() ?? new SearchOptionsSettingsService();
        private DispatcherTimer? _workspaceSearchTimer;
        private CancellationTokenSource? _workspaceSearchCts;

        private bool IsCommandOverlayOpen => CommandOverlay.Visibility == Visibility.Visible;

        private void InitializeQuickOpen()
        {
            QuickOpenListView.ItemsSource = _quickOpenItems;
            WorkspaceSearchResultsListView.ItemsSource = _workspaceSearchItems;

            _workspaceSearchTimer = new DispatcherTimer { Interval = WorkspaceSearchDelay };
            _workspaceSearchTimer.Tick += WorkspaceSearchTimer_Tick;

            // Match case / Whole word / Regex are remembered (Search.MatchCase, Search.WholeWord, Search.Regex)
            var options = _searchOptionsSettings.Load();
            WorkspaceSearchMatchCaseToggle.IsChecked = options.MatchCase;
            WorkspaceSearchWholeWordToggle.IsChecked = options.WholeWord;
            WorkspaceSearchRegexToggle.IsChecked = options.Regex;
            UpdateWorkspaceSearchIdleStatus();
        }

        private void CleanupQuickOpen()
        {
            if (_workspaceSearchTimer != null)
            {
                _workspaceSearchTimer.Stop();
                _workspaceSearchTimer.Tick -= WorkspaceSearchTimer_Tick;
            }
            _workspaceSearchCts?.Cancel();
            _workspaceSearchCts?.Dispose();
            _workspaceSearchCts = null;
        }

        /// <summary>Ctrl+P (Quick Open) and Ctrl+Shift+F (Search in Workspace). Returns true if handled.</summary>
        private bool TryHandleWorkspaceKey(KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.P && e.Key != VirtualKey.F) return false;
            if (!IsKeyDown(VirtualKey.Control) || IsKeyDown(VirtualKey.Menu)) return false;
            if (IsContentDialogOpen()) return false;

            var shift = IsKeyDown(VirtualKey.Shift);
            if (e.Key == VirtualKey.P && !shift)
            {
                ShowQuickOpen();
                return true;
            }
            if (e.Key == VirtualKey.F && shift)
            {
                ShowWorkspaceSearch();
                return true;
            }
            return false;
        }

        private void QuickOpen_Click(object sender, RoutedEventArgs e) => ShowQuickOpen();

        private void SearchInWorkspace_Click(object sender, RoutedEventArgs e) => ShowWorkspaceSearch();

        private void ShowQuickOpen()
        {
            ShowCommandOverlay(QuickOpenCard);
            QuickOpenTextBox.Text = string.Empty;
            UpdateQuickOpenResults();
            FocusOverlayTextBox(QuickOpenTextBox);
            RefreshWorkspaceIndexIfStale();
        }

        /// <summary>
        /// Ctrl+Shift+F / Edit > Search in Workspace…: opens the sidebar on the Search view, seeds the
        /// query from a single-line selection and focuses the query box.
        /// </summary>
        private void ShowWorkspaceSearch()
        {
            CloseCommandOverlay();
            ShowSidebarView(WorkspaceSettingsService.SearchView);

            // A single-line editor selection becomes the query; otherwise the last query stays
            var selection = GetSingleLineEditorSelection();
            if (!string.IsNullOrEmpty(selection) && !string.Equals(selection, WorkspaceSearchTextBox.Text, StringComparison.Ordinal))
            {
                WorkspaceSearchTextBox.Text = selection;
            }
            if (_workspaceSearchItems.Count == 0)
            {
                _ = RunWorkspaceSearchAsync();
            }
            FocusSidebarTextBox(WorkspaceSearchTextBox);
        }

        private void ShowCommandOverlay(Border card)
        {
            QuickOpenCard.Visibility = card == QuickOpenCard ? Visibility.Visible : Visibility.Collapsed;
            CommandPaletteCard.Visibility = card == CommandPaletteCard ? Visibility.Visible : Visibility.Collapsed;
            CommandOverlay.Visibility = Visibility.Visible;
        }

        private void FocusOverlayTextBox(TextBox textBox)
        {
            // Focus after the overlay has been laid out
            DispatcherQueue.TryEnqueue(() =>
            {
                textBox.Focus(FocusState.Programmatic);
                textBox.SelectAll();
            });
        }

        private void CloseCommandOverlay()
        {
            if (!IsCommandOverlayOpen) return;

            CommandOverlay.Visibility = Visibility.Collapsed;
            QuickOpenCard.Visibility = Visibility.Collapsed;
            CommandPaletteCard.Visibility = Visibility.Collapsed;

            if (_panelLayout.IsEditorVisible && !_focusMode.IsActive && !_isFullScreen && !_isBuilderVisible)
            {
                CodeEditor.Focus(FocusState.Programmatic);
            }
        }

        private void CommandOverlay_Tapped(object sender, TappedRoutedEventArgs e) => CloseCommandOverlay();

        /// <summary>Taps inside a card must not reach the overlay (which closes it).</summary>
        private void OverlayCard_Tapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

        #region Quick Open

        private void QuickOpenTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            // v1.9: ">" typed first switches to the Command Palette with the rest of the text (MainWindow.CommandPalette.cs)
            var text = QuickOpenTextBox.Text ?? string.Empty;
            if (text.StartsWith(">", StringComparison.Ordinal) && QuickOpenCard.Visibility == Visibility.Visible)
            {
                ShowCommandPalette(text.Substring(1).TrimStart());
                return;
            }
            UpdateQuickOpenResults();
        }

        /// <summary>Ranks workspace files and open tabs for the current query and selects the best match.</summary>
        private void UpdateQuickOpenResults()
        {
            try
            {
                var matches = WorkspaceIndexService.RankQuickOpen(QuickOpenTextBox.Text, GetQuickOpenCandidates(), QuickOpenMaxResults);

                _quickOpenItems.Clear();
                foreach (var match in matches)
                {
                    _quickOpenItems.Add(new QuickOpenItem(match));
                }
                QuickOpenListView.SelectedIndex = _quickOpenItems.Count > 0 ? 0 : -1;

                QuickOpenStatusText.Text = _quickOpenItems.Count == 0
                    ? "No matching files"
                    : _workspaceRoot == null
                        ? "Open tabs — open a folder (File > Open Folder…) to find its files too"
                        : $"{_quickOpenItems.Count} file(s) — Enter to open, Esc to close";
            }
            catch (Exception ex)
            {
                _logger.LogError($"Quick Open failed: {ex.Message}", ex);
            }
        }

        private IEnumerable<QuickOpenCandidate> GetQuickOpenCandidates()
        {
            // Open tabs first (merged with their workspace entries by path)
            foreach (var tab in _tabService.Tabs)
            {
                var detail = string.IsNullOrEmpty(tab.FilePath)
                    ? string.Empty
                    : GetWorkspaceRelativePathOrFull(tab.FilePath);
                yield return new QuickOpenCandidate(tab.FileName, detail, tab.FilePath ?? string.Empty, tab.Id);
            }

            foreach (var file in _workspaceFiles)
            {
                yield return new QuickOpenCandidate(file.Name, file.RelativePath, file.FullPath);
            }
        }

        private string GetWorkspaceRelativePathOrFull(string path)
        {
            if (_workspaceRoot == null) return path;
            try
            {
                var relative = WorkspaceIndexService.GetRelativePath(_workspaceRoot, path);
                return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? path : relative;
            }
            catch (Exception)
            {
                return path;
            }
        }

        private void QuickOpenTextBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            switch (e.Key)
            {
                case VirtualKey.Down:
                    MoveListSelection(QuickOpenListView, _quickOpenItems.Count, 1);
                    e.Handled = true;
                    break;
                case VirtualKey.Up:
                    MoveListSelection(QuickOpenListView, _quickOpenItems.Count, -1);
                    e.Handled = true;
                    break;
                case VirtualKey.Enter:
                    if (QuickOpenListView.SelectedItem is QuickOpenItem selected)
                    {
                        OpenQuickOpenItem(selected);
                    }
                    e.Handled = true;
                    break;
                case VirtualKey.Escape:
                    CloseCommandOverlay();
                    e.Handled = true;
                    break;
            }
        }

        private static void MoveListSelection(ListView list, int count, int step)
        {
            if (count == 0) return;
            var index = list.SelectedIndex < 0 ? (step > 0 ? 0 : count - 1) : (list.SelectedIndex + step + count) % count;
            list.SelectedIndex = index;
            list.ScrollIntoView(list.SelectedItem);
        }

        private void QuickOpenListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is QuickOpenItem item)
            {
                OpenQuickOpenItem(item);
            }
        }

        private void OpenQuickOpenItem(QuickOpenItem item)
        {
            CloseCommandOverlay();

            var candidate = item.Candidate;
            if (candidate.TabId is Guid tabId)
            {
                var tab = _tabService.Tabs.FirstOrDefault(t => t.Id == tabId);
                if (tab != null)
                {
                    SwitchToTab(tab);
                    return;
                }
            }

            if (!string.IsNullOrEmpty(candidate.FullPath))
            {
                _ = OpenWorkspaceFileAsync(candidate.FullPath, lineNumber: null);
            }
        }

        #endregion

        #region Search in Workspace (sidebar Search view)

        private void WorkspaceSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_workspaceSearchTimer == null) return;
            _workspaceSearchTimer.Stop();
            _workspaceSearchTimer.Start();
        }

        private void WorkspaceSearchTimer_Tick(object? sender, object e)
        {
            _workspaceSearchTimer?.Stop();
            _ = RunWorkspaceSearchAsync();
        }

        private void WorkspaceSearchOption_Click(object sender, RoutedEventArgs e)
        {
            SaveWorkspaceSearchOptions();
            _ = RunWorkspaceSearchAsync();
        }

        private void SaveWorkspaceSearchOptions() =>
            _searchOptionsSettings.Save(new SearchOptionsSettings(
                WorkspaceSearchMatchCaseToggle.IsChecked == true,
                WorkspaceSearchWholeWordToggle.IsChecked == true,
                WorkspaceSearchRegexToggle.IsChecked == true));

        private WorkspaceSearchQuery CurrentWorkspaceSearchQuery() => new(
            WorkspaceSearchTextBox.Text ?? string.Empty,
            CaseSensitive: WorkspaceSearchMatchCaseToggle.IsChecked == true,
            WholeWord: WorkspaceSearchWholeWordToggle.IsChecked == true,
            IsRegex: WorkspaceSearchRegexToggle.IsChecked == true);

        private void WorkspaceSearchTextBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            // Alt+C / Alt+W / Alt+R toggle Match case / Whole word / Regex (query box only)
            if (IsKeyDown(VirtualKey.Menu) && !IsKeyDown(VirtualKey.Control))
            {
                var toggle = e.Key switch
                {
                    VirtualKey.C => WorkspaceSearchMatchCaseToggle,
                    VirtualKey.W => WorkspaceSearchWholeWordToggle,
                    VirtualKey.R => WorkspaceSearchRegexToggle,
                    _ => null
                };
                if (toggle != null)
                {
                    toggle.IsChecked = toggle.IsChecked != true;
                    SaveWorkspaceSearchOptions();
                    _ = RunWorkspaceSearchAsync();
                    e.Handled = true;
                    return;
                }
            }

            switch (e.Key)
            {
                case VirtualKey.Enter:
                    // Enter searches now; with results already shown, opens the selected match / moves to the next one
                    _workspaceSearchTimer?.Stop();
                    if (WorkspaceSearchResultsListView.SelectedItem is WorkspaceSearchItem selected)
                    {
                        OpenWorkspaceSearchResult(selected);
                    }
                    else if (_workspaceSearchItems.Count > 0)
                    {
                        MoveToNextSearchMatch();
                    }
                    else
                    {
                        _ = RunWorkspaceSearchAsync();
                    }
                    e.Handled = true;
                    break;
                case VirtualKey.Down:
                    MoveListSelection(WorkspaceSearchResultsListView, _workspaceSearchItems.Count, 1);
                    e.Handled = true;
                    break;
                case VirtualKey.Up:
                    MoveListSelection(WorkspaceSearchResultsListView, _workspaceSearchItems.Count, -1);
                    e.Handled = true;
                    break;
                case VirtualKey.Escape:
                    // Esc clears the query, or gives focus back to the editor when it is already empty
                    if (!string.IsNullOrEmpty(WorkspaceSearchTextBox.Text))
                    {
                        WorkspaceSearchTextBox.Text = string.Empty;
                    }
                    else if (_panelLayout.IsEditorVisible && !_isBuilderVisible)
                    {
                        CodeEditor.Focus(FocusState.Programmatic);
                    }
                    e.Handled = true;
                    break;
            }
        }

        private void MoveToNextSearchMatch()
        {
            var start = WorkspaceSearchResultsListView.SelectedIndex;
            for (var i = 1; i <= _workspaceSearchItems.Count; i++)
            {
                var index = (start + i + _workspaceSearchItems.Count) % _workspaceSearchItems.Count;
                if (_workspaceSearchItems[index] is WorkspaceSearchItem)
                {
                    WorkspaceSearchResultsListView.SelectedIndex = index;
                    WorkspaceSearchResultsListView.ScrollIntoView(_workspaceSearchItems[index]);
                    return;
                }
            }
        }

        private void UpdateWorkspaceSearchIdleStatus()
        {
            WorkspaceSearchStatusText.Text = _workspaceRoot == null
                ? "Type to search the open files"
                : $"Type to search {_workspaceFiles.Count} file(s) in {Path.GetFileName(_workspaceRoot.TrimEnd('\\', '/'))}";
            WorkspaceSearchNoFolderHint.Visibility = _workspaceRoot == null ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// Searches the workspace folder (or, without one, the open files) off the UI thread. Open
        /// tabs are searched with their current, possibly unsaved, text.
        /// </summary>
        private async Task RunWorkspaceSearchAsync()
        {
            _workspaceSearchCts?.Cancel();
            var query = CurrentWorkspaceSearchQuery();
            WorkspaceSearchStatusText.ClearValue(TextBlock.ForegroundProperty);

            _workspaceSearchItems.Clear();
            _workspaceSearchGroups = Array.Empty<WorkspaceSearchFileItem>();
            WorkspaceSearchProgressRing.IsActive = false;
            if (query.IsEmpty)
            {
                UpdateWorkspaceSearchIdleStatus();
                return;
            }
            WorkspaceSearchNoFolderHint.Visibility = _workspaceRoot == null ? Visibility.Visible : Visibility.Collapsed;

            if (!query.TryCompile(out var error))
            {
                WorkspaceSearchStatusText.Text = $"Invalid regular expression: {error}";
                if (Application.Current.Resources.TryGetValue("SystemFillColorCriticalBrush", out var critical) && critical is Microsoft.UI.Xaml.Media.Brush brush)
                {
                    WorkspaceSearchStatusText.Foreground = brush;
                }
                return;
            }

            var cts = new CancellationTokenSource();
            _workspaceSearchCts = cts;
            var (files, openText) = CollectSearchScope();
            WorkspaceSearchStatusText.Text = "Searching…";
            WorkspaceSearchProgressRing.IsActive = true;

            try
            {
                var outcome = await Task.Run(() => WorkspaceIndexService.Search(
                    files,
                    query,
                    readFile: file => openText.TryGetValue(file.FullPath, out var text) ? text : null,
                    cancellationToken: cts.Token), cts.Token);

                if (cts.IsCancellationRequested) return;

                _workspaceSearchGroups = WorkspaceSearchFileItem.Group(outcome.Results);
                RebuildWorkspaceSearchRows();
                WorkspaceSearchResultsListView.SelectedIndex = -1;
                WorkspaceSearchStatusText.Text = WorkspaceSearchSummary.Describe(outcome);
            }
            catch (OperationCanceledException)
            {
                // A newer search replaced this one
            }
            catch (Exception ex)
            {
                _logger.LogError($"Workspace search failed: {ex.Message}", ex);
                WorkspaceSearchStatusText.Text = "Search failed";
            }
            finally
            {
                if (ReferenceEquals(_workspaceSearchCts, cts))
                {
                    WorkspaceSearchProgressRing.IsActive = false;
                }
            }
        }

        /// <summary>Re-runs the current search (after a re-index or a save) when the query is not empty.</summary>
        private void RerunWorkspaceSearchIfActive()
        {
            if (string.IsNullOrEmpty(WorkspaceSearchTextBox.Text)) return;
            _ = RunWorkspaceSearchAsync();
        }

        private void RebuildWorkspaceSearchRows(object? keepSelected = null)
        {
            _workspaceSearchItems.Clear();
            foreach (var row in WorkspaceSearchFileItem.Flatten(_workspaceSearchGroups))
            {
                _workspaceSearchItems.Add(row);
            }
            if (keepSelected != null)
            {
                WorkspaceSearchResultsListView.SelectedItem = keepSelected;
            }
        }

        /// <summary>Files to search (workspace files plus open files outside it) and the open tabs' current text.</summary>
        private (List<WorkspaceFile> Files, Dictionary<string, string> OpenText) CollectSearchScope()
        {
            var openText = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var activeTab = _tabService.ActiveTab;
            foreach (var tab in _tabService.Tabs)
            {
                if (string.IsNullOrEmpty(tab.FilePath)) continue;
                openText[tab.FilePath] = tab.Id == activeTab?.Id ? CodeEditor.Text ?? string.Empty : tab.EditorContent ?? string.Empty;
            }

            var files = new List<WorkspaceFile>(_workspaceFiles);
            var known = new HashSet<string>(files.Select(f => f.FullPath), StringComparer.OrdinalIgnoreCase);
            foreach (var path in openText.Keys)
            {
                if (known.Add(path) && WorkspaceIndexService.IsSupportedFile(path))
                {
                    files.Add(new WorkspaceFile(path, GetWorkspaceRelativePathOrFull(path)));
                }
            }
            return (files, openText);
        }

        private void WorkspaceSearchResultsListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is WorkspaceSearchItem item)
            {
                OpenWorkspaceSearchResult(item);
            }
            else if (e.ClickedItem is WorkspaceSearchFileItem file)
            {
                ToggleWorkspaceSearchGroup(file, !file.IsExpanded);
            }
        }

        /// <summary>Left / Right collapse / expand a file group, Enter opens the file or the match.</summary>
        private void WorkspaceSearchResultsListView_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            var selected = WorkspaceSearchResultsListView.SelectedItem;
            switch (e.Key)
            {
                case VirtualKey.Enter when selected is WorkspaceSearchItem item:
                    OpenWorkspaceSearchResult(item);
                    e.Handled = true;
                    break;
                case VirtualKey.Enter when selected is WorkspaceSearchFileItem file:
                    _ = OpenWorkspaceFileAsync(file.FullPath, lineNumber: null);
                    e.Handled = true;
                    break;
                case VirtualKey.Left when selected is WorkspaceSearchFileItem file:
                    ToggleWorkspaceSearchGroup(file, false);
                    e.Handled = true;
                    break;
                case VirtualKey.Right when selected is WorkspaceSearchFileItem file:
                    ToggleWorkspaceSearchGroup(file, true);
                    e.Handled = true;
                    break;
                case VirtualKey.Left when selected is WorkspaceSearchItem item:
                    // Left on a match row moves to (and collapses) its file header
                    var header = _workspaceSearchGroups.FirstOrDefault(g => g.Matches.Contains(item));
                    if (header != null) ToggleWorkspaceSearchGroup(header, false);
                    e.Handled = true;
                    break;
            }
        }

        private void ToggleWorkspaceSearchGroup(WorkspaceSearchFileItem file, bool expanded)
        {
            if (file.IsExpanded == expanded)
            {
                WorkspaceSearchResultsListView.SelectedItem = file;
                return;
            }
            file.IsExpanded = expanded;
            RebuildWorkspaceSearchRows(keepSelected: file);
        }

        private void OpenWorkspaceSearchResult(WorkspaceSearchItem item)
        {
            CloseCommandOverlay();
            _ = OpenWorkspaceSearchResultAsync(item);
        }

        private async Task OpenWorkspaceSearchResultAsync(WorkspaceSearchItem item)
        {
            await OpenWorkspaceFileAsync(item.Result.FullPath, item.Result.LineNumber);

            // Select the match itself on that line, after JumpToEditorLine (low priority) selected the whole line
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try
                {
                    if (!string.Equals(_tabService.ActiveTab?.FilePath, item.Result.FullPath, StringComparison.OrdinalIgnoreCase)) return;
                    var lineStart = MermaidElementLocator.GetLineStartOffset(string.Join("\n", CodeEditor.Lines), item.Result.LineNumber);
                    if (item.Result.Column > 0 && item.Result.MatchLength > 0)
                    {
                        CodeEditor.SetSelection(lineStart + item.Result.Column - 1, item.Result.MatchLength);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug($"Search match not selected: {ex.Message}");
                }
            });
        }

        #endregion

        #endregion
    }
}
