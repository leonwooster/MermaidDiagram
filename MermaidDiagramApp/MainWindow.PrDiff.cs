// MainWindow.PrDiff.cs
// Partial class for MainWindow containing File > Export PR Diff Summary… (v1.7): the GUI of `--diff-pr`.
// Mode A compares the diagrams of two Git refs (or a ref and the working tree), Mode B checks generated
// diagrams for drift. Refs are listed with `git for-each-ref` (ArgumentList only, through
// ProcessGitCommandRunner) and validated with GitRefValidator before they reach git; PrDiagramDiffService
// resolves them to hashes. Export writes pr-diagram-diff.md + .json (and optional SVGs rendered by an
// on-demand OffscreenWebView2Renderer) into the chosen folder and keeps the dialog open with the result.
// Also the single-file PR report used by the Diagram History bar's PR Summary button.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Export PR Diff Summary

        private const string PrDiffWorkingTreeItem = "Working tree";
        private const int PrDiffMaxRefs = 200;

        private readonly PrDiffSettingsService _prDiffSettings = ResolveAppService<PrDiffSettingsService>() ?? new PrDiffSettingsService();
        private CancellationTokenSource? _prDiffCts;
        private bool _isPrDiffRunning;
        private string? _prDiffRepositoryDirectory;
        private string? _prDiffExportedFolder;

        /// <summary>File > Export PR Diff Summary… (U1 declares the menu item).</summary>
        private void ExportPrDiffMenuItem_Click(object sender, RoutedEventArgs e) => _ = ShowPrDiffExportDialogAsync();

        private async Task ShowPrDiffExportDialogAsync()
        {
            if (IsContentDialogOpen() || _isClosed) return;

            try
            {
                SyncEditorToActiveTab();
                var hasFile = !string.IsNullOrEmpty(_currentFilePath) && WorkspaceIndexService.IsSupportedFile(_currentFilePath);
                var directory = hasFile ? Path.GetDirectoryName(_currentFilePath) : _workspaceRoot;
                if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                {
                    await ShowMessageAsync("Export PR Diff Summary", "Open a saved Markdown or Mermaid file, or a folder, inside a Git repository first.");
                    return;
                }
                _prDiffRepositoryDirectory = directory;
                _prDiffExportedFolder = null;

                PrDiffCompareRefsRadio.IsChecked = true;
                PrDiffScopeComboBox.SelectedIndex = hasFile ? 0 : 1;
                if (PrDiffScopeComboBox.Items.Count > 0 && PrDiffScopeComboBox.Items[0] is ComboBoxItem fileItem) fileItem.IsEnabled = hasFile;
                if (PrDiffScopeComboBox.Items.Count > 1 && PrDiffScopeComboBox.Items[1] is ComboBoxItem folderItem) folderItem.IsEnabled = _workspaceRoot != null || hasFile;
                PrDiffIncludeSvgCheckBox.IsChecked = _prDiffSettings.LoadIncludeSvg();
                var lastFolder = _prDiffSettings.LoadLastOutputFolder();
                PrDiffOutputFolderTextBox.Text = string.IsNullOrWhiteSpace(lastFolder)
                    ? Path.Combine(_workspaceRoot ?? directory, "pr-diagram-diff")
                    : lastFolder;
                PrDiffResultInfoBar.IsOpen = false;
                PrDiffProgressText.Text = string.Empty;
                PrDiffExportDialog.IsSecondaryButtonEnabled = false;
                SetPrDiffBusy(false);
                UpdatePrDiffModeUi();

                // Refs fill in while the dialog opens
                PrDiffBaseComboBox.Text = _prDiffSettings.LoadLastBaseRef();
                PrDiffHeadComboBox.Items.Clear();
                PrDiffHeadComboBox.Items.Add(PrDiffWorkingTreeItem);
                PrDiffHeadComboBox.SelectedIndex = 0;
                _ = PopulatePrDiffRefsAsync(directory);

                await PrepareDialog(PrDiffExportDialog).ShowAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Export PR Diff dialog failed: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Lists branches, remote branches and tags (<c>git for-each-ref</c>, at most 200, each one
        /// validated) into the Base and Head boxes. Base defaults to the last base ref, else main /
        /// master / origin/HEAD when present.
        /// </summary>
        private async Task PopulatePrDiffRefsAsync(string directory)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var git = new ProcessGitCommandRunner();
                var result = await git.RunAsync(directory, cts.Token,
                    "for-each-ref", "--format=%(refname:short)", "--count=" + PrDiffMaxRefs.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "refs/heads", "refs/remotes", "refs/tags");
                if (result is not { ExitCode: 0 } output)
                {
                    PrDiffProgressText.Text = "Not a Git repository, or Git isn't installed";
                    return;
                }

                var refs = output.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(GitRefValidator.IsSafeRefName)
                    .Distinct(StringComparer.Ordinal)
                    .Take(PrDiffMaxRefs)
                    .ToList();

                var typedBase = PrDiffBaseComboBox.Text;
                PrDiffBaseComboBox.Items.Clear();
                foreach (var name in refs) PrDiffBaseComboBox.Items.Add(name);
                var preferred = new[] { typedBase, "main", "master", "origin/HEAD", "origin/main", "origin/master" }
                    .FirstOrDefault(r => !string.IsNullOrWhiteSpace(r) && refs.Contains(r!, StringComparer.Ordinal));
                if (preferred != null) PrDiffBaseComboBox.SelectedItem = preferred;
                else PrDiffBaseComboBox.Text = string.IsNullOrWhiteSpace(typedBase) ? "main" : typedBase;

                var head = PrDiffHeadComboBox.SelectedItem as string;
                PrDiffHeadComboBox.Items.Clear();
                PrDiffHeadComboBox.Items.Add(PrDiffWorkingTreeItem);
                foreach (var name in refs) PrDiffHeadComboBox.Items.Add(name);
                PrDiffHeadComboBox.SelectedItem = head != null && PrDiffHeadComboBox.Items.Contains(head) ? head : PrDiffWorkingTreeItem;
            }
            catch (OperationCanceledException)
            {
                PrDiffProgressText.Text = "Listing Git refs timed out";
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Git refs not listed: {ex.Message}");
            }
        }

        private void PrDiffMode_Checked(object sender, RoutedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            UpdatePrDiffModeUi();
        }

        private bool IsPrDiffDriftMode => PrDiffDriftRadio.IsChecked == true;

        private void UpdatePrDiffModeUi()
        {
            var refs = !IsPrDiffDriftMode;
            PrDiffBaseComboBox.IsEnabled = refs && !_isPrDiffRunning;
            PrDiffHeadComboBox.IsEnabled = refs && !_isPrDiffRunning;
            PrDiffIncludeSvgCheckBox.IsEnabled = refs && !_isPrDiffRunning;
        }

        private async void PrDiffBrowse_Click(object sender, RoutedEventArgs e)
        {
            var folder = await PickBatchFolderAsync("PrDiffExport");
            if (folder != null) PrDiffOutputFolderTextBox.Text = folder;
        }

        private void SetPrDiffBusy(bool busy)
        {
            _isPrDiffRunning = busy;
            PrDiffProgressRing.IsActive = busy;
            PrDiffProgressRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            PrDiffCopyMarkdownButton.IsEnabled = !busy;
            PrDiffBrowseButton.IsEnabled = !busy;
            PrDiffExportDialog.IsPrimaryButtonEnabled = !busy;
            PrDiffCompareRefsRadio.IsEnabled = !busy;
            PrDiffDriftRadio.IsEnabled = !busy;
            PrDiffScopeComboBox.IsEnabled = !busy;
            UpdatePrDiffModeUi();
        }

        private void ShowPrDiffResult(InfoBarSeverity severity, string title, string message)
        {
            PrDiffResultInfoBar.Severity = severity;
            PrDiffResultInfoBar.Title = title;
            PrDiffResultInfoBar.Message = message;
            PrDiffResultInfoBar.IsOpen = true;
        }

        /// <summary>The request from the dialog, or null with the reason shown in the result bar.</summary>
        private PrDiffRequest? BuildPrDiffRequestFromDialog()
        {
            var scopeIsFile = (PrDiffScopeComboBox.SelectedItem as ComboBoxItem)?.Tag as string == "File";
            var path = scopeIsFile ? _currentFilePath : (_workspaceRoot ?? _prDiffRepositoryDirectory);
            if (string.IsNullOrEmpty(path))
            {
                ShowPrDiffResult(InfoBarSeverity.Warning, "Nothing to compare", "Open a saved file or a folder first.");
                return null;
            }

            if (IsPrDiffDriftMode)
            {
                return new PrDiffRequest(PrDiffMode.DriftCheck, path, null, null, null, CodebaseDiagramMode.Auto, null);
            }

            // Editable boxes: the typed text wins, else the picked item
            var baseRef = (string.IsNullOrWhiteSpace(PrDiffBaseComboBox.Text) ? PrDiffBaseComboBox.SelectedItem as string : PrDiffBaseComboBox.Text) ?? string.Empty;
            baseRef = baseRef.Trim();
            if (baseRef.Length == 0) baseRef = "main";
            var headText = ((string.IsNullOrWhiteSpace(PrDiffHeadComboBox.Text) ? PrDiffHeadComboBox.SelectedItem as string : PrDiffHeadComboBox.Text) ?? string.Empty).Trim();
            string? headRef = headText.Length == 0 || headText == PrDiffWorkingTreeItem ? null : headText;

            if (!GitRefValidator.IsSafeRefName(baseRef) || (headRef != null && !GitRefValidator.IsSafeRefName(headRef)))
            {
                ShowPrDiffResult(InfoBarSeverity.Error, "Invalid ref", "Use a branch, tag or commit name such as main, origin/main, v1.6.0 or HEAD~1.");
                return null;
            }

            return new PrDiffRequest(PrDiffMode.RefDiff, path, baseRef, headRef, null, CodebaseDiagramMode.Auto, null);
        }

        /// <summary>Runs the comparison (no files written); null when the dialog's input is invalid or it was cancelled.</summary>
        private async Task<PrDiffReport?> RunPrDiffFromDialogAsync()
        {
            if (_isPrDiffRunning) return null;
            var request = BuildPrDiffRequestFromDialog();
            if (request == null) return null;

            _prDiffCts?.Cancel();
            var cts = new CancellationTokenSource();
            _prDiffCts = cts;
            SetPrDiffBusy(true);
            PrDiffResultInfoBar.IsOpen = false;
            PrDiffProgressText.Text = "Comparing…";
            try
            {
                var service = new PrDiagramDiffService(new ProcessGitCommandRunner(), CodebaseGenerator);
                var progress = new Progress<string>(line =>
                {
                    if (_isPrDiffRunning && !string.IsNullOrWhiteSpace(line)) PrDiffProgressText.Text = line;
                });
                var report = await service.RunAsync(request, progress, cts.Token);
                if (cts.IsCancellationRequested) return null;
                if (request.Mode == PrDiffMode.RefDiff) _prDiffSettings.SaveLastBaseRef(request.BaseRef);
                _logger.LogInformation($"PR diff ({request.Mode}): {report.Totals.DiagramsChanged} diagram(s) changed, {report.Totals.DriftCount} drifted, {report.Totals.ErrorCount} error(s)");
                return report;
            }
            finally
            {
                if (ReferenceEquals(_prDiffCts, cts)) _prDiffCts = null;
                cts.Dispose();
                SetPrDiffBusy(false);
                PrDiffProgressText.Text = string.Empty;
            }
        }

        private static string DescribePrDiffTotals(PrDiffReport report)
        {
            var t = report.Totals;
            if (report.Mode == PrDiffMode.DriftCheck)
            {
                var checks = report.DriftChecks.Count;
                return t.DriftCount == 0
                    ? $"No drift in {checks} generated {(checks == 1 ? "diagram" : "diagrams")}"
                    : $"{t.DriftCount} of {checks} generated {(checks == 1 ? "diagram" : "diagrams")} drifted";
            }
            return t.DiagramsChanged == 0
                ? "No diagram changes"
                : $"{t.DiagramsChanged} {(t.DiagramsChanged == 1 ? "diagram" : "diagrams")} changed in {t.FilesChanged} {(t.FilesChanged == 1 ? "file" : "files")} (+{t.AddedNodes} −{t.RemovedNodes} ~{t.ModifiedNodes} nodes)";
        }

        private static string DescribePrDiffProblems(PrDiffReport report)
        {
            var problems = report.Errors.Concat(report.Warnings).Take(3).Select(p => LogSanitizer.Sanitize(p, 200)).ToList();
            return problems.Count == 0 ? string.Empty : " " + string.Join(" ", problems);
        }

        private async void PrDiffCopyMarkdown_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var report = await RunPrDiffFromDialogAsync();
                if (report == null) return;
                var markdown = PrDiffReportBuilder.BuildMarkdown(report);
                var copied = await _clipboardService.CopyTextToClipboardAsync(markdown);
                ShowPrDiffResult(report.Errors.Count > 0 ? InfoBarSeverity.Warning : copied ? InfoBarSeverity.Success : InfoBarSeverity.Error,
                    copied ? "PR Markdown copied" : "Copy failed",
                    DescribePrDiffTotals(report) + DescribePrDiffProblems(report));
            }
            catch (Exception ex)
            {
                _logger.LogError($"PR diff copy failed: {ex.Message}", ex);
                ShowPrDiffResult(InfoBarSeverity.Error, "PR diff failed", LogSanitizer.Sanitize(ex.Message, 300));
            }
        }

        /// <summary>Export: writes the report files and keeps the dialog open with the result.</summary>
        private async void PrDiffExportDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            args.Cancel = true;
            var deferral = args.GetDeferral();
            try
            {
                var folder = (PrDiffOutputFolderTextBox.Text ?? string.Empty).Trim();
                if (folder.Length == 0 || folder.Length > PrDiffSettingsService.MaxFolderLength || !Path.IsPathFullyQualified(folder))
                {
                    ShowPrDiffResult(InfoBarSeverity.Warning, "Choose an output folder", "Enter a full folder path or use Browse….");
                    return;
                }

                var report = await RunPrDiffFromDialogAsync();
                if (report == null) return;

                var includeSvg = PrDiffIncludeSvgCheckBox.IsChecked == true && report.Mode == PrDiffMode.RefDiff;
                _prDiffSettings.SaveIncludeSvg(PrDiffIncludeSvgCheckBox.IsChecked == true);
                _prDiffSettings.SaveLastOutputFolder(folder);

                SetPrDiffBusy(true);
                try
                {
                    Directory.CreateDirectory(folder);
                    IReadOnlyDictionary<string, string>? svgPaths = null;
                    if (includeSvg)
                    {
                        PrDiffProgressText.Text = "Rendering SVG images…";
                        svgPaths = await RenderPrDiffSvgsAsync(report, folder, CancellationToken.None);
                    }

                    var options = new PrDiffReportOptions { SvgPaths = svgPaths };
                    var markdownPath = Path.Combine(folder, PrDiffReportBuilder.MarkdownFileName);
                    await File.WriteAllTextAsync(markdownPath, PrDiffReportBuilder.BuildMarkdown(report, options), new UTF8Encoding(false));
                    await File.WriteAllTextAsync(Path.Combine(folder, PrDiffReportBuilder.JsonFileName), PrDiffReportBuilder.BuildJson(report, options), new UTF8Encoding(false));

                    _prDiffExportedFolder = folder;
                    PrDiffExportDialog.IsSecondaryButtonEnabled = true;
                    var svgNote = includeSvg ? (svgPaths == null ? " SVG images could not be rendered." : $" {svgPaths.Count} SVG image(s).") : string.Empty;
                    ShowPrDiffResult(report.Errors.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                        "Exported " + PrDiffReportBuilder.MarkdownFileName,
                        DescribePrDiffTotals(report) + "." + svgNote + DescribePrDiffProblems(report));
                    _logger.LogInformation($"PR diff exported to {folder}");
                }
                finally
                {
                    SetPrDiffBusy(false);
                    PrDiffProgressText.Text = string.Empty;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"PR diff export failed: {ex.Message}", ex);
                ShowPrDiffResult(InfoBarSeverity.Error, "Export failed", LogSanitizer.Sanitize(ex.Message, 300));
            }
            finally
            {
                deferral.Complete();
            }
        }

        /// <summary>Open Folder: the last export's folder (the dialog stays open).</summary>
        private async void PrDiffExportDialog_SecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            args.Cancel = true;
            var folder = _prDiffExportedFolder;
            if (folder == null) return;
            var deferral = args.GetDeferral();
            try
            {
                var storageFolder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(folder);
                await Windows.System.Launcher.LaunchFolderAsync(storageFolder);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Could not open folder '{folder}': {ex.Message}");
            }
            finally
            {
                deferral.Complete();
            }
        }

        private void PrDiffExportDialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
        {
            // Closing the dialog cancels a running comparison
            _prDiffCts?.Cancel();
        }

        /// <summary>
        /// Renders each changed diagram's highlighted before / after source with an on-demand
        /// OffscreenWebView2Renderer (disposed afterwards) into <c>{folder}/diagrams/</c>. Returns the
        /// <see cref="PrDiffReportOptions.SvgPaths"/> map; null when WebView2 isn't available or nothing rendered.
        /// </summary>
        private async Task<IReadOnlyDictionary<string, string>?> RenderPrDiffSvgsAsync(PrDiffReport report, string folder, CancellationToken ct)
        {
            var jobs = PlanPrDiffSvgJobs(report);
            if (jobs.Count == 0) return null;

            var paths = new Dictionary<string, string>(StringComparer.Ordinal);
            OffscreenWebView2Renderer? renderer = null;
            try
            {
                var mermaidScriptPath = BatchExportHost.ResolveMermaidScriptPath(_mermaidLocation?.ScriptPath);
                renderer = await OffscreenWebView2Renderer.CreateAsync(WinRT.Interop.WindowNative.GetWindowHandle(this), mermaidScriptPath, _logger);
                var root = Path.GetFullPath(folder);
                foreach (var job in jobs)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var svg = await renderer.RenderMermaidSvgAsync(job.Code, ct);
                        if (string.IsNullOrWhiteSpace(svg)) continue;
                        var target = Path.GetFullPath(Path.Combine(root, job.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                        if (!CrossFileLinkResolverService.IsInsideRoot(target, root, StringComparison.OrdinalIgnoreCase)) continue;
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        await File.WriteAllTextAsync(target, svg, new UTF8Encoding(false), ct);
                        paths[job.Key] = job.RelativePath;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning($"PR diff SVG {job.RelativePath} not rendered: {ex.Message}");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"WebView2 renderer unavailable for PR diff SVGs: {ex.Message}");
                return null;
            }
            finally
            {
                renderer?.Dispose();
            }

            return paths.Count == 0 ? null : paths;
        }

        /// <summary>The before / after SVGs of every changed diagram (highlighted sources, report-relative paths).</summary>
        private static List<(string Key, string RelativePath, string Code)> PlanPrDiffSvgJobs(PrDiffReport report)
        {
            var jobs = new List<(string Key, string RelativePath, string Code)>();
            foreach (var file in report.Files)
            {
                foreach (var diagram in file.Diagrams.Take(PrDiffReportBuilder.MaxDetailedDiagrams))
                {
                    if (!string.IsNullOrWhiteSpace(diagram.BeforeCode))
                    {
                        jobs.Add((PrDiffReportBuilder.SvgKey(file.Path, diagram.Index, PrDiffSide.Before),
                            PrDiffReportBuilder.SvgFileName(file.Path, diagram.Index, PrDiffSide.Before),
                            PrDiffHighlightBuilder.Build(diagram.BeforeCode, diagram.Diff, PrDiffSide.Before)));
                    }
                    if (!string.IsNullOrWhiteSpace(diagram.AfterCode))
                    {
                        jobs.Add((PrDiffReportBuilder.SvgKey(file.Path, diagram.Index, PrDiffSide.After),
                            PrDiffReportBuilder.SvgFileName(file.Path, diagram.Index, PrDiffSide.After),
                            PrDiffHighlightBuilder.Build(diagram.AfterCode, diagram.Diff, PrDiffSide.After)));
                    }
                }
            }
            return jobs;
        }

        #endregion

        #region Single-file PR report (Diagram History > PR Summary)

        /// <summary>
        /// A one-file PR report from texts that are already loaded (no git run): the Diagram History's
        /// selected Before / After. <paramref name="headRef"/> null means the working tree.
        /// </summary>
        private static PrDiffReport BuildSingleFilePrReport(string repositoryRoot, string relativePath,
            string? baseRef, string? baseHash, string? headRef, string? headHash, string? before, string? after)
        {
            var status = before == null ? PrFileStatus.Added : after == null ? PrFileStatus.Deleted : PrFileStatus.Modified;
            var change = PrDiagramDiffService.CompareFile(relativePath, null, status, before, after);
            var files = change == null ? Array.Empty<PrFileChange>() : new[] { change };
            var summaries = files.SelectMany(f => f.Diagrams).Select(d => d.Diff.Summary).ToList();
            var totals = new PrDiffTotals(files.Length, summaries.Count,
                summaries.Sum(s => s.AddedNodes), summaries.Sum(s => s.RemovedNodes), summaries.Sum(s => s.ModifiedNodes),
                summaries.Sum(s => s.AddedEdges), summaries.Sum(s => s.RemovedEdges), summaries.Sum(s => s.ModifiedEdges),
                0, 0);
            return new PrDiffReport(PrDiffMode.RefDiff, repositoryRoot, baseRef, baseHash, headRef, headHash,
                files, Array.Empty<DriftCheckResult>(), totals, Array.Empty<string>(), false, DateTimeOffset.UtcNow)
            {
                FilesWithoutDiagramChanges = change == null && !string.Equals(before, after, StringComparison.Ordinal) ? 1 : 0
            };
        }

        #endregion
    }
}
