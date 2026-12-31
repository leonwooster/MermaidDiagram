// MainWindow.Workspace.cs
// Partial class for MainWindow containing the folder workspace: File > Open Folder… / Close
// Folder (remembered in Data\settings.json and reopened on startup if it still exists), the
// Files view of the left sidebar (folder tree of .md / .mmd / .mermaid files, single click opens
// or focuses the file's tab, Refresh), and the Files | Outline switcher. File discovery and the
// tree live in WorkspaceIndexService; Quick Open and Search in Workspace use the same index
// (MainWindow.QuickOpen.cs). Git status badges on the tree rows and Compare with HEAD / Saved
// File are in MainWindow.GitDiff.cs.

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

        private readonly WorkspaceSettingsService _workspaceSettings = new();
        private readonly ObservableCollection<WorkspaceTreeItem> _workspaceTreeItems = new();

        /// <summary>Open workspace folder; null when none.</summary>
        private string? _workspaceRoot;
        private IReadOnlyList<WorkspaceFile> _workspaceFiles = Array.Empty<WorkspaceFile>();
        private DateTime _workspaceIndexedUtc = DateTime.MinValue;
        private CancellationTokenSource? _workspaceIndexCts;
        private bool _isWorkspaceIndexing;

        /// <summary>True when the sidebar shows Files, false for Outline.</summary>
        private bool _isFilesViewSelected;

        private void InitializeWorkspace()
        {
            WorkspaceTreeView.ItemsSource = _workspaceTreeItems;
            _isFilesViewSelected = _workspaceSettings.LoadSidebarView() == WorkspaceSettingsService.FilesView;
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
            CleanupGitStatus();
            CleanupQuickOpen();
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

                SelectSidebarView(files: true);
                if (!_isOutlineOpen)
                {
                    SetOutlineOpen(true);
                }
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
            _workspaceSettings.SaveLastFolder(null);
            UpdateWorkspaceUi();
        }

        /// <summary>
        /// Re-indexes the workspace folder off the UI thread. With <paramref name="rebuildTree"/>
        /// the Files tree is rebuilt too (expanded folders collapse); Quick Open only needs the
        /// file list.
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
                var (files, tree) = await Task.Run(() =>
                {
                    var indexed = WorkspaceIndexService.IndexFiles(root, cancellationToken: cts.Token);
                    var nodes = rebuildTree ? WorkspaceIndexService.BuildTree(root, indexed) : null;
                    return (indexed, nodes);
                }, cts.Token);

                if (cts.IsCancellationRequested || !string.Equals(root, _workspaceRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _workspaceFiles = files;
                _workspaceIndexedUtc = DateTime.UtcNow;
                if (tree != null)
                {
                    _workspaceTreeItems.Clear();
                    foreach (var node in tree)
                    {
                        _workspaceTreeItems.Add(new WorkspaceTreeItem(node));
                    }

                    // Git badges for the new rows, in the background (MainWindow.GitDiff.cs)
                    RefreshGitStatusSoon(immediate: true);
                }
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

            CloseFolderMenuItem.IsEnabled = hasFolder;
            WorkspaceHeader.Visibility = hasFolder ? Visibility.Visible : Visibility.Collapsed;
            WorkspaceTreeView.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
            WorkspaceEmptyState.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;
            WorkspaceOpenFolderButton.Visibility = hasFolder ? Visibility.Collapsed : Visibility.Visible;

            if (hasFolder)
            {
                var name = Path.GetFileName(_workspaceRoot!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                WorkspaceFolderNameText.Text = string.IsNullOrEmpty(name) ? _workspaceRoot : name.ToUpperInvariant();
                ToolTipService.SetToolTip(WorkspaceFolderNameText, _workspaceRoot);
                WorkspaceEmptyText.Text = _isWorkspaceIndexing
                    ? "Loading files…"
                    : "No Markdown or Mermaid files in this folder";
            }
            else
            {
                WorkspaceFolderNameText.Text = string.Empty;
                WorkspaceEmptyText.Text = "No folder open";
            }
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

        #region Sidebar view switcher (Files | Outline)

        private void SidebarFilesTab_Click(object sender, RoutedEventArgs e) => SelectSidebarView(files: true);

        private void SidebarOutlineTab_Click(object sender, RoutedEventArgs e) => SelectSidebarView(files: false);

        /// <summary>View > Sidebar View > Files: shows the sidebar on the Files view.</summary>
        private void FilesMenuItem_Click(object sender, RoutedEventArgs e) => ShowSidebarView(files: true);

        /// <summary>View > Sidebar View > Outline: shows the sidebar on the Outline view.</summary>
        private void OutlineViewMenuItem_Click(object sender, RoutedEventArgs e) => ShowSidebarView(files: false);

        private void ShowSidebarView(bool files)
        {
            SelectSidebarView(files);
            if (!_isOutlineOpen)
            {
                SetOutlineOpen(true);
            }
        }

        private void SelectSidebarView(bool files)
        {
            var changed = _isFilesViewSelected != files;
            _isFilesViewSelected = files;
            UpdateSidebarView();
            if (!changed) return;

            _workspaceSettings.SaveSidebarView(files ? WorkspaceSettingsService.FilesView : WorkspaceSettingsService.OutlineView);
            if (!files)
            {
                // Edits made while the Files view was shown are reflected right away
                _outlineSnapshot = null;
                RefreshOutline();
            }
        }

        private void UpdateSidebarView()
        {
            WorkspaceFilesView.Visibility = _isFilesViewSelected ? Visibility.Visible : Visibility.Collapsed;
            OutlineView.Visibility = _isFilesViewSelected ? Visibility.Collapsed : Visibility.Visible;

            // Clicking the already-selected segment must not uncheck it
            SidebarFilesTab.IsChecked = _isFilesViewSelected;
            SidebarOutlineTab.IsChecked = !_isFilesViewSelected;
            FilesMenuItem.IsChecked = _isFilesViewSelected;
            OutlineViewMenuItem.IsChecked = !_isFilesViewSelected;
        }

        #endregion
    }
}
