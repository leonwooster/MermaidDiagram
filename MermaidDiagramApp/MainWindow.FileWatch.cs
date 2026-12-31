// MainWindow.FileWatch.cs
// Partial class for MainWindow that keeps every open file in sync with the disk.
// FileChangeMonitor watches all open tabs' files (one FileSystemWatcher per folder, per-file
// debounce, atomic-save / rename-replace and buffer-overflow safe); files are also re-checked
// when the window is activated (network drives, missed events). Each settled change is decided
// by ReloadDecision on content hashes:
//   • no unsaved edits  → reload silently (editor caret/scroll and preview scroll kept);
//                         background tabs get the new text and render when activated
//   • unsaved edits     → never overwritten: per-tab "Reload from disk / Keep my changes" InfoBar
//   • our own save      → ignored (hash of what we wrote)
//   • deleted / moved   → per-tab "Save / Close tab" InfoBar

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        #region External file changes

        /// <summary>
        /// Reads attempted when reloading a changed file. Editors that save via temp file +
        /// rename briefly leave the file missing or locked, so failed reads are retried.
        /// </summary>
        private const int FileReloadMaxAttempts = 5;

        /// <summary>Window activation re-checks all files at most this often.</summary>
        private static readonly TimeSpan ActivationRecheckInterval = TimeSpan.FromSeconds(2);

        private FileChangeMonitor? _fileChangeMonitor;
        private readonly Dictionary<string, FileChangeKind> _pendingFileChanges = new(StringComparer.OrdinalIgnoreCase);
        private bool _isProcessingFileChanges;
        private long _lastActivationRecheckTicks;

        private void InitializeFileWatching()
        {
            _fileChangeMonitor = new FileChangeMonitor();
            _fileChangeMonitor.FileChanged += FileChangeMonitor_FileChanged;
            _fileChangeMonitor.WatcherRecovered += FileChangeMonitor_WatcherRecovered;
            Activated += MainWindow_ActivatedForFileWatch;

            _tabService.TabAdded += OnTabSetChangedForFileWatch;
            _tabService.TabClosed += OnTabSetChangedForFileWatch;
        }

        private void OnTabSetChangedForFileWatch(object? sender, TabChangedEventArgs e) => SyncWatchedFiles();

        /// <summary>Watches exactly the files of the open tabs (Untitled tabs have none).</summary>
        private void SyncWatchedFiles()
        {
            if (_fileChangeMonitor == null || _isClosed) return;
            try
            {
                _fileChangeMonitor.SetWatchedFiles(_tabService.Tabs
                    .Select(tab => tab.FilePath)
                    .Where(path => !string.IsNullOrEmpty(path)));
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to update watched files: {ex.Message}");
            }
        }

        // Thread pool: queue for the UI thread, coalescing repeated notifications per file
        private void FileChangeMonitor_FileChanged(object? sender, FileChangeEventArgs e)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isClosed) return;
                _pendingFileChanges[e.Path] = e.Kind;
                _ = ProcessPendingFileChangesAsync();
            });
        }

        private void FileChangeMonitor_WatcherRecovered(object? sender, string details)
        {
            _logger.LogWarning($"File watcher recovered after an error ({details}); re-checking open files");
        }

        private void MainWindow_ActivatedForFileWatch(object sender, WindowActivatedEventArgs args)
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated || _isClosed) return;

            var now = Environment.TickCount64;
            if (now - _lastActivationRecheckTicks < ActivationRecheckInterval.TotalMilliseconds) return;
            _lastActivationRecheckTicks = now;

            // Changes on network shares or while the app was suspended may never raise events
            _fileChangeMonitor?.RequestCheckAll();
        }

        /// <summary>Handles queued changes one at a time on the UI thread.</summary>
        private async Task ProcessPendingFileChangesAsync()
        {
            if (_isProcessingFileChanges) return;
            _isProcessingFileChanges = true;
            try
            {
                while (!_isClosed && _pendingFileChanges.Count > 0)
                {
                    var next = _pendingFileChanges.First();
                    var path = next.Key;
                    var kind = next.Value;
                    _pendingFileChanges.Remove(path);
                    try
                    {
                        await HandleExternalFileChangeAsync(path, kind);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError($"Error handling external change to '{path}': {ex.Message}", ex);
                    }
                }
            }
            finally
            {
                _isProcessingFileChanges = false;
            }
        }

        private async Task HandleExternalFileChangeAsync(string path, FileChangeKind kind)
        {
            var tab = _tabService.FindTabByFilePath(path);
            if (tab == null) return;

            var isActiveTab = tab.Id == _tabService.ActiveTab?.Id;

            if (kind == FileChangeKind.Deleted && !await Task.Run(() => File.Exists(path)))
            {
                if (tab.ExternalChange != ExternalChangeState.Deleted)
                {
                    _logger.LogInformation($"'{tab.FileName}' was deleted or moved on disk");
                    tab.ExternalChange = ExternalChangeState.Deleted;
                    UpdateTabDirtyIndicator(tab.Id);
                    if (isActiveTab) UpdateExternalChangeBar();
                }
                return;
            }

            if (IsDiagramBuilderFile(path))
            {
                await HandleDiagramBuilderFileChangeAsync(tab, isActiveTab);
                return;
            }

            if (!IsTextDocument(path)) return;

            var content = await ReadFileWithRetryAsync(path);
            if (content == null) return; // locked / vanished again: the next event or activation re-checks

            // The file is back (e.g. restored from the recycle bin or the move was undone)
            var cameBack = tab.ExternalChange == ExternalChangeState.Deleted;
            if (cameBack)
            {
                tab.ExternalChange = ExternalChangeState.None;
            }

            if (isActiveTab)
            {
                SyncEditorToActiveTab();
            }

            var diskHash = ContentHasher.Hash(content);
            var action = ReloadDecision.Decide(tab.IsDirty, diskHash, tab.LastKnownDiskHash, ContentHasher.Hash(tab.EditorContent));
            _logger.LogDebug($"External change to '{tab.FileName}': {action}");

            switch (action)
            {
                case ReloadAction.Ignore:
                    tab.LastKnownDiskHash = diskHash;
                    if (cameBack || (tab.ExternalChange == ExternalChangeState.Modified && !tab.IsDirty))
                    {
                        tab.ExternalChange = ExternalChangeState.None;
                    }
                    break;

                case ReloadAction.MarkClean:
                    tab.LastKnownDiskHash = diskHash;
                    tab.ExternalChange = ExternalChangeState.None;
                    _tabService.MarkDirty(tab.Id, false);
                    // Clean tab: what is on disk is what the user sees, so it may be auto-exported
                    TriggerAutoExport(path, AutoExportTrigger.ExternalChange, diskHash);
                    break;

                case ReloadAction.AutoReload:
                    await ApplyDiskContentAsync(tab, content, diskHash);
                    ShowStatusNote($"Reloaded {tab.FileName} (changed on disk)");
                    TriggerAutoExport(path, AutoExportTrigger.ExternalChange, diskHash);
                    break;

                case ReloadAction.Conflict:
                    _logger.LogInformation($"'{tab.FileName}' changed on disk while it has unsaved changes; asking the user");
                    tab.ExternalChange = ExternalChangeState.Modified;
                    break;
            }

            UpdateTabDirtyIndicator(tab.Id);
            if (isActiveTab) UpdateExternalChangeBar();
        }

        /// <summary>
        /// Replaces a tab's text with the disk version and marks it clean. For the active tab the
        /// editor caret line and scroll offset are kept (clamped to the new length) and the preview
        /// re-renders in place, keeping its scroll position; a background tab just gets the new
        /// text and renders when it is activated.
        /// </summary>
        private async Task ApplyDiskContentAsync(TabState tab, string content, string diskHash)
        {
            _tabService.UpdateTabContent(tab.Id, content);
            _tabService.MarkDirty(tab.Id, false);
            tab.LastKnownDiskHash = diskHash;
            tab.ExternalChange = ExternalChangeState.None;

            var isActiveTab = tab.Id == _tabService.ActiveTab?.Id;
            if (!isActiveTab)
            {
                tab.EditorFirstLine = ReloadViewState.ClampLine(tab.EditorFirstLine, ReloadViewState.CountLines(content));
                _logger.LogInformation($"Background tab '{tab.FileName}' reloaded from disk; it renders when activated");

                // Split Compare shows this tab: re-render it from the new text (MainWindow.SplitCompare.cs)
                OnTabContentReloadedForCompare(tab.Id);
                return;
            }

            CaptureEditorViewState(tab);
            SetEditorTextProgrammatically(content);
            RestoreEditorViewState(tab);

            // Same document: the page keeps the current preview scroll for an in-place re-render
            _lastPreviewedCode = null;
            await UpdatePreview();

            // While presenting, the slides are rebuilt from the new text at the same index (MainWindow.Presentation.cs)
            await ResendPresentationDeckAsync();
            _logger.LogInformation($"'{tab.FileName}' reloaded from disk");
        }

        private async Task HandleDiagramBuilderFileChangeAsync(TabState tab, bool isActiveTab)
        {
            var builderDirty = isActiveTab && _isBuilderVisible && DiagramCanvasControl?.ViewModel.HasUnsavedChanges == true;
            if (tab.IsDirty || builderDirty)
            {
                tab.ExternalChange = ExternalChangeState.Modified;
                UpdateTabDirtyIndicator(tab.Id);
                if (isActiveTab) UpdateExternalChangeBar();
                return;
            }

            tab.ExternalChange = ExternalChangeState.None;
            UpdateTabDirtyIndicator(tab.Id);
            if (isActiveTab)
            {
                await ReloadDiagramBuilderFileAsync(tab.FilePath, tab);
                UpdateExternalChangeBar();
            }
        }

        private async Task ReloadDiagramBuilderFileAsync(string path, TabState tab)
        {
            if (DiagramCanvasControl == null) return;

            var diagramFile = await _diagramFileService.LoadDiagramAsync(path);
            if (diagramFile == null) return;

            DiagramCanvasControl.ShowLoading();
            DiagramCanvasControl.ClearVisuals();
            DiagramCanvasControl.ViewModel.ClearCanvas();
            await Task.Delay(50); // let the loading indicator render
            _diagramFileService.RestoreDiagram(diagramFile, DiagramCanvasControl.ViewModel);
            DiagramCanvasControl.ViewModel.MarkAsSaved();
            await Task.Delay(150);
            DiagramCanvasControl.HideLoading();
            DiagramCanvasControl.Focus(FocusState.Programmatic);

            _tabService.UpdateTabContent(tab.Id, diagramFile.MermaidCode);
            _tabService.MarkDirty(tab.Id, false);
            UpdateTabDirtyIndicator(tab.Id);
            SetEditorTextProgrammatically(diagramFile.MermaidCode);
            _lastPreviewedCode = null;
            await UpdatePreview();
            _logger.LogInformation("Diagram Builder file reloaded successfully");
        }

        /// <summary>
        /// Reads a file, retrying with a short backoff while it is missing or locked (the window
        /// between delete and rename of an atomic save). Returns null if it stays unreadable.
        /// </summary>
        private async Task<string?> ReadFileWithRetryAsync(string path)
        {
            for (var attempt = 1; attempt <= FileReloadMaxAttempts; attempt++)
            {
                try
                {
                    if (!File.Exists(path))
                    {
                        throw new FileNotFoundException("File is temporarily missing", path);
                    }
                    return await File.ReadAllTextAsync(path);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    if (attempt == FileReloadMaxAttempts)
                    {
                        _logger.LogWarning($"Could not read changed file after {attempt} attempts: {ex.Message}");
                        return null;
                    }
                    await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt));
                }
            }
            return null;
        }

        /// <summary>Stops watching and drops queued changes (window closing).</summary>
        private void ShutdownFileWatching()
        {
            Activated -= MainWindow_ActivatedForFileWatch;
            _tabService.TabAdded -= OnTabSetChangedForFileWatch;
            _tabService.TabClosed -= OnTabSetChangedForFileWatch;
            _pendingFileChanges.Clear();

            if (_fileChangeMonitor != null)
            {
                _fileChangeMonitor.FileChanged -= FileChangeMonitor_FileChanged;
                _fileChangeMonitor.WatcherRecovered -= FileChangeMonitor_WatcherRecovered;
                _fileChangeMonitor.Dispose();
                _fileChangeMonitor = null;
                _logger.LogInformation("File watching stopped");
            }
        }

        #endregion

        #region External change InfoBar

        /// <summary>Shows or hides the per-tab InfoBar for the active tab's pending external change.</summary>
        private void UpdateExternalChangeBar()
        {
            if (ExternalChangeInfoBar == null) return;

            var tab = _tabService.ActiveTab;
            var state = tab?.ExternalChange ?? ExternalChangeState.None;
            if (tab == null || state == ExternalChangeState.None)
            {
                ExternalChangeInfoBar.IsOpen = false;
                return;
            }

            var name = $"“{tab.FileName}”";
            ExternalChangeInfoBar.Severity = InfoBarSeverity.Warning;
            if (state == ExternalChangeState.Deleted)
            {
                ExternalChangeInfoBar.Title = $"{name} was deleted or moved.";
                ExternalChangeInfoBar.Message = tab.IsDirty
                    ? "Your unsaved edits are still here. Save to write the file again."
                    : "The text is still open here. Save to write the file again.";
                ExternalChangePrimaryButton.Content = "Save";
                ExternalChangeSecondaryButton.Content = "Close tab";
                ExternalChangeCompareButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                ExternalChangeInfoBar.Title = $"{name} changed on disk";
                ExternalChangeInfoBar.Message = "You have unsaved edits. Nothing is lost until you choose.";
                ExternalChangePrimaryButton.Content = "Reload";
                ExternalChangeSecondaryButton.Content = "Keep Mine";
                ExternalChangeCompareButton.Visibility = Visibility.Visible;
            }

            ExternalChangeInfoBar.Tag = tab.Id;
            ExternalChangeInfoBar.IsOpen = true;
        }

        /// <summary>
        /// Compare: the file on disk vs the editor text in the Compare dialog (MarkdownDiffService).
        /// Mermaid documents get a "Visual diff" button that opens Diagram History with Before = the
        /// saved file. Compare never resolves the conflict: Reload / Keep Mine stay in the InfoBar.
        /// </summary>
        private async void ExternalChangeCompare_Click(object sender, RoutedEventArgs e)
        {
            var tab = GetExternalChangeBarTab();
            if (tab == null || string.IsNullOrEmpty(tab.FilePath)) return;

            try
            {
                var diskText = await ReadFileWithRetryAsync(tab.FilePath);
                if (diskText == null)
                {
                    ShowStatusNote($"Could not read {tab.FileName} from disk");
                    return;
                }

                var isActive = tab.Id == _tabService.ActiveTab?.Id;
                if (isActive) SyncEditorToActiveTab();
                var editorText = isActive ? CodeEditor.Text ?? string.Empty : tab.EditorContent ?? string.Empty;
                await ShowTextCompareAsync(tab.FilePath, "On disk", diskText, "Your edits", editorText,
                    offerVisualDiff: isActive && HasMermaidDiagrams(editorText));
            }
            catch (Exception ex)
            {
                _logger.LogError($"Compare with disk failed: {ex.Message}", ex);
            }
        }

        private TabState? GetExternalChangeBarTab()
        {
            return ExternalChangeInfoBar.Tag is Guid id ? _tabService.Tabs.FirstOrDefault(t => t.Id == id) : null;
        }

        /// <summary>"Reload from disk" (changed) or "Save" (deleted).</summary>
        private async void ExternalChangePrimaryButton_Click(object sender, RoutedEventArgs e)
        {
            var tab = GetExternalChangeBarTab();
            if (tab == null) return;

            try
            {
                if (tab.ExternalChange == ExternalChangeState.Deleted)
                {
                    if (await SaveTabAsync(tab))
                    {
                        tab.ExternalChange = ExternalChangeState.None;
                        UpdateTabDirtyIndicator(tab.Id);
                        UpdateExternalChangeBar();
                    }
                    return;
                }

                if (IsDiagramBuilderFile(tab.FilePath))
                {
                    tab.ExternalChange = ExternalChangeState.None;
                    DiagramCanvasControl?.ViewModel.MarkAsSaved();
                    await ReloadDiagramBuilderFileAsync(tab.FilePath, tab);
                    UpdateExternalChangeBar();
                    return;
                }

                var content = await ReadFileWithRetryAsync(tab.FilePath);
                if (content == null)
                {
                    await ShowMessageAsync("Reload Failed", $"'{tab.FileName}' could not be read from disk.");
                    return;
                }

                await ApplyDiskContentAsync(tab, content, ContentHasher.Hash(content));
                UpdateTabDirtyIndicator(tab.Id);
                UpdateExternalChangeBar();
                ShowStatusNote($"Reloaded {tab.FileName} from disk");
            }
            catch (Exception ex)
            {
                _logger.LogError($"External change action failed: {ex.Message}", ex);
            }
        }

        /// <summary>"Keep my changes" (changed) or "Close tab" (deleted).</summary>
        private async void ExternalChangeSecondaryButton_Click(object sender, RoutedEventArgs e)
        {
            var tab = GetExternalChangeBarTab();
            if (tab == null) return;

            try
            {
                if (tab.ExternalChange == ExternalChangeState.Deleted)
                {
                    await CloseTabAsync(tab);
                    UpdateExternalChangeBar();
                    return;
                }

                await KeepLocalChangesAsync(tab);
            }
            catch (Exception ex)
            {
                _logger.LogError($"External change action failed: {ex.Message}", ex);
            }
        }

        /// <summary>The InfoBar's ✕ counts as "Keep my changes" (changed) or a plain dismiss (deleted).</summary>
        private async void ExternalChangeInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
        {
            if (args.Reason != InfoBarCloseReason.CloseButton) return;
            var tab = GetExternalChangeBarTab();
            if (tab == null) return;

            try
            {
                if (tab.ExternalChange == ExternalChangeState.Modified)
                {
                    await KeepLocalChangesAsync(tab);
                }
                else
                {
                    tab.ExternalChange = ExternalChangeState.None;
                    UpdateTabDirtyIndicator(tab.Id);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"External change dismiss failed: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Keeps the editor text and acknowledges the current disk version, so the same change
        /// doesn't prompt again (a newer external change will). The next save overwrites the file.
        /// </summary>
        private async Task KeepLocalChangesAsync(TabState tab)
        {
            var content = await ReadFileWithRetryAsync(tab.FilePath);
            if (content != null)
            {
                tab.LastKnownDiskHash = ContentHasher.Hash(content);
            }
            tab.ExternalChange = ExternalChangeState.None;
            UpdateTabDirtyIndicator(tab.Id);
            UpdateExternalChangeBar();
            _logger.LogInformation($"Kept local changes in '{tab.FileName}' over the version on disk");
        }

        #endregion
    }
}
