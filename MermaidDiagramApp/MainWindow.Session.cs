// MainWindow.Session.cs
// Partial class for MainWindow: session restore and the unsaved-changes prompt on close.
//   • The open file tabs (order, active tab, per-tab preview scroll and editor position) are
//     saved to Data\session.json shortly after tab changes (debounced) and synchronously when the
//     window closes. Only the primary window (single-instance owner, not --new-window) restores
//     or saves the session, so a second window can never overwrite it.
//   • On launch the session is restored once the window content has loaded; files requested on
//     the command line / by Explorer / from another instance wait for it, then open (or just get
//     activated if already open) — the user's open files are never lost. Missing or unreadable
//     files are skipped with a status-bar note.
//   • Closing the window (title bar, Alt+F4, File > Exit) with unsaved tabs asks
//     Save all / Don't save / Cancel first.
// Capture / planning / JSON live in SessionService.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Session restore

        private static readonly TimeSpan SessionSaveDebounce = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan SessionScrollRefreshInterval = TimeSpan.FromSeconds(5);

        private readonly SessionService _sessionService = new();
        private readonly TaskCompletionSource _sessionRestoredTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _isSessionOwner;
        private IReadOnlyList<string> _startupRequestedPaths = Array.Empty<string>();
        private bool _isRestoringSession;
        private DispatcherQueueTimer? _sessionSaveTimer;
        private DispatcherQueueTimer? _sessionScrollTimer;

        /// <summary>Activations in progress; the preview scroll is only sampled when none is running.</summary>
        private int _tabActivationsInFlight;

        /// <summary>
        /// Called by App before the window is activated. <paramref name="isSessionOwner"/> is true
        /// for the primary instance's window; <paramref name="startupFiles"/> are the files requested
        /// at launch (opened after the session, the last one ends up active).
        /// </summary>
        internal void ConfigureSession(bool isSessionOwner, IReadOnlyList<string>? startupFiles)
        {
            _isSessionOwner = isSessionOwner;
            _startupRequestedPaths = startupFiles ?? Array.Empty<string>();
            _logger.LogInformation(isSessionOwner
                ? $"Session owner window (restores and saves {SessionService.FileName})"
                : "Secondary window: session restore/save disabled");
        }

        /// <summary>Wires the session save triggers and the close guard (constructor).</summary>
        private void InitializeSession()
        {
            _tabService.TabAdded += OnTabsChangedForSession;
            _tabService.TabClosed += OnTabsChangedForSession;
            _tabService.ActiveTabChanged += OnTabsChangedForSession;
            _tabService.TabMoved += OnTabMovedForSession;

            try
            {
                GetAppWindowForCurrentWindow().Closing += AppWindow_Closing;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Close guard unavailable: {ex.Message}");
            }
        }

        private void OnTabsChangedForSession(object? sender, TabChangedEventArgs e) => SaveSessionSoon();

        private void OnTabMovedForSession(object? sender, TabMovedEventArgs e) => SaveSessionSoon();

        /// <summary>
        /// Reopens the saved tabs (Loaded, once). Inactive tabs only get their text; the active one
        /// is rendered. Always completes <see cref="_sessionRestoredTcs"/>, which command-line /
        /// forwarded files wait for.
        /// </summary>
        private async Task RestoreSessionAsync()
        {
            if (!_isSessionOwner)
            {
                _sessionRestoredTcs.TrySetResult();
                return;
            }

            _isRestoringSession = true;
            var restoredCount = 0;
            var restoreFailed = false;
            try
            {
                var (saved0, plan) = await Task.Run(() =>
                {
                    var loaded = _sessionService.Load();
                    return (loaded, SessionService.Plan(loaded, SessionService.IsReadableFile));
                });
                var missing = new List<string>(plan.MissingPaths);

                // v1.5: Reopen Closed Tab history (recentlyClosed)
                if (saved0?.RecentlyClosed is { Count: > 0 } recentlyClosed)
                {
                    _closedTabHistory.Load(recentlyClosed);
                }

                if (plan.Tabs.Count > 0 && !_isClosed)
                {
                    var merge = SessionService.MergeWithRequestedFiles(plan, _startupRequestedPaths);
                    var active = _tabService.ActiveTab;
                    var pristineUntitled = IsPristineUntitled(active) ? active : null;

                    TabState? sessionActive = null;
                    TabState? preferred = null;
                    TabState? first = null;

                    for (var i = 0; i < plan.Tabs.Count; i++)
                    {
                        var saved = plan.Tabs[i];
                        if (_isClosed) break;
                        if (_tabService.FindTabByFilePath(saved.FilePath) != null) continue;

                        try
                        {
                            var tab = await AddRestoredTabAsync(saved);
                            if (tab == null)
                            {
                                missing.Add(saved.FilePath);
                                continue;
                            }

                            restoredCount++;
                            first ??= tab;
                            if (i == plan.ActiveIndex) sessionActive = tab;
                            if (merge.ActivePath != null && string.Equals(merge.ActivePath, saved.FilePath, StringComparison.OrdinalIgnoreCase))
                            {
                                preferred = tab;
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning($"Skipped session file '{saved.FilePath}': {ex.Message}");
                            missing.Add(saved.FilePath);
                        }
                    }

                    SyncTabBarFromService();

                    var target = preferred ?? sessionActive ?? first;
                    if (target != null && !_isClosed)
                    {
                        await ActivateRestoredTabAsync(target);
                    }

                    // The startup Untitled tab goes once the session is in, if it is still empty
                    if (pristineUntitled != null && restoredCount > 0
                        && _tabService.Tabs.Contains(pristineUntitled) && IsPristineUntitled(pristineUntitled)
                        && _tabService.ActiveTab?.Id != pristineUntitled.Id)
                    {
                        _tabService.RemoveTab(pristineUntitled.Id);
                        SyncTabBarFromService();
                    }
                }

                // v1.5: Split Compare comes back only when its tab was restored (or the reference file is readable)
                if (!_isClosed)
                {
                    RestoreSplitCompareFromSession(saved0);
                }

                _logger.LogInformation($"Session restored: {restoredCount} tab(s), {missing.Count} skipped");
                var note = SessionService.DescribeMissing(missing);
                if (note != null)
                {
                    foreach (var path in missing)
                    {
                        _logger.LogInformation($"Session file not restored (missing or unreadable): {path}");
                    }
                    ShowStatusNote(note, TimeSpan.FromSeconds(6));
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Session restore failed: {ex.Message}", ex);
                restoreFailed = true;
            }
            finally
            {
                _isRestoringSession = false;
                _sessionRestoredTcs.TrySetResult();
                StartSessionScrollTimer();

                // After a failed restore keep session.json as it was until the user changes tabs
                if (!restoreFailed) SaveSessionSoon();
            }
        }

        private static bool IsPristineUntitled(TabState? tab) =>
            tab != null && string.IsNullOrEmpty(tab.FilePath) && !tab.IsDirty && string.IsNullOrEmpty(tab.EditorContent);

        /// <summary>Adds a background tab for a saved file (text read off the UI thread); null if it can't be loaded.</summary>
        private async Task<TabState?> AddRestoredTabAsync(SessionTab saved)
        {
            string content;
            string? diskHash = null;
            ContentType contentType;

            if (IsDiagramBuilderFile(saved.FilePath))
            {
                var diagramFile = await _diagramFileService.LoadDiagramAsync(saved.FilePath);
                if (diagramFile == null) return null;
                content = diagramFile.MermaidCode;
                contentType = ContentType.Mermaid;
            }
            else
            {
                (content, diskHash) = await ReadTextFileWithHashAsync(saved.FilePath);
                contentType = _contentTypeDetector.DetectContentType(content, Path.GetExtension(saved.FilePath));
            }

            // Re-check after the await: the same file may have been opened meanwhile
            if (_tabService.FindTabByFilePath(saved.FilePath) is { } existing) return existing;

            var tab = _tabService.AddTab(saved.FilePath, content, contentType);
            tab.LastKnownDiskHash = diskHash;
            tab.ScrollLeft = saved.PreviewScrollX;
            tab.ScrollTop = saved.PreviewScrollY;
            tab.EditorFirstLine = saved.EditorFirstLine;
            tab.EditorVerticalScroll = saved.EditorVerticalScroll;
            return tab;
        }

        private async Task ActivateRestoredTabAsync(TabState tab)
        {
            if (IsDiagramBuilderFile(tab.FilePath))
            {
                // Loads the builder canvas for the diagram and activates its tab
                await OpenFileInTabAsync(tab.FilePath);
                return;
            }

            await ActivateTabAsync(tab);
            if (IsTextDocument(tab.FilePath))
            {
                await LoadMarkdownFileForExport(tab.FilePath);
            }
            UpdateWindowTitle();
        }

        /// <summary>Debounced session save (tab added / closed / moved / activated, Save As).</summary>
        private void SaveSessionSoon()
        {
            if (!_isSessionOwner || _isRestoringSession || _isClosed) return;

            if (_sessionSaveTimer == null)
            {
                _sessionSaveTimer = DispatcherQueue.CreateTimer();
                _sessionSaveTimer.IsRepeating = false;
                _sessionSaveTimer.Interval = SessionSaveDebounce;
                _sessionSaveTimer.Tick += SessionSaveTimer_Tick;
            }
            _sessionSaveTimer.Stop();
            _sessionSaveTimer.Start();
        }

        private async void SessionSaveTimer_Tick(DispatcherQueueTimer sender, object args)
        {
            try
            {
                if (_isClosed || _isRestoringSession) return;
                await RefreshActiveTabViewStateAsync();
                var state = CaptureSessionState();
                await Task.Run(() => _sessionService.Save(state));
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Session save failed: {ex.Message}");
            }
        }

        /// <summary>Synchronous save from cached values (window closing, restart): no WebView calls.</summary>
        private void SaveSessionNow()
        {
            if (!_isSessionOwner || _isRestoringSession) return;
            try
            {
                _sessionSaveTimer?.Stop();
                var state = CaptureSessionState();
                if (_sessionService.Save(state))
                {
                    _logger.LogInformation($"Session saved: {state.Tabs.Count} tab(s)");
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Session save on close failed: {ex.Message}");
            }
        }

        private SessionState CaptureSessionState()
        {
            var active = _tabService.ActiveTab;
            if (active != null)
            {
                CaptureEditorViewState(active);
            }
            // v1.8: transient LAN co-edit guest tabs are never saved (no schema change, C8)
            if (_tabService.Tabs.Any(t => t.IsTransient))
            {
                var persistentTabs = _tabService.Tabs.Where(t => !t.IsTransient).ToList();
                return SessionService.Capture(persistentTabs, active?.Id, CaptureSplitCompareSession(), _closedTabHistory.Snapshot());
            }
            // v1.5 additive fields: Split Compare (splitCompare) and Reopen Closed Tab history (recentlyClosed)
            return SessionService.Capture(_tabService.Tabs, active?.Id, CaptureSplitCompareSession(), _closedTabHistory.Snapshot());
        }

        /// <summary>Samples the active tab's preview scroll unless a tab switch is rendering.</summary>
        private async Task RefreshActiveTabViewStateAsync()
        {
            var active = _tabService.ActiveTab;
            if (active == null || _tabActivationsInFlight > 0) return;

            CaptureEditorViewState(active);
            if (!_isWebViewReady || !IsPreviewVisible) return;

            var sequence = _tabActivationSequence;
            var previousTop = active.ScrollTop;
            var previousLeft = active.ScrollLeft;
            await SaveTabScrollPositionAsync(active.Id);

            // A switch started while the script ran: the value may belong to another document
            if (sequence != _tabActivationSequence || _tabActivationsInFlight > 0)
            {
                _tabService.UpdateScrollPosition(active.Id, previousTop, previousLeft);
            }
        }

        /// <summary>Keeps the cached preview scroll fresh while reading, so the close-time save is accurate.</summary>
        private void StartSessionScrollTimer()
        {
            if (!_isSessionOwner || _isClosed || _sessionScrollTimer != null) return;

            _sessionScrollTimer = DispatcherQueue.CreateTimer();
            _sessionScrollTimer.IsRepeating = true;
            _sessionScrollTimer.Interval = SessionScrollRefreshInterval;
            _sessionScrollTimer.Tick += SessionScrollTimer_Tick;
            _sessionScrollTimer.Start();
        }

        private async void SessionScrollTimer_Tick(DispatcherQueueTimer sender, object args)
        {
            try
            {
                var active = _tabService.ActiveTab;
                if (_isClosed || active == null || string.IsNullOrEmpty(active.FilePath)) return;

                var before = (active.ScrollTop, active.ScrollLeft, active.EditorFirstLine, active.EditorVerticalScroll);
                await RefreshActiveTabViewStateAsync();
                var after = (active.ScrollTop, active.ScrollLeft, active.EditorFirstLine, active.EditorVerticalScroll);
                if (before != after)
                {
                    SaveSessionSoon();
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Scroll refresh failed: {ex.Message}");
            }
        }

        private void CleanupSession()
        {
            _tabService.TabAdded -= OnTabsChangedForSession;
            _tabService.TabClosed -= OnTabsChangedForSession;
            _tabService.ActiveTabChanged -= OnTabsChangedForSession;
            _tabService.TabMoved -= OnTabMovedForSession;

            if (_sessionSaveTimer != null)
            {
                _sessionSaveTimer.Stop();
                _sessionSaveTimer.Tick -= SessionSaveTimer_Tick;
                _sessionSaveTimer = null;
            }
            if (_sessionScrollTimer != null)
            {
                _sessionScrollTimer.Stop();
                _sessionScrollTimer.Tick -= SessionScrollTimer_Tick;
                _sessionScrollTimer = null;
            }

            try
            {
                GetAppWindowForCurrentWindow().Closing -= AppWindow_Closing;
            }
            catch
            {
                // Window already gone
            }

            _sessionRestoredTcs.TrySetResult();
        }

        #endregion

        #region Unsaved changes on close

        /// <summary>Set once the user agreed to close (or nothing was unsaved); the next Closing passes.</summary>
        private bool _closeConfirmed;
        private bool _isClosePromptOpen;

        private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
        {
            if (_closeConfirmed || _isClosed) return;

            try
            {
                SyncEditorToActiveTab();
                if (!HasUnsavedChanges()) return;

                // Must be set before the first await
                args.Cancel = true;

                if (await ConfirmCloseWithUnsavedChangesAsync())
                {
                    _closeConfirmed = true;
                    Close();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error in close prompt: {ex.Message}", ex);
            }
        }

        private bool HasUnsavedChanges() =>
            _tabService.Tabs.Any(t => t.IsDirty)
            || (_isBuilderVisible && DiagramCanvasControl?.ViewModel.HasUnsavedChanges == true);

        /// <summary>
        /// Asks Save all / Don't save / Cancel when tabs have unsaved changes. Returns true when the
        /// window may close: nothing unsaved, "Don't save", or every save succeeded.
        /// </summary>
        private async Task<bool> ConfirmCloseWithUnsavedChangesAsync()
        {
            SyncEditorToActiveTab();

            var dirtyTabs = _tabService.Tabs.Where(t => t.IsDirty).ToList();
            var builderDirty = _isBuilderVisible && DiagramCanvasControl?.ViewModel.HasUnsavedChanges == true;
            if (dirtyTabs.Count == 0 && !builderDirty) return true;

            // Only one ContentDialog can be open at a time
            if (_isClosePromptOpen || IsContentDialogOpen())
            {
                BringToForeground();
                return false;
            }

            var names = dirtyTabs.Select(t => "• " + t.FileName).ToList();
            if (builderDirty) names.Add("• Diagram Builder");

            _isClosePromptOpen = true;
            try
            {
                var dialog = PrepareDialog(new ContentDialog
                {
                    RequestedTheme = DialogTheme,
                    Title = names.Count == 1 ? "Save changes before closing?" : $"Save changes to {names.Count} documents before closing?",
                    Content = new TextBlock
                    {
                        Text = "These documents have unsaved changes:\n\n" + string.Join("\n", names),
                        TextWrapping = TextWrapping.Wrap
                    },
                    PrimaryButtonText = names.Count == 1 ? "Save" : "Save all",
                    SecondaryButtonText = "Don't save",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary
                });

                var result = await dialog.ShowAsync();
                if (result == ContentDialogResult.None) return false;            // Cancel
                if (result == ContentDialogResult.Secondary)
                {
                    _logger.LogInformation($"Closing without saving {names.Count} document(s)");
                    return true;                                                  // Don't save
                }

                // Save all: stop at the first save that is cancelled or fails
                foreach (var tab in dirtyTabs)
                {
                    if (!_tabService.Tabs.Contains(tab) || !tab.IsDirty) continue;
                    if (!await SaveTabAsync(tab)) return false;
                }
                if (builderDirty && DiagramCanvasControl?.ViewModel.HasUnsavedChanges == true)
                {
                    if (!await SaveDocumentAsAsync()) return false;
                }
                return true;
            }
            finally
            {
                _isClosePromptOpen = false;
            }
        }

        #endregion
    }
}
