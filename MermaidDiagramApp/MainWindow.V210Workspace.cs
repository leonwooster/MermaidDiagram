// MainWindow.V210Workspace.cs
// Partial class for MainWindow containing the v2.1 Multi-File Docs Workspace UI (spec §3.5): the Insights Dock Links tab
// (graph summary, filter + scope, broken links / cycles / backlinks list with click-to-jump), the status-bar broken-link
// chip, Alt+F7 / Tools > Check Workspace Links, [[wiki]] link navigation from the preview (the host strips "wiki:" and
// resolves through WorkspaceLinkGraphService; the scheme never reaches CrossFileLinkResolverService), broken-link
// markers in the rendered Markdown, and File > Export Workspace… (WorkspaceExportDialog → WorkspaceBatchExporter with
// the preview's renderer). The graph updates incrementally on save; Refresh rebuilds it (no folder watcher in 2.1).

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        private static readonly TimeSpan WorkspaceLinksFilterDelay = TimeSpan.FromMilliseconds(150);

        private WorkspaceLinkGraphService? _workspaceLinkGraphService;
        private WorkspaceLinkGraph? _workspaceGraph;
        private Task<WorkspaceLinkGraph?>? _workspaceGraphBuild;
        private string? _workspaceGraphBuildRoot;
        private readonly ObservableCollection<WorkspaceLinkItem> _workspaceLinkItems = new();
        private DispatcherTimer? _workspaceLinksFilterTimer;
        private bool _isWorkspaceExporting;
        private CancellationTokenSource? _workspaceExportCts;
        private string? _workspaceExportFolder;
        private string? _workspaceExportReportPath;

        private WorkspaceLinkGraphService WorkspaceLinkGraphs =>
            _workspaceLinkGraphService ??= ResolveAppService<WorkspaceLinkGraphService>()
                ?? new WorkspaceLinkGraphService(WorkspaceExplorer, SubDiagramNavigation, CrossFileLinkResolver);

        /// <summary>From InitializeInsightsDock.</summary>
        private void InitializeV210Workspace()
        {
            WorkspaceLinksList.ItemsSource = _workspaceLinkItems;
            _workspaceLinksFilterTimer = new DispatcherTimer { Interval = WorkspaceLinksFilterDelay };
            _workspaceLinksFilterTimer.Tick += WorkspaceLinksFilterTimer_Tick;
            WorkspaceLinksScopeCombo.SelectedIndex = 0;
            RefreshWorkspaceLinkItems();
        }

        /// <summary>Builds the graph once per open folder (Links tab shown, lint workspace, wiki link click).</summary>
        private void EnsureWorkspaceGraph()
        {
            var root = _workspaceRoot;
            if (string.IsNullOrEmpty(root))
            {
                _workspaceGraph = null;
                RefreshWorkspaceLinkItems();
                return;
            }
            if (_workspaceGraph != null && string.Equals(_workspaceGraph.RootPath, root, StringComparison.OrdinalIgnoreCase)) return;
            _ = BuildWorkspaceGraphAsync(showProgress: true);
        }

        /// <summary>Alt+F7 / Tools > Check Workspace Links / palette Tools.CheckWorkspaceLinks: rebuild + Links tab.</summary>
        private void CheckWorkspaceLinks()
        {
            ShowInsightsTab("Links");
            _workspaceGraph = null;
            _ = BuildWorkspaceGraphAsync(showProgress: true, force: true);
        }

        private void CheckWorkspaceLinks_Click(object sender, RoutedEventArgs e) => CheckWorkspaceLinks();

        private void WorkspaceLinksRefresh_Click(object sender, RoutedEventArgs e) => CheckWorkspaceLinks();

        private void WorkspaceLinkStatusButton_Click(object sender, RoutedEventArgs e)
        {
            ShowInsightsTab("Links");
            WorkspaceLinksScopeCombo.SelectedIndex = 1;
        }

        /// <summary>Builds (or joins the running build of) the link graph of the open folder on the thread pool.</summary>
        private Task<WorkspaceLinkGraph?> BuildWorkspaceGraphAsync(bool showProgress, bool force = false)
        {
            var root = _workspaceRoot;
            if (string.IsNullOrEmpty(root)) return Task.FromResult<WorkspaceLinkGraph?>(null);
            if (!force && _workspaceGraph != null && string.Equals(_workspaceGraph.RootPath, root, StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<WorkspaceLinkGraph?>(_workspaceGraph);
            }
            if (_workspaceGraphBuild != null && !_workspaceGraphBuild.IsCompleted
                && string.Equals(_workspaceGraphBuildRoot, root, StringComparison.OrdinalIgnoreCase))
            {
                return _workspaceGraphBuild;
            }

            _workspaceGraphBuildRoot = root;
            _workspaceGraphBuild = BuildWorkspaceGraphCoreAsync(root, showProgress);
            return _workspaceGraphBuild;
        }

        private async Task<WorkspaceLinkGraph?> BuildWorkspaceGraphCoreAsync(string root, bool showProgress)
        {
            try
            {
                if (showProgress) WorkspaceGraphSummaryText.Text = "Scanning links…";
                var service = WorkspaceLinkGraphs;
                var progress = showProgress
                    ? new Progress<WorkspaceScanProgress>(p => WorkspaceGraphSummaryText.Text = $"Scanning links: {p.Phase} {p.Done}/{p.Total}")
                    : null;
                var graph = await Task.Run(() => service.BuildAsync(root, null, progress, CancellationToken.None));
                if (!string.Equals(_workspaceRoot, root, StringComparison.OrdinalIgnoreCase)) return null; // folder changed meanwhile
                _workspaceGraph = graph;
                RefreshWorkspaceLinkItems();
                _ = PushBrokenLinkMarkersAsync();
                return graph;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Workspace link graph failed: {ex.Message}");
                WorkspaceGraphSummaryText.Text = "Links could not be checked: " + ex.Message;
                return null;
            }
        }

        /// <summary>After a successful save (FileOps, via V210History): incremental graph update.</summary>
        internal void UpdateWorkspaceGraphAfterSave(string fullPath, string text)
        {
            var graph = _workspaceGraph;
            if (graph == null || string.IsNullOrEmpty(fullPath)) return;
            if (!CrossFileLinkResolverService.IsInsideRoot(fullPath, graph.RootPath, CrossFileLinkResolver.PathComparison)) return;
            var service = WorkspaceLinkGraphs;
            _ = Task.Run(() => service.Update(graph, fullPath, text)).ContinueWith(t =>
            {
                if (t.Status != TaskStatus.RanToCompletion) return;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!ReferenceEquals(_workspaceGraph, graph)) return;
                    _workspaceGraph = t.Result;
                    RefreshWorkspaceLinkItems();
                    _ = PushBrokenLinkMarkersAsync();
                });
            }, TaskScheduler.Default);
        }

        /// <summary>Fills the Links list from the graph, scope and filter; updates the summary, chip, tab count and empty state.</summary>
        private void RefreshWorkspaceLinkItems()
        {
            try
            {
                _workspaceLinkItems.Clear();
                var graph = _workspaceGraph;
                var hasFolder = !string.IsNullOrEmpty(_workspaceRoot);
                WorkspaceLinksOpenFolderButton.Visibility = hasFolder ? Visibility.Collapsed : Visibility.Visible;
                if (!hasFolder || graph == null)
                {
                    WorkspaceGraphSummaryText.Text = hasFolder ? WorkspaceGraphSummaryText.Text : string.Empty;
                    WorkspaceLinksEmptyText.Text = hasFolder ? "Press Refresh (Alt+F7) to check links across documents." : "Open a folder to see links across documents";
                    WorkspaceLinksEmptyPanel.Visibility = Visibility.Visible;
                    WorkspaceLinkStatusButton.Visibility = Visibility.Collapsed;
                    SetInsightsTabCount("Links", 0);
                    return;
                }

                WorkspaceGraphSummaryText.Text = V210Display.WorkspaceSummaryText(graph.Summary) + (graph.Truncated ? " (truncated)" : string.Empty);
                var broken = graph.Summary.Broken;
                WorkspaceLinkStatusText.Text = V210Display.LinkChipText(broken);
                WorkspaceLinkStatusButton.Visibility = broken > 0 ? Visibility.Visible : Visibility.Collapsed;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(WorkspaceLinkStatusButton, broken + " broken workspace links");

                var scope = WorkspaceLinksScopeCombo.SelectedIndex;
                IEnumerable<WorkspaceLinkItem> items;
                if (scope == 3)
                {
                    items = BacklinkItems(graph);
                }
                else
                {
                    IEnumerable<WorkspaceLinkDiagnostic> diagnostics = graph.Diagnostics;
                    if (scope == 1) diagnostics = diagnostics.Where(d => d.RuleId != "LINK005" && d.RuleId != "LINK008");
                    else if (scope == 2) diagnostics = diagnostics.Where(d => d.CyclePath != null && d.CyclePath.Count > 0);
                    items = diagnostics.Select(d => new WorkspaceLinkItem(d));
                }

                var filter = WorkspaceLinksFilterBox.Text?.Trim() ?? string.Empty;
                foreach (var item in items)
                {
                    if (filter.Length > 0
                        && item.Message.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0
                        && item.LocationText.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0
                        && item.Target.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0
                        && item.RuleId.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }
                    _workspaceLinkItems.Add(item);
                }

                SetInsightsTabCount("Links", graph.Diagnostics.Count(d => d.Severity >= LintSeverity.Warn));
                WorkspaceLinksEmptyText.Text = scope == 3 ? "No other document links to this file." : "No broken links. \U0001F389";
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(WorkspaceLinksEmptyText,
                    scope == 3 ? "No other document links to this file." : "No broken links.");
                WorkspaceLinksEmptyPanel.Visibility = _workspaceLinkItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Links list not refreshed: {ex.Message}");
            }
        }

        private IEnumerable<WorkspaceLinkItem> BacklinkItems(WorkspaceLinkGraph graph)
        {
            var active = _currentFilePath;
            if (string.IsNullOrEmpty(active)) yield break;
            var key = graph.FullPaths.FirstOrDefault(kv => string.Equals(kv.Value, active, StringComparison.OrdinalIgnoreCase)).Key;
            if (key == null || !graph.Backlinks.TryGetValue(key, out var edges)) yield break;
            foreach (var edge in edges)
            {
                var rel = edge.Link.SourceRelativePath;
                var full = Path.Combine(graph.RootPath, rel.Replace('/', Path.DirectorySeparatorChar));
                yield return new WorkspaceLinkItem(edge, full, rel);
            }
        }

        private void WorkspaceLinksFilterBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            _workspaceLinksFilterTimer?.Stop();
            _workspaceLinksFilterTimer?.Start();
        }

        private void WorkspaceLinksFilterTimer_Tick(object? sender, object e)
        {
            _workspaceLinksFilterTimer?.Stop();
            RefreshWorkspaceLinkItems();
        }

        private void WorkspaceLinksScopeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            RefreshWorkspaceLinkItems();
        }

        private async void WorkspaceLinksList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not WorkspaceLinkItem item) return;
            try
            {
                if (string.Equals(item.SourceFullPath, _currentFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    RevealAndHighlightEditorLine(item.Line);
                }
                else
                {
                    await OpenWorkspaceFileAsync(item.SourceFullPath, item.Line);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Link navigation failed: {ex.Message}");
            }
        }

        #region Wiki links + broken-link markers in the preview

        /// <summary>workspaceNavigateLink with href "wiki:target#anchor" (the renderer's mddWikiLink rule): resolve via the graph.</summary>
        private async Task HandleWikiNavigateLinkAsync(string href)
        {
            try
            {
                var active = _currentFilePath;
                if (string.IsNullOrEmpty(active) || string.IsNullOrEmpty(_workspaceRoot))
                {
                    await ShowMessageAsync("Wiki link", "Open a folder and save the document to follow [[wiki]] links.");
                    return;
                }
                var graph = await BuildWorkspaceGraphAsync(showProgress: false);
                if (graph == null) return;
                var target = WorkspaceLinkGraphs.ResolveForNavigation(graph, active, href);
                if (target == null)
                {
                    _logger.LogInformation("Wiki link not resolved");
                    ShowInsightsTab("Links");
                    WorkspaceLinksFilterBox.Text = href.StartsWith("wiki:", StringComparison.OrdinalIgnoreCase) ? href.Substring(5) : href;
                    return;
                }

                if (!string.Equals(target.FullPath, _currentFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    await OpenWorkspaceFileAsync(target.FullPath, target.Line);
                }
                else if (target.Line is > 0)
                {
                    RevealAndHighlightEditorLine(target.Line.Value);
                }

                if (target.DiagramIndex.HasValue && !string.IsNullOrEmpty(target.NodeId))
                {
                    await RevealDiagramElementAsync(target.DiagramIndex.Value, target.NodeId);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Wiki link navigation failed: {ex.Message}");
            }
        }

        /// <summary>window.revealDiagramElement(diagramIndex, elementId) after the target rendered; retries once after a render.</summary>
        private async Task RevealDiagramElementAsync(int diagramIndex, string elementId)
        {
            var script = "window.revealDiagramElement ? window.revealDiagramElement(" + diagramIndex + "," + JsonSerializer.Serialize(elementId) + ") : 'not-found'";
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var result = await ExecuteRendererScriptAsync(script);
                if (result != null && result.Contains("success", StringComparison.Ordinal)) return;
                await Task.Delay(400);
            }
        }

        /// <summary>window.setBrokenLinkMarkers([{href, message}]) for the active document's broken links.</summary>
        private async Task PushBrokenLinkMarkersAsync()
        {
            var graph = _workspaceGraph;
            var active = _currentFilePath;
            if (graph == null || string.IsNullOrEmpty(active)) return;
            var markers = graph.Diagnostics
                .Where(d => d.Severity >= LintSeverity.Warn && string.Equals(d.Detail.SourceFullPath, active, StringComparison.OrdinalIgnoreCase))
                .Select(d => new Dictionary<string, string> { ["href"] = d.Detail.Target, ["message"] = d.RuleId + ": " + d.Detail.Message })
                .Take(500)
                .ToList();
            await ExecuteRendererScriptAsync("window.setBrokenLinkMarkers && window.setBrokenLinkMarkers(" + JsonSerializer.Serialize(markers) + ")");
        }

        #endregion

        #region Workspace export (WorkspaceExportDialog)

        private async void WorkspaceBatchExport_Click(object sender, RoutedEventArgs e) => await ShowWorkspaceExportDialogAsync();

        private async Task ShowWorkspaceExportDialogAsync()
        {
            try
            {
                var root = _workspaceRoot;
                if (string.IsNullOrEmpty(root))
                {
                    await ShowMessageAsync("Export Workspace", "Open a folder first (File > Open Folder…).");
                    return;
                }
                if (IsContentDialogOpen()) return;

                // Defaults are applied in code before ShowAsync (Click handlers, no initial Checked events)
                WorkspaceExportSvgCheckBox.IsChecked = true;
                WorkspaceExportPngCheckBox.IsChecked = false;
                WorkspaceExportIndexCheckBox.IsChecked = true;
                WorkspaceExportHtmlCheckBox.IsChecked = true;
                WorkspaceExportPptxCheckBox.IsChecked = false;
                if (string.IsNullOrWhiteSpace(WorkspaceExportOutputBox.Text)) WorkspaceExportOutputBox.Text = Path.Combine(root, "export");
                if (WorkspaceExportThemeCombo.SelectedIndex < 0) WorkspaceExportThemeCombo.SelectedIndex = 0;
                if (double.IsNaN(WorkspaceExportScaleNumberBox.Value)) WorkspaceExportScaleNumberBox.Value = 2;
                WorkspaceExportSourceText.Text = "Workspace: " + root;
                WorkspaceExportProgressBar.Value = 0;
                WorkspaceExportStatusText.Text = string.Empty;
                WorkspaceExportCancelButton.IsEnabled = false;
                UpdateWorkspaceExportUi();

                WorkspaceExportDialog.XamlRoot = Content.XamlRoot;
                WorkspaceExportDialog.RequestedTheme = DialogTheme;
                await WorkspaceExportDialog.ShowAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Workspace export dialog failed: {ex.Message}");
            }
        }

        private WorkspaceExportFormats SelectedWorkspaceExportFormats()
        {
            var formats = WorkspaceExportFormats.None;
            if (WorkspaceExportSvgCheckBox.IsChecked == true) formats |= WorkspaceExportFormats.Svg;
            if (WorkspaceExportPngCheckBox.IsChecked == true) formats |= WorkspaceExportFormats.Png;
            if (WorkspaceExportIndexCheckBox.IsChecked == true) formats |= WorkspaceExportFormats.MarkdownIndex;
            if (WorkspaceExportHtmlCheckBox.IsChecked == true) formats |= WorkspaceExportFormats.HtmlBundle;
            if (WorkspaceExportPptxCheckBox.IsChecked == true) formats |= WorkspaceExportFormats.Pptx;
            return formats;
        }

        private void WorkspaceExportFormatCheckBox_Click(object sender, RoutedEventArgs e) => UpdateWorkspaceExportUi();

        private void UpdateWorkspaceExportUi()
        {
            WorkspaceExportDialog.IsPrimaryButtonEnabled = !_isWorkspaceExporting && SelectedWorkspaceExportFormats() != WorkspaceExportFormats.None;
            WorkspaceExportScaleNumberBox.IsEnabled = WorkspaceExportPngCheckBox.IsChecked == true || WorkspaceExportPptxCheckBox.IsChecked == true;
        }

        private async void WorkspaceExportBrowse_Click(object sender, RoutedEventArgs e)
        {
            var folder = await PickBatchFolderAsync("WorkspaceExportOutput");
            if (folder != null) WorkspaceExportOutputBox.Text = folder;
        }

        private void WorkspaceExportCancel_Click(object sender, RoutedEventArgs e) => _workspaceExportCts?.Cancel();

        private void WorkspaceExportDialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
        {
            // Closing while exporting stops the export; the report is still written with Cancelled = true
            if (_isWorkspaceExporting) _workspaceExportCts?.Cancel();
        }

        private void WorkspaceExportDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            args.Cancel = true; // the dialog stays open for progress
            if (_isWorkspaceExporting) return;
            var root = _workspaceRoot;
            var formats = SelectedWorkspaceExportFormats();
            var output = WorkspaceExportOutputBox.Text?.Trim() ?? string.Empty;
            string? problem = null;
            if (string.IsNullOrEmpty(root)) problem = "Open a folder first.";
            else if (formats == WorkspaceExportFormats.None) problem = "Choose at least one format.";
            else if (output.Length == 0 || !Path.IsPathRooted(output)) problem = "Choose an output folder.";
            else if ((formats & (WorkspaceExportFormats.Svg | WorkspaceExportFormats.Png | WorkspaceExportFormats.Pptx)) != 0
                && (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null))
            {
                problem = "The preview is still loading; SVG, PNG and PowerPoint use its diagram renderer. Try again in a moment.";
            }
            if (problem != null)
            {
                WorkspaceExportStatusText.Text = problem;
                return;
            }

            var scale = double.IsNaN(WorkspaceExportScaleNumberBox.Value) ? 2 : (int)System.Math.Round(WorkspaceExportScaleNumberBox.Value);
            var request = new WorkspaceExportRequest(root!, output, formats, PngScale: System.Math.Clamp(scale, 1, 4))
            {
                MermaidScriptPath = Path.Combine(AppContext.BaseDirectory, "Assets", "mermaid.min.js"),
            };
            _ = RunWorkspaceExportAsync(request, WorkspaceExportThemeCombo.SelectedIndex == 1);
        }

        private async Task RunWorkspaceExportAsync(WorkspaceExportRequest request, bool defaultTheme)
        {
            _isWorkspaceExporting = true;
            var cts = new CancellationTokenSource();
            _workspaceExportCts = cts;
            var theme = defaultTheme ? MermaidThemeConfigBuilder.ForExport(ThemePresetService.DefaultPreset) : CurrentExportThemeConfig;
            var previousTheme = _batchExportTheme;
            _batchExportTheme = theme;
            WorkspaceExportCancelButton.IsEnabled = true;
            WorkspaceExportProgressBar.IsIndeterminate = true;
            UpdateWorkspaceExportUi();
            try
            {
                WorkspaceExportStatusText.Text = "Scanning the workspace…";
                var graph = await BuildWorkspaceGraphAsync(showProgress: false);
                if (graph == null) throw new InvalidOperationException("The workspace could not be scanned.");

                var plan = await Task.Run(() => WorkspaceExportPlanner.Plan(graph, request, ReadTextOrNull), cts.Token);
                var renderer = new WorkspaceWebViewRendererAdapter(
                    (code, _, ct) => DispatcherQueueTasks.RunAsync(DispatcherQueue, () => RenderBatchSvgWithPreviewAsync(code, ct)),
                    (svg, scale, ct) => _diagramExportService.RasterizeSvgToPngAsync(svg, scale, theme.Background));
                var exporter = new WorkspaceBatchExporter(renderer, ReadTextOrNull, WriteBytesAtomic);
                var progress = new Progress<WorkspaceExportProgress>(p =>
                {
                    WorkspaceExportProgressBar.IsIndeterminate = false;
                    WorkspaceExportProgressBar.Maximum = System.Math.Max(1, p.Total);
                    WorkspaceExportProgressBar.Value = System.Math.Min(p.Done, p.Total);
                    WorkspaceExportStatusText.Text = $"{p.Phase} {p.Done}/{p.Total}" + (string.IsNullOrEmpty(p.Current) ? string.Empty : " · " + p.Current);
                });
                var report = await Task.Run(() => exporter.ExportAsync(plan, progress, cts.Token));

                _workspaceExportFolder = request.OutputPath;
                _workspaceExportReportPath = Path.Combine(request.OutputPath, WorkspaceExportReportWriter.MarkdownFileName);
                WorkspaceExportDialog.Hide();
                var written = report.Succeeded;
                var failed = report.Failed;
                WorkspaceExportInfoBar.Severity = report.Cancelled ? InfoBarSeverity.Informational
                    : failed > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
                WorkspaceExportInfoBar.Title = report.Cancelled ? "Export cancelled" : "Workspace exported";
                WorkspaceExportInfoBar.Message = $"Exported {written} files, {failed} failed"
                    + (report.SkippedCount > 0 ? $", {report.SkippedCount} skipped" : string.Empty) + ".";
                WorkspaceExportInfoBar.IsOpen = true;
                ShowInsightsTab("Links");
                _logger.LogInformation($"Workspace export: {written} written, {failed} failed, cancelled={report.Cancelled}");
            }
            catch (OperationCanceledException)
            {
                WorkspaceExportStatusText.Text = "Export cancelled.";
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Workspace export failed: {ex.Message}");
                WorkspaceExportStatusText.Text = "Export failed: " + ex.Message;
            }
            finally
            {
                _batchExportTheme = previousTheme;
                _isWorkspaceExporting = false;
                if (ReferenceEquals(_workspaceExportCts, cts)) _workspaceExportCts = null;
                cts.Dispose();
                WorkspaceExportCancelButton.IsEnabled = false;
                WorkspaceExportProgressBar.IsIndeterminate = false;
                UpdateWorkspaceExportUi();
            }
        }

        private static void WriteBytesAtomic(string path, byte[] bytes)
        {
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }

        private async void WorkspaceExportOpenReport_Click(object sender, RoutedEventArgs e)
        {
            var report = _workspaceExportReportPath;
            if (report == null || !File.Exists(report)) return;
            await OpenWorkspaceFileAsync(report, null);
        }

        private async void WorkspaceExportOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            var folder = _workspaceExportFolder;
            if (folder == null) return;
            try
            {
                var storageFolder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(folder);
                await Windows.System.Launcher.LaunchFolderAsync(storageFolder);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Could not open the export folder: {ex.Message}");
            }
        }

        #endregion
    }
}
