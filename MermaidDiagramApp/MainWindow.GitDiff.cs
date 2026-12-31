// MainWindow.GitDiff.cs
// Partial class for MainWindow containing the Git integration of the Files sidebar: status badges
// (M / S / U / D / R / !) refreshed in the background when a workspace is opened or refreshed and
// after every save, the file context menu (Open, Compare with HEAD / Saved File, Copy Path, Reveal
// in File Explorer), and the Compare dialog (File > Compare with HEAD / Saved File for the active
// tab). Git calls live in GitWorkspaceStatusService (read-only, timeout, never throws); the diff
// in MarkdownDiffService. The diff is shown as a themed, virtualized list (DiffRowItem) rather
// than a WebView2 inside the ContentDialog, which sizes unreliably there.

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Git status badges

        /// <summary>Saves often come in bursts (Save All, auto-reload): one git status run per burst.</summary>
        private static readonly TimeSpan GitStatusRefreshDelay = TimeSpan.FromMilliseconds(400);

        /// <summary>Unchanged lines kept around each change when "Changes only" is on.</summary>
        private const int DiffContextLines = 3;

        private readonly GitWorkspaceStatusService _gitWorkspaceStatusService = new();
        private GitWorkspaceStatus _gitWorkspaceStatus = GitWorkspaceStatus.Empty;
        private CancellationTokenSource? _gitStatusCts;
        private WorkspaceTreeItem? _contextWorkspaceItem;
        private DiffResult? _currentDiff;

        /// <summary>
        /// Re-reads <c>git status</c> for the workspace folder off the UI thread and updates the
        /// badges. Superseded runs are cancelled; nothing happens without a workspace or outside a repository.
        /// </summary>
        private void RefreshGitStatusSoon(bool immediate)
        {
            if (_workspaceRoot == null || _isClosed) return;

            CancelGitStatusRefresh();
            var cts = new CancellationTokenSource();
            _gitStatusCts = cts;
            _ = RefreshGitStatusAsync(_workspaceRoot, immediate ? TimeSpan.Zero : GitStatusRefreshDelay, cts);
        }

        private async Task RefreshGitStatusAsync(string root, TimeSpan delay, CancellationTokenSource cts)
        {
            try
            {
                if (delay > TimeSpan.Zero) await Task.Delay(delay, cts.Token);

                var status = await Task.Run(() => _gitWorkspaceStatusService.GetWorkspaceStatusAsync(root, cts.Token), cts.Token);

                // Back on the UI thread; the folder may have been closed or switched meanwhile
                if (cts.IsCancellationRequested || _isClosed
                    || !string.Equals(root, _workspaceRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _gitWorkspaceStatus = status;
                ApplyGitStatusToTree();
                if (status.IsRepository)
                {
                    _logger.LogDebug($"Git status: {status.Files.Count} changed file(s) under {root}");
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded or the folder was closed
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Git status refresh failed: {ex.Message}");
            }
            finally
            {
                if (ReferenceEquals(_gitStatusCts, cts))
                {
                    _gitStatusCts = null;
                }
                cts.Dispose();
            }
        }

        private void ApplyGitStatusToTree()
        {
            foreach (var item in _workspaceTreeItems)
            {
                item.ApplyGitStatus(_gitWorkspaceStatus);
            }
        }

        private void CancelGitStatusRefresh()
        {
            try
            {
                _gitStatusCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already finished
            }
            _gitStatusCts = null;
            _gitWorkspaceStatus = GitWorkspaceStatus.Empty;
        }

        private void CleanupGitStatus() => CancelGitStatusRefresh();

        #endregion

        #region Files sidebar context menu

        /// <summary>Remembers which row was right-clicked (or Shift+F10'd) and shapes the menu for it.</summary>
        private void WorkspaceTreeView_ContextRequested(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs args)
        {
            _contextWorkspaceItem = (args.OriginalSource as FrameworkElement)?.DataContext as WorkspaceTreeItem;
            if (_contextWorkspaceItem == null)
            {
                // Empty space below the rows: no menu
                args.Handled = true;
                return;
            }

            var isFile = !_contextWorkspaceItem.IsFolder;
            WorkspaceOpenMenuItem.Visibility = isFile ? Visibility.Visible : Visibility.Collapsed;
            WorkspaceCompareMenuItem.Visibility = isFile ? Visibility.Visible : Visibility.Collapsed;
            WorkspaceContextSeparator.Visibility = isFile ? Visibility.Visible : Visibility.Collapsed;
        }

        private void WorkspaceOpenMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_contextWorkspaceItem is { IsFolder: false } item)
            {
                _ = OpenWorkspaceFileAsync(item.FullPath, lineNumber: null);
            }
        }

        private void WorkspaceCompareMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_contextWorkspaceItem is { IsFolder: false } item)
            {
                _ = CompareFileWithBaselineAsync(item.FullPath);
            }
        }

        private async void WorkspaceCopyPathMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_contextWorkspaceItem == null) return;
            if (await _clipboardService.CopyTextToClipboardAsync(_contextWorkspaceItem.FullPath))
            {
                ShowStatusNote("Path copied");
            }
        }

        private void WorkspaceRevealMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextWorkspaceItem;
            if (item == null) return;
            try
            {
                var arguments = item.IsFolder ? $"\"{item.FullPath}\"" : $"/select,\"{item.FullPath}\"";
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Could not reveal '{item.FullPath}': {ex.Message}");
            }
        }

        #endregion

        #region Compare with HEAD / Saved File

        /// <summary>File / View menu: compares the active tab's editor text with HEAD (or the saved file).</summary>
        private void CompareWithHead_Click(object sender, RoutedEventArgs e)
        {
            var path = _tabService.ActiveTab?.FilePath;
            if (string.IsNullOrEmpty(path))
            {
                _ = ShowMessageAsync("Compare with HEAD / Saved File", "Save the document first: an untitled document has nothing to compare with.");
                return;
            }
            _ = CompareFileWithBaselineAsync(path);
        }

        /// <summary>
        /// Compares <paramref name="filePath"/> — its open tab's editor text when it is open, else the
        /// file on disk — with the committed version (HEAD). Files that aren't in HEAD (untracked,
        /// newly added, no repository) are compared with the saved file instead.
        /// </summary>
        private async Task CompareFileWithBaselineAsync(string filePath)
        {
            try
            {
                SyncEditorToActiveTab();
                var tab = _tabService.Tabs.FirstOrDefault(t => string.Equals(t.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
                var isActive = tab != null && tab.Id == _tabService.ActiveTab?.Id;
                string? current = isActive ? CodeEditor.Text : tab?.EditorContent;
                var hasUnsavedChanges = tab?.IsDirty == true;

                var saved = File.Exists(filePath) ? await File.ReadAllTextAsync(filePath, Encoding.UTF8) : null;
                current ??= saved;

                var head = await _gitWorkspaceStatusService.GetHeadFileContentAsync(filePath);
                string baseline;
                string baselineLabel;
                if (head != null)
                {
                    baseline = head;
                    baselineLabel = "HEAD";
                }
                else if (saved != null && hasUnsavedChanges)
                {
                    baseline = saved;
                    baselineLabel = "Saved file";
                }
                else
                {
                    await ShowMessageAsync("Compare with HEAD / Saved File",
                        saved == null
                            ? $"{Path.GetFileName(filePath)} was not found on disk."
                            : $"{Path.GetFileName(filePath)} isn't committed in a Git repository and has no unsaved changes, so there is nothing to compare.");
                    return;
                }

                var currentLabel = tab == null ? "Working copy" : hasUnsavedChanges ? "Editor (unsaved)" : "Editor";
                var diff = MarkdownDiffService.ComputeDiff(baseline, current ?? string.Empty, baselineLabel, currentLabel);
                await ShowDiffDialogAsync(filePath, diff);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Compare failed for '{filePath}': {ex.Message}", ex);
                await ShowMessageAsync("Compare with HEAD / Saved File", $"The comparison failed:\n{ex.Message}");
            }
        }

        private async Task ShowDiffDialogAsync(string filePath, DiffResult diff, bool offerVisualDiff = false)
        {
            if (IsContentDialogOpen()) return;

            _currentDiff = diff;
            _gitDiffVisualDiffRequested = false;
            // Text compare of a Mermaid document (InfoBar Compare): "Visual diff" opens Diagram History
            GitDiffDialog.PrimaryButtonText = offerVisualDiff ? "Visual diff" : string.Empty;
            GitDiffDialog.Title = $"Compare: {Path.GetFileName(filePath)}";
            GitDiffLabelsText.Text = $"{diff.LeftLabel}  →  {diff.RightLabel}";
            GitDiffAddedText.Text = $"+{diff.Summary.AddedLines}";
            GitDiffRemovedText.Text = $"−{diff.Summary.RemovedLines}";
            GitDiffNoChangesText.Visibility = diff.Summary.HasChanges ? Visibility.Collapsed : Visibility.Visible;
            GitDiffListView.Visibility = diff.Summary.HasChanges ? Visibility.Visible : Visibility.Collapsed;
            GitDiffDialog.IsSecondaryButtonEnabled = diff.Summary.HasChanges;
            UpdateDiffRows();

            await PrepareDialog(GitDiffDialog).ShowAsync();
            _currentDiff = null;
            GitDiffListView.ItemsSource = null;
            GitDiffDialog.PrimaryButtonText = string.Empty;

            if (offerVisualDiff && _gitDiffVisualDiffRequested)
            {
                _gitDiffVisualDiffRequested = false;
                await OpenDiagramHistoryAsync(DiagramHistoryAfterDisk);
            }
        }

        /// <summary>
        /// The Compare dialog in text-compare mode (InfoBar Compare): <paramref name="left"/> vs
        /// <paramref name="right"/> with the given labels, through MarkdownDiffService.
        /// </summary>
        private Task ShowTextCompareAsync(string filePath, string leftLabel, string left, string rightLabel, string right, bool offerVisualDiff)
        {
            var diff = MarkdownDiffService.ComputeDiff(left ?? string.Empty, right ?? string.Empty, leftLabel, rightLabel);
            return ShowDiffDialogAsync(filePath, diff, offerVisualDiff);
        }

        private bool _gitDiffVisualDiffRequested;

        private void GitDiffDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            // The dialog closes; ShowDiffDialogAsync then opens Diagram History (one dialog at a time)
            _gitDiffVisualDiffRequested = true;
        }

        private void UpdateDiffRows()
        {
            if (_currentDiff == null) return;
            var changesOnly = GitDiffChangesOnlyCheckBox.IsChecked == true;
            GitDiffListView.ItemsSource = DiffRowItem.BuildRows(_currentDiff, changesOnly ? DiffContextLines : null);
        }

        private void GitDiffChangesOnlyCheckBox_Click(object sender, RoutedEventArgs e) => UpdateDiffRows();

        /// <summary>Copies the diff as unified diff text and keeps the dialog open.</summary>
        private async void GitDiffDialog_SecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            args.Cancel = true;
            var diff = _currentDiff;
            if (diff == null) return;

            var deferral = args.GetDeferral();
            try
            {
                var copied = await _clipboardService.CopyTextToClipboardAsync(MarkdownDiffService.FormatUnifiedDiff(diff));
                GitDiffCopiedText.Visibility = copied ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Could not copy the diff: {ex.Message}");
            }
            finally
            {
                deferral.Complete();
            }
        }

        private void GitDiffDialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args)
        {
            GitDiffCopiedText.Visibility = Visibility.Collapsed;
        }

        #endregion
    }
}
