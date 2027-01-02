// MainWindow.WorkspaceExplorer.cs
// Partial class for MainWindow containing the v1.7 Workspace Explorer (the Files view of the left
// sidebar, upgraded in place): the filter box (150 ms debounce, WorkspaceExplorerService.FilterTree),
// diagram-count and broken-link badges, Collapse all, the Broken links strip, the status line,
// incremental updates when a workspace file is saved, Ctrl+Shift+B (ToggleWorkspaceExplorer), and the
// preview's link routing and navigation guard (C7): links clicked in the preview arrive as
// workspaceNavigateLink messages and are resolved by CrossFileLinkResolverService; the preview itself
// never navigates away from UnifiedRenderer.html. The scan itself runs from MainWindow.Workspace.cs.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Workspace Explorer (v1.7)

        private static readonly TimeSpan ExplorerFilterDelay = TimeSpan.FromMilliseconds(150);
        private static readonly TimeSpan ExplorerStatusRefreshInterval = TimeSpan.FromSeconds(15);

        private readonly WorkspaceExplorerSettingsService _explorerSettings =
            ResolveAppService<WorkspaceExplorerSettingsService>() ?? new WorkspaceExplorerSettingsService();
        private WorkspaceExplorerService? _workspaceExplorerService;
        private CrossFileLinkResolverService? _crossFileLinkResolver;

        /// <summary>The last Explorer scan of the open folder (null before the first scan / without a folder).</summary>
        private WorkspaceExplorerSnapshot? _explorerSnapshot;
        private readonly System.Collections.ObjectModel.ObservableCollection<BrokenLinkItem> _brokenLinkItems = new();
        private DispatcherTimer? _explorerFilterTimer;
        private DispatcherTimer? _explorerStatusTimer;
        private string _explorerFilterQuery = string.Empty;
        private bool _isPopulatingExplorer;
        private int _explorerScanProgress = -1;

        /// <summary>"Don't ask again this session" in ExternalLinkDialog (never persisted).</summary>
        private bool _externalLinksTrustedThisSession;

        private WorkspaceExplorerService WorkspaceExplorer =>
            _workspaceExplorerService ??= ResolveAppService<WorkspaceExplorerService>() ?? new WorkspaceExplorerService(resolver: CrossFileLinkResolver);

        private CrossFileLinkResolverService CrossFileLinkResolver =>
            _crossFileLinkResolver ??= ResolveAppService<CrossFileLinkResolverService>() ?? new CrossFileLinkResolverService();

        /// <summary>Called from InitializeWorkspace (MainWindow.Workspace.cs).</summary>
        private void InitializeWorkspaceExplorer()
        {
            WorkspaceBrokenLinksList.ItemsSource = _brokenLinkItems;

            _explorerFilterTimer = new DispatcherTimer { Interval = ExplorerFilterDelay };
            _explorerFilterTimer.Tick += ExplorerFilterTimer_Tick;

            _explorerStatusTimer = new DispatcherTimer { Interval = ExplorerStatusRefreshInterval };
            _explorerStatusTimer.Tick += ExplorerStatusTimer_Tick;
            _explorerStatusTimer.Start();

            _isPopulatingExplorer = true;
            try
            {
                WorkspaceBrokenLinksExpander.IsExpanded = _explorerSettings.LoadBrokenLinksExpanded();
            }
            finally
            {
                _isPopulatingExplorer = false;
            }
        }

        private void CleanupWorkspaceExplorer()
        {
            if (_explorerFilterTimer != null)
            {
                _explorerFilterTimer.Stop();
                _explorerFilterTimer.Tick -= ExplorerFilterTimer_Tick;
            }
            if (_explorerStatusTimer != null)
            {
                _explorerStatusTimer.Stop();
                _explorerStatusTimer.Tick -= ExplorerStatusTimer_Tick;
            }
        }

        /// <summary>Forgets the scan (folder closed or switched).</summary>
        private void ResetWorkspaceExplorer()
        {
            _explorerSnapshot = null;
            _explorerScanProgress = -1;
            _brokenLinkItems.Clear();
            UpdateBrokenLinksStrip();
            UpdateExplorerStatusText();
        }

        /// <summary>
        /// Scans <paramref name="root"/> for the Explorer tree (extended skip list, .gitignore, diagram
        /// counts, broken links) on a worker thread. Null when the scan failed; cancellation throws.
        /// </summary>
        private async Task<WorkspaceExplorerSnapshot?> ScanWorkspaceExplorerAsync(string root, CancellationToken ct)
        {
            var options = new WorkspaceExplorerOptions { RespectGitIgnore = _explorerSettings.LoadRespectGitIgnore() };
            var progress = new Progress<int>(found =>
            {
                if (ct.IsCancellationRequested || _explorerSnapshot != null) return;
                _explorerScanProgress = found;
                UpdateExplorerStatusText();
            });

            try
            {
                var started = DateTime.UtcNow;
                var snapshot = await WorkspaceExplorer.ScanAsync(root, options, progress, ct);
                _logger.LogDebug($"Explorer scan: {snapshot.Files.Count} file(s), {snapshot.BrokenLinks.Count} broken link(s) in {(DateTime.UtcNow - started).TotalMilliseconds:F0} ms");
                return snapshot;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Explorer scan failed, showing the plain file tree: {ex.Message}");
                return null;
            }
        }

        /// <summary>Shows a finished scan: the (filtered) tree, the Broken links strip and the status line.</summary>
        private void ApplyExplorerSnapshot(WorkspaceExplorerSnapshot snapshot)
        {
            _explorerSnapshot = snapshot;
            _explorerScanProgress = -1;
            RebuildExplorerTree();
            UpdateBrokenLinks();
            UpdateExplorerStatusText();
        }

        /// <summary>Rebuilds the tree rows from the snapshot and the current filter (folders auto-expand while filtering).</summary>
        private void RebuildExplorerTree()
        {
            var snapshot = _explorerSnapshot;
            if (snapshot == null) return;

            var tree = WorkspaceExplorerService.FilterTree(snapshot.Tree, _explorerFilterQuery);
            var showCounts = _explorerSettings.LoadShowDiagramCounts();
            _workspaceTreeItems.Clear();
            foreach (var node in tree)
            {
                _workspaceTreeItems.Add(new WorkspaceTreeItem(node, showCounts));
            }

            // Cached Git badges for the new rows (a fresh git status runs after full scans)
            ApplyGitStatusToTree();
            UpdateWorkspaceUi();

            if (!string.IsNullOrWhiteSpace(_explorerFilterQuery))
            {
                SetExplorerFoldersExpanded(true);
            }
        }

        private void UpdateBrokenLinks()
        {
            _brokenLinkItems.Clear();
            if (_explorerSnapshot != null)
            {
                foreach (var diagnostic in _explorerSnapshot.BrokenLinks)
                {
                    _brokenLinkItems.Add(new BrokenLinkItem(diagnostic));
                }
            }
            UpdateBrokenLinksStrip();
        }

        private void UpdateBrokenLinksStrip()
        {
            var count = _brokenLinkItems.Count;
            WorkspaceBrokenLinksExpander.Visibility = count > 0 && _workspaceRoot != null ? Visibility.Visible : Visibility.Collapsed;
            var header = BrokenLinkItem.HeaderText(count);
            WorkspaceBrokenLinksCountText.Text = header;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(WorkspaceBrokenLinksCountText, header);
        }

        private void UpdateExplorerStatusText()
        {
            string text;
            if (_workspaceRoot == null)
            {
                text = string.Empty;
            }
            else if (_explorerSnapshot != null)
            {
                text = WorkspaceExplorerDisplay.StatusText(_explorerSnapshot, DateTimeOffset.UtcNow, _explorerSettings.LoadRespectGitIgnore());
            }
            else if (_isWorkspaceIndexing)
            {
                text = _explorerScanProgress > 0 ? $"Scanning… {_explorerScanProgress:N0} files" : "Scanning…";
            }
            else
            {
                text = string.Empty;
            }

            WorkspaceExplorerStatusText.Text = text;
            WorkspaceExplorerStatusText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ToolTipService.SetToolTip(WorkspaceExplorerStatusText, text.Length > 0 ? text : null);
        }

        private void ExplorerStatusTimer_Tick(object? sender, object e)
        {
            if (_explorerSnapshot != null && _isOutlineOpen && _sidebarView == WorkspaceSettingsService.FilesView)
            {
                UpdateExplorerStatusText();
            }
        }

        /// <summary>
        /// Incremental update after a save (MainWindow.FileOps.cs): re-counts and re-links the file and
        /// re-validates links pointing at it. Badges update in place; a new file rebuilds the tree.
        /// </summary>
        private async void UpdateWorkspaceExplorerFile(string filePath, string content)
        {
            var snapshot = _explorerSnapshot;
            var root = _workspaceRoot;
            if (snapshot == null || root == null || string.IsNullOrEmpty(filePath)) return;
            if (!WorkspaceIndexService.IsSupportedFile(filePath)) return;

            try
            {
                var fullPath = Path.GetFullPath(filePath);
                if (!CrossFileLinkResolverService.IsInsideRoot(fullPath, snapshot.RootPath, CrossFileLinkResolver.PathComparison)) return;

                var updated = await Task.Run(() => WorkspaceExplorer.UpdateFile(snapshot, fullPath, content));
                if (ReferenceEquals(updated, snapshot)
                    || !ReferenceEquals(_explorerSnapshot, snapshot)
                    || !string.Equals(root, _workspaceRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _explorerSnapshot = updated;
                if (updated.Files.Count != snapshot.Files.Count)
                {
                    RebuildExplorerTree();
                }
                else
                {
                    var nodes = WorkspaceExplorerDisplay.IndexByPath(updated.Tree);
                    foreach (var item in WorkspaceTreeItem.Flatten(_workspaceTreeItems))
                    {
                        if (nodes.TryGetValue(item.FullPath, out var node))
                        {
                            item.ApplyCounts(node.DiagramCount, node.BrokenLinkCount);
                        }
                    }
                }

                UpdateBrokenLinks();
                UpdateExplorerStatusText();
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Explorer update after save failed: {ex.Message}");
            }
        }

        #endregion

        #region Explorer filter, collapse all, broken links

        private void WorkspaceExplorerFilterBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_explorerFilterTimer == null) return;
            _explorerFilterTimer.Stop();
            _explorerFilterTimer.Start();
        }

        private void ExplorerFilterTimer_Tick(object? sender, object e)
        {
            _explorerFilterTimer?.Stop();
            ApplyExplorerFilterNow();
        }

        private void ApplyExplorerFilterNow()
        {
            var query = (WorkspaceExplorerFilterBox.Text ?? string.Empty).Trim();
            if (string.Equals(query, _explorerFilterQuery, StringComparison.Ordinal)) return;
            _explorerFilterQuery = query;
            RebuildExplorerTree();
        }

        /// <summary>Enter opens the first match, Down moves into the tree, Esc clears the filter and returns to the tree.</summary>
        private void WorkspaceExplorerFilterBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Enter:
                    {
                        _explorerFilterTimer?.Stop();
                        ApplyExplorerFilterNow();
                        var first = WorkspaceExplorerDisplay.FirstFile(_workspaceTreeItems.Select(i => i.Node));
                        if (first != null)
                        {
                            _ = OpenWorkspaceFileAsync(first.FullPath, lineNumber: null);
                        }
                        e.Handled = true;
                        break;
                    }
                case Windows.System.VirtualKey.Down:
                    _explorerFilterTimer?.Stop();
                    ApplyExplorerFilterNow();
                    if (_workspaceTreeItems.Count > 0)
                    {
                        WorkspaceTreeView.Focus(FocusState.Keyboard);
                        e.Handled = true;
                    }
                    break;
                case Windows.System.VirtualKey.Escape:
                    _explorerFilterTimer?.Stop();
                    if (!string.IsNullOrEmpty(WorkspaceExplorerFilterBox.Text))
                    {
                        WorkspaceExplorerFilterBox.Text = string.Empty;
                    }
                    ApplyExplorerFilterNow();
                    if (_workspaceTreeItems.Count > 0) WorkspaceTreeView.Focus(FocusState.Keyboard);
                    e.Handled = true;
                    break;
            }
        }

        private void WorkspaceExplorerCollapseAll_Click(object sender, RoutedEventArgs e) => SetExplorerFoldersExpanded(false);

        /// <summary>
        /// Expands or collapses every realised folder row. Child rows are realised only after their
        /// parent expands, so expanding repeats on the next layout passes (bounded).
        /// </summary>
        private void SetExplorerFoldersExpanded(bool expand, int pass = 0)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try
                {
                    var changed = false;
                    var items = WorkspaceTreeItem.Flatten(_workspaceTreeItems).Where(i => i.IsFolder).ToList();
                    if (!expand) items.Reverse();
                    foreach (var item in items)
                    {
                        if (WorkspaceTreeView.ContainerFromItem(item) is TreeViewItem container && container.IsExpanded != expand)
                        {
                            container.IsExpanded = expand;
                            changed = true;
                        }
                    }

                    if (expand && changed && pass < 8)
                    {
                        SetExplorerFoldersExpanded(true, pass + 1);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug($"Explorer expand/collapse failed: {ex.Message}");
                }
            });
        }

        private void WorkspaceBrokenLinksList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not BrokenLinkItem item) return;
            _ = OpenWorkspaceFileAsync(item.FullPath, item.Line);
        }

        private void WorkspaceBrokenLinksExpander_Expanding(Expander sender, ExpanderExpandingEventArgs args)
        {
            if (!_isPopulatingExplorer) _explorerSettings.SaveBrokenLinksExpanded(true);
        }

        private void WorkspaceBrokenLinksExpander_Collapsed(Expander sender, ExpanderCollapsedEventArgs args)
        {
            if (!_isPopulatingExplorer) _explorerSettings.SaveBrokenLinksExpanded(false);
        }

        #endregion

        #region Ctrl+Shift+B and View > Workspace Explorer

        /// <summary>
        /// Ctrl+Shift+B: shows the sidebar's Explorer (Files) view and focuses its filter box; pressed
        /// again while the Explorer is visible and has focus, it closes the sidebar.
        /// </summary>
        private void ToggleWorkspaceExplorer()
        {
            if (IsWorkspaceExplorerVisible() && IsFocusWithin(OutlinePanel))
            {
                SetOutlineOpen(false);
                SyncWorkspaceExplorerMenuItem();
                CodeEditor.Focus(FocusState.Programmatic);
                return;
            }

            ShowWorkspaceExplorer();
        }

        private void ShowWorkspaceExplorer()
        {
            ShowSidebarView(WorkspaceSettingsService.FilesView);
            SyncWorkspaceExplorerMenuItem();

            if (_workspaceRoot != null && WorkspaceExplorerFilterBox.Visibility == Visibility.Visible)
            {
                FocusSidebarTextBox(WorkspaceExplorerFilterBox);
            }
            else
            {
                DispatcherQueue.TryEnqueue(() => WorkspaceOpenFolderButton.Focus(FocusState.Programmatic));
            }
        }

        /// <summary>View > Workspace Explorer (Ctrl+Shift+B): a toggle item mirroring the Explorer's visibility.</summary>
        private void WorkspaceExplorerMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (IsWorkspaceExplorerVisible())
            {
                SetOutlineOpen(false);
            }
            else
            {
                ShowWorkspaceExplorer();
            }

            if (sender is ToggleMenuFlyoutItem toggle) toggle.IsChecked = IsWorkspaceExplorerVisible();
        }

        private bool IsWorkspaceExplorerVisible() =>
            _isOutlineOpen && _sidebarView == WorkspaceSettingsService.FilesView && OutlinePanel.Visibility == Visibility.Visible;

        /// <summary>Keeps View > Workspace Explorer checked while the Explorer is shown (looked up by name: the item lives in the menu bar).</summary>
        private void SyncWorkspaceExplorerMenuItem()
        {
            try
            {
                if ((Content as FrameworkElement)?.FindName("WorkspaceExplorerMenuItem") is ToggleMenuFlyoutItem item)
                {
                    item.IsChecked = IsWorkspaceExplorerVisible();
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Workspace Explorer menu state not updated: {ex.Message}");
            }
        }

        private bool IsFocusWithin(DependencyObject container)
        {
            try
            {
                var root = Content?.XamlRoot;
                if (root == null) return false;
                var current = FocusManager.GetFocusedElement(root) as DependencyObject;
                while (current != null)
                {
                    if (ReferenceEquals(current, container)) return true;
                    current = VisualTreeHelper.GetParent(current);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Focus check failed: {ex.Message}");
            }
            return false;
        }

        #endregion

        #region Preview links and navigation guard (C7)

        /// <summary>
        /// The preview may only ever show the renderer page: https://appassets/UnifiedRenderer.html
        /// (any query). Everything else (a link the page didn't intercept, a script redirect) is
        /// cancelled. Never touches the ready state: the page's ready message still comes after the
        /// initial navigation, which this allows.
        /// </summary>
        private void PreviewBrowser_NavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
        {
            if (WorkspaceExplorerDisplay.IsRendererPage(args.Uri, AssetsVirtualHost, "/UnifiedRenderer.html"))
            {
                return;
            }

            args.Cancel = true;
            _logger.LogDebug($"Preview navigation blocked ({WorkspaceExplorerDisplay.DescribeForLog(args.Uri)})");
        }

        /// <summary>A popup (target=_blank, window.open that bypassed the page override): never opened; routed like a clicked link.</summary>
        private void PreviewBrowser_NewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
        {
            args.Handled = true;
            var uri = args.Uri;
            if (Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
                && (string.Equals(parsed.Host, AssetsVirtualHost, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(parsed.Host, MermaidVersionResolver.UserDataVirtualHost, StringComparison.OrdinalIgnoreCase)))
            {
                // A page-relative link resolved against the app's virtual host: not a document link
                _logger.LogDebug("Preview popup to the app's own virtual host ignored");
                return;
            }

            if (_presentation.IsActive || _walkthrough.IsActive || _isClosed) return;
            _ = HandleExternalOrWorkspaceLinkAsync(uri, "newWindow");
        }

        /// <summary>Cancel-only guards for the secondary renderers (Split Compare, Theme Studio, Studio preview).</summary>
        private void SecondaryRenderer_NavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
        {
            if (WorkspaceExplorerDisplay.IsRendererPage(args.Uri, AssetsVirtualHost, "/UnifiedRenderer.html")) return;
            args.Cancel = true;
            _logger.LogDebug($"Secondary preview navigation blocked ({WorkspaceExplorerDisplay.DescribeForLog(args.Uri)})");
        }

        private void SecondaryRenderer_NewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
        {
            args.Handled = true;
            _logger.LogDebug($"Secondary preview popup blocked ({WorkspaceExplorerDisplay.DescribeForLog(args.Uri)})");
        }

        /// <summary>
        /// workspaceNavigateLink from the page: a link clicked in the preview (Markdown, a Mermaid
        /// click node or window.open). Only for the active document, never during Presentation Mode.
        /// </summary>
        private void HandleWorkspaceNavigateLink(WebMessage message)
        {
            var link = WorkspaceWebMessages.ReadNavigateLink(message);
            var docId = link?.DocId;
            if (link == null || string.IsNullOrEmpty(docId)) return;
            if (_presentation.IsActive || _walkthrough.IsActive || _isClosed) return;

            var active = _tabService.ActiveTab;
            if (active == null || !string.Equals(docId, active.Id.ToString("N"), StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogDebug("Preview link for another document ignored");
                return;
            }

            // v2.1 [[wiki]] links resolve through the workspace link graph (MainWindow.V210Workspace.cs); the wiki:
            // scheme never reaches CrossFileLinkResolverService (which would block it)
            if (link.Href != null && link.Href.StartsWith("wiki:", StringComparison.OrdinalIgnoreCase))
            {
                _ = HandleWikiNavigateLinkAsync(link.Href);
                return;
            }

            // Resolution is done by CrossFileLinkResolverService against the active file and the workspace root
            CrossFileLinkResolverService resolver = CrossFileLinkResolver;
            _ = HandleExternalOrWorkspaceLinkAsync(link.Href, link.Source, resolver, link.NodeId, link.DiagramIndex);
        }

        /// <summary>
        /// Resolves <paramref name="href"/> and acts on it: opens a workspace file (and its anchor),
        /// jumps within the current file, confirms and opens an http(s) URL in the browser, or explains
        /// why the link can't be followed. Local files are never shell-launched. v1.8 (C6): a clicked
        /// Mermaid node link to a diagram file drills into it (the child tab gets the trail).
        /// </summary>
        private async Task HandleExternalOrWorkspaceLinkAsync(string? href, string source, CrossFileLinkResolverService? resolver = null,
            string? nodeId = null, int? diagramIndex = null)
        {
            try
            {
                resolver ??= CrossFileLinkResolver;
                var activePath = string.IsNullOrEmpty(_currentFilePath) ? null : _currentFilePath;
                var resolution = resolver.Resolve(href, activePath, _workspaceRoot);
                _logger.LogInformation($"Preview link ({source}): {resolution.Kind}{(string.IsNullOrEmpty(resolution.Reason) ? string.Empty : " - " + resolution.Reason)}");
                _logger.LogDebug($"Preview link target: {LogSanitizer.Sanitize(href, 120)}");

                switch (resolution.Kind)
                {
                    case CrossFileLinkKind.LocalFile:
                        if (string.IsNullOrEmpty(resolution.FullPath)) return;
                        if (source == "mermaid" && !_presentation.IsActive
                            && SubDiagramNavigationService.IsDiagramTarget(resolution, ReadSubDiagramCandidateText))
                        {
                            // The crumb title: the link's own title when the node has one, else the child's title
                            var linkTitle = nodeId == null ? null : FindSubDiagramLink(diagramIndex ?? 0, nodeId)?.Title;
                            await DrillIntoAsync(resolution.FullPath, resolution.DiagramIndex, linkTitle, nodeId, diagramIndex ?? 0);
                            return;
                        }
                        await OpenWorkspaceFileAsync(resolution.FullPath, lineNumber: null);
                        if (string.Equals(_currentFilePath, resolution.FullPath, StringComparison.OrdinalIgnoreCase))
                        {
                            RevealResolvedAnchor(resolution);
                        }
                        break;

                    case CrossFileLinkKind.AnchorOnly:
                        RevealResolvedAnchor(resolution);
                        break;

                    case CrossFileLinkKind.ExternalUrl:
                        {
                            var url = resolution.ExternalUrl;
                            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var target)
                                || (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps))
                            {
                                ShowToast("Blocked: this link can't be opened");
                                return;
                            }
                            if (!await ConfirmExternalLinkAsync(url)) return;
                            await Windows.System.Launcher.LaunchUriAsync(target);
                            break;
                        }

                    case CrossFileLinkKind.Blocked:
                        ShowToast("Blocked: " + (resolution.Reason ?? "this link can't be opened"));
                        break;

                    default:
                        ShowToast("Not found: " + (resolution.Reason ?? "the link target doesn't exist"));
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Preview link not followed: {ex.Message}");
            }
        }

        /// <summary>A Markdown link target's text (at most 2 MB) to tell whether it contains a Mermaid diagram; null when unreadable.</summary>
        private static string? ReadSubDiagramCandidateText(string path)
        {
            try
            {
                var info = new FileInfo(path);
                return info.Exists && info.Length <= SubDiagramNavigationService.MaxReadBytes ? File.ReadAllText(path) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Jumps to the heading / #diagram-N / #L42 of a resolved link in the (now active) editor.</summary>
        private void RevealResolvedAnchor(CrossFileLinkResolution resolution)
        {
            if (resolution.Anchor == null && resolution.DiagramIndex == null && resolution.Line == null) return;

            var line = CrossFileLinkResolverService.ResolveAnchorLine(CodeEditor.Text, IsMarkdownContent(_currentContentType), resolution);
            if (line is > 0)
            {
                RevealSourceLine(line.Value);
            }
            else
            {
                ShowToast("Not found: " + (resolution.Anchor != null ? $"#{resolution.Anchor}" : "that part of the file"));
            }
        }

        /// <summary>ExternalLinkDialog, unless links were trusted for this session. True to open.</summary>
        private async Task<bool> ConfirmExternalLinkAsync(string url)
        {
            if (_externalLinksTrustedThisSession) return true;
            if (IsContentDialogOpen()) return false;

            ExternalLinkUrlText.Text = url.Length > 400 ? url.Substring(0, 400) + "…" : url;
            ToolTipService.SetToolTip(ExternalLinkUrlText, url.Length > 400 ? url.Substring(0, 400) : url);
            ExternalLinkTrustSessionCheckBox.IsChecked = false;

            var result = await PrepareDialog(ExternalLinkDialog).ShowAsync();
            if (result != ContentDialogResult.Primary) return false;

            if (ExternalLinkTrustSessionCheckBox.IsChecked == true)
            {
                _externalLinksTrustedThisSession = true;
            }
            return true;
        }

        #endregion
    }
}
