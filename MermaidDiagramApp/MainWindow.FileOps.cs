// MainWindow.FileOps.cs
// Partial class for MainWindow containing file operations (open, save, close),
// recent files management, dialog utilities, file export loading helpers, and the
// file system watcher that reloads the active tab's file when it changes on disk.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        /// <summary>
        /// Quiet period after the last file-system event before reloading (trailing debounce):
        /// editors raise several events per save.
        /// </summary>
        private static readonly TimeSpan FileReloadDebounce = TimeSpan.FromMilliseconds(300);

        /// <summary>
        /// Reads attempted when reloading a changed file. Editors that save via temp file +
        /// rename briefly leave the file missing or locked, so failed reads are retried.
        /// </summary>
        private const int FileReloadMaxAttempts = 5;

        private DispatcherQueueTimer? _fileReloadTimer;
        private string? _watchedFilePath;
        private string? _pendingReloadPath;
        private bool _isReloadingFile;

        #region File Operations (Open, Save, Close)

        private async void Open_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Check for unsaved changes in builder before opening
                if (!await ConfirmBuilderChangesHandledAsync())
                {
                    return;
                }

                var openPicker = new FileOpenPicker();
                WinRT_InterOp.InitializeWithWindow(openPicker, this);

                openPicker.FileTypeFilter.Add(".mmdx");
                openPicker.FileTypeFilter.Add(".mmd");
                openPicker.FileTypeFilter.Add(".md");
                openPicker.FileTypeFilter.Add(".markdown");

                var file = await openPicker.PickSingleFileAsync();
                if (file == null) return;

                try
                {
                    await OpenFileInTabAsync(file.Path);
                }
                catch (Exception ex)
                {
                    _logger.LogError($"Failed to open file '{file.Path}': {ex.Message}", ex);
                    var errorDialog = new ContentDialog
                    {
                        Title = "Open Error",
                        Content = ex is InvalidDataException ? ex.Message : $"Failed to open the file:\n{ex.Message}",
                        CloseButtonText = "OK",
                        XamlRoot = this.Content.XamlRoot
                    };
                    await errorDialog.ShowAsync();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error in Open: {ex.Message}", ex);
            }
        }

        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await SaveDocumentAsAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error in Save: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// If the Diagram Builder has unsaved changes, asks Save / Discard / Cancel and awaits the
        /// save. Returns false if the user cancelled or the save did not complete.
        /// </summary>
        private async Task<bool> ConfirmBuilderChangesHandledAsync()
        {
            if (!_isBuilderVisible || DiagramCanvasControl == null || !DiagramCanvasControl.ViewModel.HasUnsavedChanges)
            {
                return true;
            }

            var result = await ShowUnsavedChangesDialog();
            if (result == ContentDialogResult.None) // Cancel
            {
                return false;
            }
            if (result == ContentDialogResult.Primary) // Save
            {
                return await SaveDocumentAsAsync();
            }
            return true; // Discard
        }

        /// <summary>
        /// Shows the Save As picker and saves <paramref name="targetTab"/> (default: the active tab;
        /// the Diagram Builder canvas when it is visible and .mmdx is chosen).
        /// Returns true only if the document was written.
        /// </summary>
        private async Task<bool> SaveDocumentAsAsync(TabState? targetTab = null)
        {
            SyncEditorToActiveTab();

            var tab = targetTab ?? _tabService.ActiveTab;
            var isActiveTab = tab == null || tab.Id == _tabService.ActiveTab?.Id;
            var contentType = isActiveTab ? _currentContentType : tab!.ContentType;

            var savePicker = new FileSavePicker();
            WinRT_InterOp.InitializeWithWindow(savePicker, this);

            savePicker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;

            if (isActiveTab && _isBuilderVisible && DiagramCanvasControl != null)
            {
                savePicker.FileTypeChoices.Add("Diagram Builder File", new List<string>() { ".mmdx" });
                savePicker.FileTypeChoices.Add("Mermaid Diagram", new List<string>() { ".mmd" });
                savePicker.SuggestedFileName = "NewDiagram";
            }
            else if (contentType == ContentType.Markdown || contentType == ContentType.MarkdownWithMermaid)
            {
                savePicker.FileTypeChoices.Add("Markdown Document", new List<string>() { ".md" });
                savePicker.FileTypeChoices.Add("Markdown", new List<string>() { ".markdown" });
                savePicker.FileTypeChoices.Add("Mermaid Diagram", new List<string>() { ".mmd" });
                savePicker.SuggestedFileName = "NewDocument";
            }
            else
            {
                savePicker.FileTypeChoices.Add("Mermaid Diagram", new List<string>() { ".mmd" });
                savePicker.FileTypeChoices.Add("Markdown Document", new List<string>() { ".md" });
                savePicker.SuggestedFileName = "NewDiagram";
            }

            if (tab != null && !string.IsNullOrEmpty(tab.FilePath))
            {
                savePicker.SuggestedFileName = Path.GetFileNameWithoutExtension(tab.FilePath);
            }

            var file = await savePicker.PickSaveFileAsync();
            if (file == null)
            {
                return false; // Cancelled
            }

            if (IsDiagramBuilderFile(file.Path) && isActiveTab && DiagramCanvasControl != null)
            {
                return await SaveDiagramBuilderFileAsync(file.Path, tab);
            }

            var content = isActiveTab ? CodeEditor.Text : tab!.EditorContent;
            return await WriteTabToFileAsync(tab, file.Path, content);
        }

        /// <summary>
        /// Saves a tab: directly to its file when it has one, otherwise via Save As.
        /// Returns true only if the document was written.
        /// </summary>
        private async Task<bool> SaveTabAsync(TabState tab)
        {
            SyncEditorToActiveTab();

            var isActiveTab = tab.Id == _tabService.ActiveTab?.Id;
            var directory = string.IsNullOrEmpty(tab.FilePath) ? null : Path.GetDirectoryName(tab.FilePath);
            if (!string.IsNullOrEmpty(directory) && !IsDiagramBuilderFile(tab.FilePath)
                && await Task.Run(() => Directory.Exists(directory)))
            {
                var content = isActiveTab ? CodeEditor.Text : tab.EditorContent;
                return await WriteTabToFileAsync(tab, tab.FilePath, content);
            }

            return await SaveDocumentAsAsync(tab);
        }

        /// <summary>
        /// Writes text to <paramref name="filePath"/> and updates the tab (path, saved content,
        /// dirty flag), window title, file watcher and recent files. Shows an error and returns
        /// false if the write fails.
        /// </summary>
        private async Task<bool> WriteTabToFileAsync(TabState? tab, string filePath, string content)
        {
            try
            {
                await _fileOperationsService.SaveFileAsync(filePath, content);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to save '{filePath}': {ex.Message}", ex);
                await ShowMessageAsync("Save Error", $"Failed to save the file:\n{ex.Message}");
                return false;
            }

            var isActiveTab = tab == null || tab.Id == _tabService.ActiveTab?.Id;
            if (tab != null)
            {
                if (!string.Equals(tab.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                {
                    _tabService.UpdateTabFilePath(tab.Id, filePath);
                }
                _tabService.UpdateTabContent(tab.Id, content);

                // Text typed while the write was in flight keeps the tab dirty
                var savedLatest = !isActiveTab || string.Equals(CodeEditor.Text, content, StringComparison.Ordinal);
                _tabService.MarkDirty(tab.Id, !savedLatest);
                UpdateTabDirtyIndicator(tab.Id);
            }

            if (isActiveTab)
            {
                _currentFilePath = filePath;
                UpdateWindowTitle();
                RebindFileWatcherToActiveTab();
            }

            _logger.LogInformation($"File saved: {filePath}");
            await _fileOperationsService.AddRecentFileAsync(filePath);
            PopulateRecentFilesMenu();
            return true;
        }

        private async Task<bool> SaveDiagramBuilderFileAsync(string filePath, TabState? tab)
        {
            var success = await _diagramFileService.SaveDiagramAsync(filePath, DiagramCanvasControl!.ViewModel);
            if (!success)
            {
                _logger.LogError($"Failed to save Diagram Builder file: {filePath}");
                var errorDialog = new ContentDialog
                {
                    Title = "Save Error",
                    Content = "Failed to save the diagram file. Please try again.",
                    CloseButtonText = "OK",
                    XamlRoot = this.Content.XamlRoot
                };
                await errorDialog.ShowAsync();
                return false;
            }

            DiagramCanvasControl.ViewModel.MarkAsSaved();

            // Bind the tab to the diagram file only if it isn't another document's tab
            if (tab != null && (string.IsNullOrEmpty(tab.FilePath)
                                || string.Equals(tab.FilePath, filePath, StringComparison.OrdinalIgnoreCase)))
            {
                _tabService.UpdateTabFilePath(tab.Id, filePath);
                _tabService.MarkDirty(tab.Id, false);
                UpdateTabDirtyIndicator(tab.Id);
            }

            _currentFilePath = filePath;
            _logger.LogInformation($"Diagram Builder file saved: {filePath}");
            UpdateWindowTitle();
            RebindFileWatcherToActiveTab();
            return true;
        }

        private async void Close_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Check for unsaved changes in builder before closing
                if (!await ConfirmBuilderChangesHandledAsync())
                {
                    return;
                }

                // If there's an active tab, delegate to the tab close flow
                var activeTab = _tabService.ActiveTab;
                if (activeTab != null)
                {
                    var wasLastTab = _tabService.Tabs.Count == 1;
                    if (!await CloseTabAsync(activeTab))
                    {
                        return; // Cancelled
                    }

                    if (wasLastTab)
                    {
                        ResetBuilderAndExportState();
                        UpdateWindowTitle();
                        _logger.LogInformation("Last tab closed, document cleared");
                    }
                }
                else
                {
                    // No active tab — fall back to legacy close behavior
                    StopFileWatcher();
                    _currentFilePath = string.Empty;
                    SetEditorTextProgrammatically(string.Empty);
                    ResetBuilderAndExportState();

                    await UpdatePreview();
                    // Explicitly clear the preview (also drops stale click-to-navigate markers),
                    // even if the preview is currently hidden
                    if (_isWebViewReady)
                    {
                        await ClearPreviewAsync();
                    }
                    UpdateWindowTitle();
                    _logger.LogInformation("Document closed");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error in Close: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Clears and hides the Diagram Builder and resets the Word export file after the
        /// document was closed.
        /// </summary>
        private void ResetBuilderAndExportState()
        {
            // Clear the diagram builder canvas if visible
            if (_isBuilderVisible && DiagramCanvasControl != null)
            {
                DiagramCanvasControl.ClearVisuals();
                DiagramCanvasControl.ViewModel.ClearCanvas();
                DiagramCanvasControl.ViewModel.MarkAsSaved();
            }

            // Hide the builder panels if visible
            if (_isBuilderVisible)
            {
                _isBuilderVisible = false;
                if (BuilderTool != null)
                {
                    BuilderTool.IsChecked = false;
                }
                UpdateBuilderVisibility();
            }

            // Clear export state
            if (_markdownToWordViewModel != null)
            {
                _markdownToWordViewModel.MarkdownFilePath = null;
            }
        }

        private void Exit_Click(object sender, RoutedEventArgs e)
        {
            Application.Current.Exit();
        }

        #endregion

        #region Recent Files

        private void PopulateRecentFilesMenu()
        {
            try
            {
                RecentFilesMenu.Items.Clear();

                var recentFiles = _fileOperationsService.GetRecentFiles();

                if (recentFiles.Count == 0)
                {
                    var emptyItem = new MenuFlyoutItem
                    {
                        Text = "(No recent files)",
                        IsEnabled = false
                    };
                    RecentFilesMenu.Items.Add(emptyItem);
                }
                else
                {
                    foreach (var recentFile in recentFiles.Take(20))
                    {
                        var menuItem = new MenuFlyoutItem
                        {
                            Text = $"{recentFile.FileName}",
                            Tag = recentFile.FilePath
                        };
                        ToolTipService.SetToolTip(menuItem, recentFile.FilePath);
                        menuItem.Click += RecentFile_Click;
                        RecentFilesMenu.Items.Add(menuItem);
                    }

                    RecentFilesMenu.Items.Add(new MenuFlyoutSeparator());

                    var clearItem = new MenuFlyoutItem
                    {
                        Text = "Clear Recent Files"
                    };
                    clearItem.Click += ClearRecentFiles_Click;
                    RecentFilesMenu.Items.Add(clearItem);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error populating recent files menu: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Drops recent files that no longer exist (checked on the thread pool, so slow or
        /// disconnected drives never block startup) and refreshes the menu if anything changed.
        /// </summary>
        private async Task RefreshRecentFilesAsync()
        {
            try
            {
                var removed = await _fileOperationsService.CleanupRecentFilesAsync();
                if (removed > 0)
                {
                    _logger.LogDebug($"Removed {removed} missing file(s) from recent files");
                    PopulateRecentFilesMenu();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to refresh recent files: {ex.Message}");
            }
        }

        private async void RecentFile_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is MenuFlyoutItem menuItem && menuItem.Tag is string filePath)
                {
                    await OpenRecentFile(filePath);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error opening recent file: {ex.Message}", ex);
            }
        }

        private async Task OpenRecentFile(string filePath)
        {
            try
            {
                if (!await Task.Run(() => File.Exists(filePath)))
                {
                    var dialog = new ContentDialog
                    {
                        Title = "File Not Found",
                        Content = $"The file '{Path.GetFileName(filePath)}' no longer exists.\n\nWould you like to remove it from recent files?",
                        PrimaryButtonText = "Remove",
                        CloseButtonText = "Cancel",
                        XamlRoot = this.Content.XamlRoot
                    };

                    var result = await dialog.ShowAsync();
                    if (result == ContentDialogResult.Primary)
                    {
                        await _fileOperationsService.RemoveRecentFileAsync(filePath);
                        PopulateRecentFilesMenu();
                    }
                    return;
                }

                // Each tab tracks its own dirty state, so no global unsaved-changes dialog needed
                await OpenFileInTabAsync(filePath);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error opening recent file '{filePath}': {ex.Message}", ex);
                var errorDialog = new ContentDialog
                {
                    Title = "Open Error",
                    Content = $"Failed to open the file:\n{ex.Message}",
                    CloseButtonText = "OK",
                    XamlRoot = this.Content.XamlRoot
                };
                await errorDialog.ShowAsync();
            }
        }

        /// <summary>
        /// Opens a file from disk into the editor and preview, reusing the existing tab if the file
        /// is already open. Shared by File &gt; Open, Recent Files and command-line / Explorer activation.
        /// Reopening an open file switches to its tab: unsaved edits are kept (never replaced by the
        /// file on disk); a clean tab is refreshed from disk. Throws on failure so each caller can
        /// decide how to report it.
        /// </summary>
        private async Task OpenFileInTabAsync(string filePath)
        {
            // Keep the outgoing tab's editor text and scroll position before anything changes
            await SaveActiveTabStateAsync();

            var file = await StorageFile.GetFileFromPathAsync(filePath);
            var existingTab = _tabService.FindTabByFilePath(file.Path);

            if (IsDiagramBuilderFile(file.Path))
            {
                var diagramFile = await _diagramFileService.LoadDiagramAsync(file.Path);
                if (diagramFile == null)
                {
                    _logger.LogError($"Failed to load Diagram Builder file: {file.Path}");
                    throw new InvalidDataException("Failed to load the diagram file. The file may be corrupted or in an unsupported format.");
                }

                if (!_isBuilderVisible)
                {
                    _isBuilderVisible = true;
                    BuilderTool.IsChecked = true;
                    UpdateBuilderVisibility();
                }

                if (DiagramCanvasControl != null)
                {
                    DiagramCanvasControl.ShowLoading();
                    DiagramCanvasControl.ClearVisuals();
                    DiagramCanvasControl.ViewModel.ClearCanvas();
                    await Task.Delay(50); // let the loading indicator render
                    _diagramFileService.RestoreDiagram(diagramFile, DiagramCanvasControl.ViewModel);
                    DiagramCanvasControl.ViewModel.MarkAsSaved();
                    await Task.Delay(150);
                    DiagramCanvasControl.HideLoading();
                    DiagramCanvasControl.Focus(FocusState.Programmatic);
                }

                // The diagram's Mermaid code lives in its own tab (never in another file's tab)
                SyncEditorToActiveTab();
                var tab = existingTab;
                if (tab == null)
                {
                    tab = AddTabReplacingPristineUntitled(file.Path, diagramFile.MermaidCode, ContentType.Mermaid);
                }
                else if (!tab.IsDirty)
                {
                    _tabService.UpdateTabContent(tab.Id, diagramFile.MermaidCode);
                }
                await ActivateTabAsync(tab);

                _logger.LogInformation($"Diagram Builder file loaded: {file.Path}");
            }
            else if (existingTab != null)
            {
                // Tab dedup: if file is already open, switch to existing tab
                SyncEditorToActiveTab();
                if (existingTab.IsDirty)
                {
                    _logger.LogInformation($"'{existingTab.FileName}' is already open with unsaved changes; switching to its tab without reloading");
                }
                else
                {
                    var diskContent = await ReadTextFileAsync(file);
                    _tabService.UpdateTabContent(existingTab.Id, diskContent);
                }
                await ActivateTabAsync(existingTab);
            }
            else
            {
                var fileContent = await ReadTextFileAsync(file);

                // Detect content type from file extension
                var contentType = _contentTypeDetector.DetectContentType(fileContent, file.FileType);

                // Keep anything typed in the outgoing tab while the file was being read
                SyncEditorToActiveTab();
                var newTab = AddTabReplacingPristineUntitled(file.Path, fileContent, contentType);

                // Loads the editor (programmatic: not a user edit), renders immediately and
                // starts the new tab scrolled to the top
                await ActivateTabAsync(newTab);
            }

            if (IsTextDocument(file.Path))
            {
                await LoadMarkdownFileForExport(file.Path);
            }

            UpdateWindowTitle();
            await _fileOperationsService.AddRecentFileAsync(file.Path);
            PopulateRecentFilesMenu();
        }

        /// <summary>
        /// Adds a tab for a newly opened file. The empty, unmodified Untitled tab created at
        /// startup is replaced instead of being left behind.
        /// </summary>
        private TabState AddTabReplacingPristineUntitled(string filePath, string content, ContentType contentType)
        {
            var active = _tabService.ActiveTab;
            var pristine = active != null
                && string.IsNullOrEmpty(active.FilePath)
                && !active.IsDirty
                && string.IsNullOrEmpty(active.EditorContent)
                    ? active
                    : null;

            var tab = _tabService.AddTab(filePath, content, contentType);
            if (pristine != null)
            {
                _tabService.RemoveTab(pristine.Id);
            }
            return tab;
        }

        /// <summary>
        /// Reads a text document, auto-optimizing Mermaid diagrams for text overflow.
        /// </summary>
        private async Task<string> ReadTextFileAsync(StorageFile file)
        {
            var fileContent = await FileIO.ReadTextAsync(file);

            if (string.Equals(file.FileType, ".mmd", StringComparison.OrdinalIgnoreCase)
                && _fileOperationsService.NeedsMermaidOptimization(fileContent))
            {
                fileContent = _fileOperationsService.OptimizeMermaidContent(fileContent);
                _logger.LogInformation("Diagram text was automatically optimized to prevent overflow");
            }

            return fileContent;
        }

        private static bool IsDiagramBuilderFile(string? path) =>
            string.Equals(Path.GetExtension(path), ".mmdx", StringComparison.OrdinalIgnoreCase);

        private static bool IsTextDocument(string? path)
        {
            var extension = Path.GetExtension(path)?.ToLowerInvariant();
            return extension == ".md" || extension == ".markdown" || extension == ".mmd";
        }

        private async void ClearRecentFiles_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await _fileOperationsService.ClearRecentFilesAsync();
                PopulateRecentFilesMenu();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to clear recent files: {ex.Message}", ex);
            }
        }

        #endregion

        #region Dialogs and Utility

        private async Task ShowMessageAsync(string title, string message)
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = message,
                CloseButtonText = "OK"
            };

            if (this.Content is FrameworkElement rootElement)
            {
                dialog.XamlRoot = rootElement.XamlRoot;
            }

            await dialog.ShowAsync();
        }

        private async Task<ContentDialogResult> ShowUnsavedChangesDialog()
        {
            var dialog = new ContentDialog
            {
                Title = "Unsaved Changes",
                Content = "You have unsaved changes in the Diagram Builder. Do you want to save them?",
                PrimaryButtonText = "Save",
                SecondaryButtonText = "Discard",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary
            };

            if (this.Content is FrameworkElement rootElement)
            {
                dialog.XamlRoot = rootElement.XamlRoot;
            }

            return await dialog.ShowAsync();
        }

        private void UpdateWindowTitle()
        {
            this.Title = _fileOperationsService.GetWindowTitle(_currentFilePath);
        }

        private async Task LoadMarkdownFileForExport(string filePath)
        {
            try
            {
                if (_markdownToWordViewModel != null)
                {
                    _markdownToWordViewModel.MarkdownFilePath = null;

                    var content = CodeEditor.Text;

                    if (Path.GetExtension(filePath).ToLower() == ".mmd")
                    {
                        content = $"# Mermaid Diagram\n\n```mermaid\n{content}\n```";
                    }

                    await _markdownToWordViewModel.LoadMarkdownFileAsync(filePath, content);
                    _logger.Log(LogLevel.Information, $"File loaded for export: {filePath}");
                }
            }
            catch (Exception ex)
            {
                _logger.Log(LogLevel.Warning, $"Failed to load file for export: {ex.Message}", ex);
            }
        }

        private async Task<bool> FileExistsAsync(StorageFolder folder, string fileName)
        {
            try
            {
                var item = await folder.TryGetItemAsync(fileName);
                return item != null && item.IsOfType(StorageItemTypes.File);
            }
            catch
            {
                return false;
            }
        }

        #endregion

        #region File System Watcher

        /// <summary>
        /// Points the file watcher at the active tab's file (or stops it for Untitled tabs).
        /// Called whenever the active tab changes, is saved under a new name, or is closed.
        /// </summary>
        private void RebindFileWatcherToActiveTab()
        {
            SetupFileWatcher(_tabService.ActiveTab?.FilePath ?? string.Empty);
        }

        private void SetupFileWatcher(string filePath)
        {
            if (_fileWatcher != null && string.Equals(_watchedFilePath, filePath, StringComparison.OrdinalIgnoreCase))
            {
                return; // Already watching this file
            }

            // Dispose existing watcher if any
            StopFileWatcher();

            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return;

            try
            {
                var directory = Path.GetDirectoryName(filePath);
                var fileName = Path.GetFileName(filePath);

                if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(fileName))
                    return;

                // FileName/CreationTime catch editors that save by writing a temp file and
                // renaming it over the original (no Changed event for the original name).
                _fileWatcher = new FileSystemWatcher(directory)
                {
                    Filter = fileName,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
                    IncludeSubdirectories = false
                };

                _fileWatcher.Changed += OnWatchedFileChanged;
                _fileWatcher.Created += OnWatchedFileChanged;
                _fileWatcher.Renamed += OnWatchedFileRenamed;
                _fileWatcher.Error += OnFileWatcherError;
                _fileWatcher.EnableRaisingEvents = true;
                _watchedFilePath = filePath;

                _logger.LogInformation($"File watcher enabled for: {filePath}");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to setup file watcher: {ex.Message}");
                StopFileWatcher();
            }
        }

        // FileSystemWatcher events arrive on thread-pool threads.
        private void OnWatchedFileChanged(object sender, FileSystemEventArgs e)
        {
            ScheduleFileReload(e.FullPath);
        }

        private void OnWatchedFileRenamed(object sender, RenamedEventArgs e)
        {
            // Only a rename *to* the watched name means new content (atomic save)
            ScheduleFileReload(e.FullPath);
        }

        private void OnFileWatcherError(object sender, System.IO.ErrorEventArgs e)
        {
            _logger.LogWarning($"File watcher error: {e.GetException()?.Message}");

            // The internal buffer overflowed or the folder became unavailable: re-create the
            // watcher and check the file once in case a change was missed.
            DispatcherQueue.TryEnqueue(() =>
            {
                var path = _watchedFilePath;
                if (_isClosed || string.IsNullOrEmpty(path)) return;
                StopFileWatcher();
                SetupFileWatcher(path);
                ScheduleFileReload(path);
            });
        }

        /// <summary>
        /// Trailing debounce: every event restarts the timer, so the reload runs once, shortly
        /// after the last event of a save burst.
        /// </summary>
        private void ScheduleFileReload(string path)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isClosed || !string.Equals(path, _watchedFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _pendingReloadPath = path;
                if (_fileReloadTimer == null)
                {
                    _fileReloadTimer = DispatcherQueue.CreateTimer();
                    _fileReloadTimer.IsRepeating = false;
                    _fileReloadTimer.Interval = FileReloadDebounce;
                    _fileReloadTimer.Tick += FileReloadTimer_Tick;
                }
                _fileReloadTimer.Stop();
                _fileReloadTimer.Start();
            });
        }

        private async void FileReloadTimer_Tick(DispatcherQueueTimer sender, object args)
        {
            if (_isReloadingFile)
            {
                // A reload is still running; try again after it
                sender.Start();
                return;
            }

            var path = _pendingReloadPath;
            _pendingReloadPath = null;
            if (string.IsNullOrEmpty(path) || _isClosed) return;

            _isReloadingFile = true;
            try
            {
                await ReloadFileFromDiskAsync(path);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error reloading file: {ex.Message}", ex);
            }
            finally
            {
                _isReloadingFile = false;
            }
        }

        /// <summary>
        /// Reloads the tab for <paramref name="path"/> after an external change. The editor is
        /// only updated when the content actually differs; a tab with unsaved edits is never
        /// overwritten (and becomes clean if the disk now matches the edits, e.g. our own save).
        /// </summary>
        private async Task ReloadFileFromDiskAsync(string path)
        {
            var tab = _tabService.FindTabByFilePath(path);
            if (tab == null) return;

            var isActiveTab = tab.Id == _tabService.ActiveTab?.Id;
            var extension = Path.GetExtension(path).ToLowerInvariant();

            if (extension == ".mmdx")
            {
                await ReloadDiagramBuilderFileAsync(path, tab, isActiveTab);
                return;
            }

            if (extension != ".mmd" && extension != ".md" && extension != ".markdown")
            {
                return;
            }

            var content = await ReadFileWithRetryAsync(path);
            if (content == null) return;

            if (isActiveTab)
            {
                SyncEditorToActiveTab();
            }

            if (string.Equals(content, tab.EditorContent, StringComparison.Ordinal))
            {
                if (tab.IsDirty)
                {
                    _tabService.MarkDirty(tab.Id, false);
                    UpdateTabDirtyIndicator(tab.Id);
                }
                return; // Nothing new (e.g. our own save)
            }

            if (tab.IsDirty)
            {
                _logger.LogWarning($"'{tab.FileName}' changed on disk but has unsaved changes; keeping the edited version");
                return;
            }

            _logger.LogInformation($"Reloading file: {path}");
            _tabService.UpdateTabContent(tab.Id, content);
            if (isActiveTab)
            {
                SetEditorTextProgrammatically(content);
                _lastPreviewedCode = null;
                await UpdatePreview();
            }
            _logger.LogInformation("Text file reloaded successfully");
        }

        private async Task ReloadDiagramBuilderFileAsync(string path, TabState tab, bool isActiveTab)
        {
            if (!isActiveTab || DiagramCanvasControl == null) return;
            if (DiagramCanvasControl.ViewModel.HasUnsavedChanges || tab.IsDirty)
            {
                _logger.LogWarning($"'{tab.FileName}' changed on disk but has unsaved changes; keeping the edited version");
                return;
            }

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

        private void StopFileWatcher()
        {
            if (_fileWatcher != null)
            {
                _fileWatcher.EnableRaisingEvents = false;
                _fileWatcher.Changed -= OnWatchedFileChanged;
                _fileWatcher.Created -= OnWatchedFileChanged;
                _fileWatcher.Renamed -= OnWatchedFileRenamed;
                _fileWatcher.Error -= OnFileWatcherError;
                _fileWatcher.Dispose();
                _fileWatcher = null;
                _logger.LogInformation("File watcher stopped");
            }
            _watchedFilePath = null;
        }

        /// <summary>
        /// Stops watching and cancels any pending reload (window closing).
        /// </summary>
        private void ShutdownFileWatching()
        {
            StopFileWatcher();
            _pendingReloadPath = null;
            if (_fileReloadTimer != null)
            {
                _fileReloadTimer.Stop();
                _fileReloadTimer.Tick -= FileReloadTimer_Tick;
                _fileReloadTimer = null;
            }
        }

        #endregion
    }
}
