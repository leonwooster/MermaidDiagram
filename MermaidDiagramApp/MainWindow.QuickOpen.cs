// MainWindow.QuickOpen.cs
// Partial class for MainWindow containing the command overlay: Quick Open (Ctrl+P, File menu),
// fuzzy file finder over the workspace folder and open tabs with Up/Down/Enter/Esc, and Search in
// Workspace (Ctrl+Shift+F, Edit menu), full-text search with a match-case toggle whose results
// (file, line, excerpt) open the file and jump to the line. Ranking and searching live in
// WorkspaceIndexService; the workspace file list comes from MainWindow.Workspace.cs.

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
        private readonly ObservableCollection<WorkspaceSearchItem> _workspaceSearchItems = new();
        private DispatcherTimer? _workspaceSearchTimer;
        private CancellationTokenSource? _workspaceSearchCts;

        private bool IsCommandOverlayOpen => CommandOverlay.Visibility == Visibility.Visible;

        private void InitializeQuickOpen()
        {
            QuickOpenListView.ItemsSource = _quickOpenItems;
            WorkspaceSearchResultsListView.ItemsSource = _workspaceSearchItems;

            _workspaceSearchTimer = new DispatcherTimer { Interval = WorkspaceSearchDelay };
            _workspaceSearchTimer.Tick += WorkspaceSearchTimer_Tick;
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

        private void ShowWorkspaceSearch()
        {
            ShowCommandOverlay(WorkspaceSearchCard);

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
            FocusOverlayTextBox(WorkspaceSearchTextBox);
        }

        private void ShowCommandOverlay(Border card)
        {
            QuickOpenCard.Visibility = card == QuickOpenCard ? Visibility.Visible : Visibility.Collapsed;
            WorkspaceSearchCard.Visibility = card == WorkspaceSearchCard ? Visibility.Visible : Visibility.Collapsed;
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
            WorkspaceSearchCard.Visibility = Visibility.Collapsed;
            _workspaceSearchTimer?.Stop();

            if (_panelLayout.IsEditorVisible && !_focusMode.IsActive && !_isFullScreen && !_isBuilderVisible)
            {
                CodeEditor.Focus(FocusState.Programmatic);
            }
        }

        private void CommandOverlay_Tapped(object sender, TappedRoutedEventArgs e) => CloseCommandOverlay();

        /// <summary>Taps inside a card must not reach the overlay (which closes it).</summary>
        private void OverlayCard_Tapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

        #region Quick Open

        private void QuickOpenTextBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateQuickOpenResults();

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

        #region Search in Workspace

        private void WorkspaceSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_workspaceSearchTimer == null) return;
            _workspaceSearchTimer.Stop();
            _workspaceSearchTimer.Start();
        }

        private void WorkspaceSearchTimer_Tick(object? sender, object e)
        {
            _workspaceSearchTimer?.Stop();
            _ = RunWorkspaceSearchAsync();
        }

        private void WorkspaceSearchOption_Click(object sender, RoutedEventArgs e) => _ = RunWorkspaceSearchAsync();

        private void WorkspaceSearchTextBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            switch (e.Key)
            {
                case VirtualKey.Enter:
                    // Enter searches now; with results already shown for this text, opens the selected one
                    _workspaceSearchTimer?.Stop();
                    if (WorkspaceSearchResultsListView.SelectedItem is WorkspaceSearchItem selected)
                    {
                        OpenWorkspaceSearchResult(selected);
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
                    CloseCommandOverlay();
                    e.Handled = true;
                    break;
            }
        }

        /// <summary>
        /// Searches the workspace folder (or, without one, the open files) off the UI thread. Open
        /// tabs are searched with their current, possibly unsaved, text.
        /// </summary>
        private async Task RunWorkspaceSearchAsync()
        {
            _workspaceSearchCts?.Cancel();
            var query = WorkspaceSearchTextBox.Text ?? string.Empty;
            var caseSensitive = WorkspaceSearchMatchCaseToggle.IsChecked == true;

            _workspaceSearchItems.Clear();
            if (query.Length == 0)
            {
                WorkspaceSearchStatusText.Text = _workspaceRoot == null
                    ? "Type to search the open files (open a folder to search a whole workspace)"
                    : $"Type to search {_workspaceFiles.Count} file(s) in {Path.GetFileName(_workspaceRoot.TrimEnd('\\', '/'))}";
                return;
            }

            var cts = new CancellationTokenSource();
            _workspaceSearchCts = cts;
            var (files, openText) = CollectSearchScope();
            WorkspaceSearchStatusText.Text = "Searching…";

            try
            {
                var outcome = await Task.Run(() => WorkspaceIndexService.Search(
                    files,
                    query,
                    caseSensitive,
                    readFile: file => openText.TryGetValue(file.FullPath, out var text) ? text : null,
                    cancellationToken: cts.Token), cts.Token);

                if (cts.IsCancellationRequested) return;

                foreach (var result in outcome.Results)
                {
                    _workspaceSearchItems.Add(new WorkspaceSearchItem(result));
                }
                WorkspaceSearchResultsListView.SelectedIndex = -1;
                WorkspaceSearchStatusText.Text = DescribeSearchOutcome(outcome);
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

        private static string DescribeSearchOutcome(WorkspaceSearchOutcome outcome)
        {
            if (outcome.Results.Count == 0)
            {
                return outcome.FilesSearched == 0 ? "No files to search" : $"No results in {outcome.FilesSearched} file(s)";
            }

            var text = $"{outcome.Results.Count} result(s) in {outcome.FilesWithMatches} file(s)";
            if (outcome.IsTruncated) text += " — showing the first results only";
            if (outcome.SkippedLargeFiles > 0) text += $" — {outcome.SkippedLargeFiles} large file(s) skipped";
            return text;
        }

        private void WorkspaceSearchResultsListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is WorkspaceSearchItem item)
            {
                OpenWorkspaceSearchResult(item);
            }
        }

        private void OpenWorkspaceSearchResult(WorkspaceSearchItem item)
        {
            CloseCommandOverlay();
            _ = OpenWorkspaceFileAsync(item.Result.FullPath, item.Result.LineNumber);
        }

        #endregion

        #endregion
    }
}
