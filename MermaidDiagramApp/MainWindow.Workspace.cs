// MainWindow.Workspace.cs
// Partial class for MainWindow containing the folder workspace: File > Open Folder… / Close
// Folder (remembered in Data\settings.json and reopened on startup if it still exists), the
// Files view of the left sidebar (folder tree of .md / .mmd / .mermaid files, single click opens
// or focuses the file's tab, Refresh), and the Files | Outline switcher. File discovery and the
// tree live in WorkspaceIndexService; Quick Open and Search in Workspace use the same index
// (MainWindow.QuickOpen.cs), and so does the Diagrams view (MainWindow.DiagramIndex.cs). The
// sidebar switcher has four views: Files | Search | Diagrams | Outline. Git status badges on the tree rows and Compare with HEAD / Saved
// File are in MainWindow.GitDiff.cs.
// v1.7: the Files view is the Workspace Explorer. Its tree comes from WorkspaceExplorerService
// snapshots (extended skip list, .gitignore, diagram counts, broken links; filter, badges and link
// routing in MainWindow.WorkspaceExplorer.cs). Quick Open and Search keep WorkspaceIndexService.IndexFiles.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Workspace folder and Files sidebar

        /// <summary>Quick Open re-indexes in the background when the index is older than this.</summary>
        private static readonly TimeSpan WorkspaceIndexMaxAge = TimeSpan.FromSeconds(30);

        private readonly WorkspaceSettingsService _workspaceSettings = ResolveAppService<WorkspaceSettingsService>() ?? new WorkspaceSettingsService();
        private readonly ObservableCollection<WorkspaceTreeItem> _workspaceTreeItems = new();

        /// <summary>Open workspace folder; null when none.</summary>
        private string? _workspaceRoot;
        private IReadOnlyList<WorkspaceFile> _workspaceFiles = Array.Empty<WorkspaceFile>();
        private DateTime _workspaceIndexedUtc = DateTime.MinValue;
        private CancellationTokenSource? _workspaceIndexCts;
        private bool _isWorkspaceIndexing;

        /// <summary>The sidebar view shown: Files, Search, Diagrams or Outline (WorkspaceSettingsService constants).</summary>
        private string _sidebarView = WorkspaceSettingsService.OutlineView;

        private void InitializeWorkspace()
        {
            WorkspaceTreeView.ItemsSource = _workspaceTreeItems;
            InitializeWorkspaceExplorer();
            _sidebarView = _workspaceSettings.LoadSidebarView();
            InitializeDiagramIndex();
            UpdateSidebarView();

            // Reopen the last workspace folder (indexed in the background)
            var lastFolder = _workspaceSettings.LoadLastFolder();
            if (lastFolder != null)
            {
                _ = OpenWorkspaceFolderAsync(lastFolder, persist: false);
            }
            else
            {
                UpdateWorkspaceUi();
            }
        }

        private void CleanupWorkspace()
        {
            _workspaceIndexCts?.Cancel();
            _workspaceIndexCts?.Dispose();
            _workspaceIndexCts = null;
            CleanupWorkspaceExplorer();
            CleanupGitStatus();
            CleanupQuickOpen();
            CleanupDiagramIndex();
        }

        private async void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var picker = new FolderPicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary
                };
                WinRT_InterOp.InitializeWithWindow(picker, this);
                picker.FileTypeFilter.Add("*");

                var folder = await picker.PickSingleFolderAsync();
                if (folder == null) return;

                ShowSidebarView(WorkspaceSettingsService.FilesView);
                await OpenWorkspaceFolderAsync(folder.Path, persist: true);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Open folder failed: {ex.Message}", ex);
                await ShowMessageAsync("Open Folder", $"The folder could not be opened:\n{ex.Message}");
            }
        }

        private void CloseFolder_Click(object sender, RoutedEventArgs e) => CloseWorkspaceFolder();

        private async void WorkspaceRefresh_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await RefreshWorkspaceAsync(rebuildTree: true);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Workspace refresh failed: {ex.Message}", ex);
            }
        }

        private async Task OpenWorkspaceFolderAsync(string folderPath, bool persist)
        {
            _workspaceRoot = Path.GetFullPath(folderPath);
            _workspaceFiles = Array.Empty<WorkspaceFile>();
            _workspaceTreeItems.Clear();
            ResetWorkspaceExplorer();
            if (persist)
            {
                _workspaceSettings.SaveLastFolder(_workspaceRoot);
            }
            _logger.LogInformation($"Workspace folder: {_workspaceRoot}");

            UpdateWorkspaceUi();
            await RefreshWorkspaceAsync(rebuildTree: true);
        }

        private void CloseWorkspaceFolder()
        {
            _workspaceIndexCts?.Cancel();
            CancelGitStatusRefresh();
            _workspaceRoot = null;
            _workspaceFiles = Array.Empty<WorkspaceFile>();
            _workspaceIndexedUtc = DateTime.MinValue;
            _workspaceTreeItems.Clear();
            ResetWorkspaceExplorer();
            _workspaceSettings.SaveLastFolder(null);
            UpdateWorkspaceUi();
            RefreshDiagramIndex();
            RerunWorkspaceSearchIfActive();
        }

        /// <summary>
        /// Re-indexes the workspace folder off the UI thread. With <paramref name="rebuildTree"/>
        /// the Explorer rescans too (WorkspaceExplorerService: tree, diagram counts, broken links;
        /// expanded folders collapse) and the previous tree stays visible until the new one is
        /// ready; Quick Open only needs the file list. If the Explorer scan fails, the plain
        /// WorkspaceIndexService tree is shown instead.
        /// </summary>
        private async Task RefreshWorkspaceAsync(bool rebuildTree)
        {
            var root = _workspaceRoot;
            if (root == null) return;

            _workspaceIndexCts?.Cancel();
            var cts = new CancellationTokenSource();
            _workspaceIndexCts = cts;
            _isWorkspaceIndexing = true;
            UpdateWorkspaceUi();

            try
            {
                // Explorer tree (MainWindow.WorkspaceExplorer.cs); null when the scan failed
                var snapshot = rebuildTree ? await ScanWorkspaceExplorerAsync(root, cts.Token) : null;

                var (files, tree) = await Task.Run(() =>
                {
                    var indexed = WorkspaceIndexService.IndexFiles(root, cancellationToken: cts.Token);
                    var nodes = rebuildTree && snapshot == null ? WorkspaceIndexService.BuildTree(root, indexed) : null;
                    return (indexed, nodes);
                }, cts.Token);

                if (cts.IsCancellationRequested || !string.Equals(root, _workspaceRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _workspaceFiles = files;
                _workspaceIndexedUtc = DateTime.UtcNow;
                if (snapshot != null)
                {
                    ApplyExplorerSnapshot(snapshot);
                }
                else if (tree != null)
                {
                    _explorerSnapshot = null;
                    _workspaceTreeItems.Clear();
                    foreach (var node in tree)
                    {
                        _workspaceTreeItems.Add(new WorkspaceTreeItem(node));
                    }
                }

                if (rebuildTree)
                {
                    // Git badges for the new rows, in the background (MainWindow.GitDiff.cs)
                    RefreshGitStatusSoon(immediate: true);
                }

                // The Diagrams view re-indexes and an active search re-runs against the new file list
                RefreshDiagramIndex();
                RerunWorkspaceSearchIfActive();
                _logger.LogDebug($"Indexed {files.Count} workspace file(s) in {root}");
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer refresh or the folder was closed
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to index workspace {root}: {ex.Message}", ex);
            }
            finally
            {
                if (ReferenceEquals(_workspaceIndexCts, cts))
                {
                    _isWorkspaceIndexing = false;
                    UpdateWorkspaceUi();
                }
            }
        }

        /// <summary>Starts a background re-index for Quick Open when the file list is getting old.</summary>
        private void RefreshWorkspaceIndexIfStale()
        {
            if (_workspaceRoot == null || _isWorkspaceIndexing) return;
            if (DateTime.UtcNow - _workspaceIndexedUtc < WorkspaceIndexMaxAge) return;

            _ = RefreshWorkspaceFilesForQuickOpenAsync();
        }

        private async Task RefreshWorkspaceFilesForQuickOpenAsync()
        {
            try
            {
                await RefreshWorkspaceAsync(rebuildTree: false);
                if (IsCommandOverlayOpen && QuickOpenCard.Visibility == Visibility.Visible)
                {
                    UpdateQuickOpenResults();
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Background workspace refresh failed: {ex.Message}");
            }
        }

        private void UpdateWorkspaceUi()
        {
            var hasFolder = _workspaceRoot != null;
            var hasFiles = _workspaceTreeItems.Count > 0;
            var isFiltering = hasFolder && !string.IsNullOrWhiteSpace(_explorerFilterQuery);

            CloseFolderMenuItem.IsEnabled = hasFolder;
            WorkspaceHeader.Visibility = hasFolder ? Visibility.Visible : Visibility.Collapsed;
            WorkspaceExplorerFilterBox.Visibility = hasFolder && (_explorerSnapshot != null || isFiltering) ? Visibility.Visible : Visibility.Collapsed;
            WorkspaceTreeView.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
            WorkspaceEmptyState.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;
            WorkspaceOpenFolderButton.Visibility = hasFolder ? Visibility.Collapsed : Visibility.Visible;
            WorkspaceExplorerCollapseAllButton.IsEnabled = hasFiles;

            if (hasFolder)
            {
                var name = Path.GetFileName(_workspaceRoot!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                WorkspaceFolderNameText.Text = string.IsNullOrEmpty(name) ? _workspaceRoot : name.ToUpperInvariant();
                ToolTipService.SetToolTip(WorkspaceFolderNameText, _workspaceRoot);
                WorkspaceEmptyText.Text = isFiltering && !hasFiles
                    ? $"No files match '{_explorerFilterQuery}'"
                    : _isWorkspaceIndexing
                        ? "Loading files…"
                        : "No Markdown or Mermaid files in this folder";
            }
            else
            {
                WorkspaceFolderNameText.Text = string.Empty;
                WorkspaceEmptyText.Text = "Open a folder to browse its Markdown and Mermaid files";
            }

            UpdateBrokenLinksStrip();
            UpdateExplorerStatusText();
        }

        private void WorkspaceTreeView_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
        {
            if (args.InvokedItem is not WorkspaceTreeItem item) return;

            if (item.IsFolder)
            {
                // Single click on a folder row expands / collapses it
                if (sender.ContainerFromItem(item) is TreeViewItem container)
                {
                    container.IsExpanded = !container.IsExpanded;
                }
                return;
            }

            _ = OpenWorkspaceFileAsync(item.FullPath, lineNumber: null);
        }

        /// <summary>
        /// Opens <paramref name="path"/> in a tab (or switches to its tab) and, with a line number,
        /// shows the editor scrolled to that 1-based line with the line selected.
        /// </summary>
        private async Task OpenWorkspaceFileAsync(string path, int? lineNumber)
        {
            try
            {
                if (!await ConfirmBuilderChangesHandledAsync())
                {
                    return;
                }

                await OpenFileInTabAsync(path);

                if (lineNumber is > 0)
                {
                    JumpToEditorLine(lineNumber.Value);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to open workspace file '{path}': {ex.Message}", ex);
                await ShowMessageAsync("Open Error", ex is InvalidDataException ? ex.Message : $"Failed to open the file:\n{ex.Message}");
            }
        }

        #endregion

        #region Sidebar view switcher (Files | Search | Diagrams | Outline)

        private void SidebarFilesTab_Click(object sender, RoutedEventArgs e) => SetSidebarView(WorkspaceSettingsService.FilesView);

        private void SidebarSearchTab_Click(object sender, RoutedEventArgs e)
        {
            SetSidebarView(WorkspaceSettingsService.SearchView);
            FocusSidebarTextBox(WorkspaceSearchTextBox);
        }

        private void SidebarDiagramsTab_Click(object sender, RoutedEventArgs e) => SetSidebarView(WorkspaceSettingsService.DiagramsView);

        private void SidebarOutlineTab_Click(object sender, RoutedEventArgs e) => SetSidebarView(WorkspaceSettingsService.OutlineView);

        /// <summary>View > Sidebar View > Files: shows the sidebar on the Files view.</summary>
        private void FilesMenuItem_Click(object sender, RoutedEventArgs e) => ShowSidebarView(WorkspaceSettingsService.FilesView);

        /// <summary>View > Sidebar View > Search (Ctrl+Shift+F): the sidebar Search view with the query box focused.</summary>
        private void SearchViewMenuItem_Click(object sender, RoutedEventArgs e) => ShowWorkspaceSearch();

        /// <summary>View > Sidebar View > Diagrams: the cross-file diagram index.</summary>
        private void DiagramsViewMenuItem_Click(object sender, RoutedEventArgs e) => ShowSidebarView(WorkspaceSettingsService.DiagramsView);

        /// <summary>View > Sidebar View > Outline: shows the sidebar on the Outline view.</summary>
        private void OutlineViewMenuItem_Click(object sender, RoutedEventArgs e) => ShowSidebarView(WorkspaceSettingsService.OutlineView);

        private void ShowSidebarView(string view)
        {
            SetSidebarView(view);
            if (!_isOutlineOpen)
            {
                SetOutlineOpen(true);
            }
            if (_sidebarView == WorkspaceSettingsService.DiagramsView)
            {
                EnsureDiagramIndexFresh();
            }
        }

        /// <summary>Shows one of the four sidebar views and remembers it (Workspace.SidebarView).</summary>
        private void SetSidebarView(string view)
        {
            view = WorkspaceSettingsService.NormalizeSidebarView(view);
            var changed = !string.Equals(_sidebarView, view, StringComparison.Ordinal);
            _sidebarView = view;
            UpdateSidebarView();
            if (!changed) return;

            _workspaceSettings.SaveSidebarView(view);
            if (view == WorkspaceSettingsService.OutlineView)
            {
                // Edits made while another view was shown are reflected right away
                _outlineSnapshot = null;
                RefreshOutline();
            }
            else if (view == WorkspaceSettingsService.DiagramsView)
            {
                EnsureDiagramIndexFresh();
            }
        }

        private void UpdateSidebarView()
        {
            var files = _sidebarView == WorkspaceSettingsService.FilesView;
            var search = _sidebarView == WorkspaceSettingsService.SearchView;
            var diagrams = _sidebarView == WorkspaceSettingsService.DiagramsView;
            var outline = !files && !search && !diagrams;

            WorkspaceFilesView.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
            WorkspaceSearchView.Visibility = search ? Visibility.Visible : Visibility.Collapsed;
            DiagramIndexView.Visibility = diagrams ? Visibility.Visible : Visibility.Collapsed;
            OutlineView.Visibility = outline ? Visibility.Visible : Visibility.Collapsed;

            // Clicking the already-selected segment must not uncheck it
            SidebarFilesTab.IsChecked = files;
            SidebarSearchTab.IsChecked = search;
            SidebarDiagramsTab.IsChecked = diagrams;
            SidebarOutlineTab.IsChecked = outline;
            FilesMenuItem.IsChecked = files;
            SearchViewMenuItem.IsChecked = search;
            DiagramsViewMenuItem.IsChecked = diagrams;
            OutlineViewMenuItem.IsChecked = outline;

            SidebarTitleText.Text = files ? "Explorer" : search ? "Search" : diagrams ? "Diagrams" : "Outline";
            SyncWorkspaceExplorerMenuItem();
        }

        private void FocusSidebarTextBox(TextBox textBox)
        {
            // Focus after the view has been laid out
            DispatcherQueue.TryEnqueue(() =>
            {
                textBox.Focus(FocusState.Programmatic);
                textBox.SelectAll();
            });
        }

        #endregion
    }
}
