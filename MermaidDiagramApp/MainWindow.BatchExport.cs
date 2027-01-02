// MainWindow.BatchExport.cs
// Partial class for MainWindow containing File > Batch Export Workspace…: exports every Markdown /
// Mermaid file of a folder (default: the open workspace) as HTML, SVG, PNG, PDF or an offline HTML
// slide deck, optionally just the Mermaid diagrams, in a chosen diagram theme preset (default: the
// active one), with live progress and a summary. Discovery, planning and HTML output live
// in BatchExportService; the browser-backed parts reuse the app's export pipeline: diagrams render
// in the preview's renderer (renderMermaidForExport with the preset's export variant), PNGs are rasterized by
// DiagramExportService, and PDFs print through a hidden WebView2 with File > Export > PDF's page
// setup (OffscreenWebView2Renderer). The headless --export mode is in App.CliExport.cs.

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Batch Export Workspace

        private static readonly TimeSpan BatchSvgRenderTimeout = TimeSpan.FromSeconds(30);

        /// <summary>Formats in the order of the dialog's radio buttons.</summary>
        private static readonly BatchExportFormat[] BatchExportFormats =
        {
            BatchExportFormat.Html, BatchExportFormat.Svg, BatchExportFormat.Png, BatchExportFormat.Pdf, BatchExportFormat.Deck,
            BatchExportFormat.Pptx, BatchExportFormat.Pack
        };

        private CancellationTokenSource? _batchExportCts;
        private OffscreenWebView2Renderer? _batchPdfRenderer;
        private bool _isBatchExporting;
        private bool _isBatchOutputAuto = true;
        private bool _isSettingBatchOutput;
        private string? _batchOutputFolder;
        private int _batchSvgRequestId;

        /// <summary>The diagram theme of the running batch export (export variant of the chosen preset).</summary>
        private MermaidThemeConfig _batchExportTheme = MermaidThemeConfigBuilder.ForExport(ThemePresetService.DefaultPreset);

        private async void BatchExport_Click(object sender, RoutedEventArgs e)
        {
            if (IsContentDialogOpen()) return;

            try
            {
                var source = _workspaceRoot
                    ?? (string.IsNullOrEmpty(_tabService.ActiveTab?.FilePath) ? null : Path.GetDirectoryName(_tabService.ActiveTab!.FilePath))
                    ?? string.Empty;

                BatchExportSourceBox.Text = source;
                _isBatchOutputAuto = true;
                SetBatchOutputText(string.IsNullOrEmpty(source) ? string.Empty : BatchExportService.GetDefaultOutputRoot(source));
                if (BatchExportFormatRadio.SelectedIndex < 0) BatchExportFormatRadio.SelectedIndex = 0;
                PopulateBatchExportThemes();
                ResetBatchExportStatus();
                UpdateBatchExportUi();

                await PrepareDialog(BatchExportDialog).ShowAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Batch export dialog failed: {ex.Message}", ex);
            }
        }

        private void CleanupBatchExport()
        {
            _batchExportCts?.Cancel();
            _batchPdfRenderer?.Dispose();
            _batchPdfRenderer = null;
        }

        private BatchExportFormat SelectedBatchExportFormat =>
            BatchExportFormatRadio.SelectedIndex >= 0 && BatchExportFormatRadio.SelectedIndex < BatchExportFormats.Length
                ? BatchExportFormats[BatchExportFormatRadio.SelectedIndex]
                : BatchExportFormat.Html;

        /// <summary>"Diagram theme": every preset, the active one selected.</summary>
        private void PopulateBatchExportThemes()
        {
            var presets = ThemePresets.GetAll().ToList();
            BatchExportThemeComboBox.ItemsSource = presets;
            BatchExportThemeComboBox.SelectedItem = presets.FirstOrDefault(p => p.Id == _activeThemePreset.Id) ?? presets.FirstOrDefault();
        }

        private ThemePreset SelectedBatchExportTheme =>
            BatchExportThemeComboBox.SelectedItem as ThemePreset ?? _activeThemePreset;

        private void SetBatchOutputText(string text)
        {
            _isSettingBatchOutput = true;
            BatchExportOutputBox.Text = text;
            _isSettingBatchOutput = false;
        }

        private void BatchExportSourceBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            // The output folder follows the source ("<folder>\export") until the user picks one
            if (_isBatchOutputAuto)
            {
                var source = BatchExportSourceBox.Text.Trim();
                SetBatchOutputText(string.IsNullOrEmpty(source) ? string.Empty : SafeDefaultOutputRoot(source));
            }
            UpdateBatchExportUi();
        }

        private void BatchExportOutputBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (!_isSettingBatchOutput) _isBatchOutputAuto = false;
            UpdateBatchExportUi();
        }

        private void BatchExportFormatRadio_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            UpdateBatchExportUi();
        }

        private async void BatchExportBrowseSource_Click(object sender, RoutedEventArgs e)
        {
            var folder = await PickBatchFolderAsync("BatchExportSource");
            if (folder != null) BatchExportSourceBox.Text = folder;
        }

        private async void BatchExportBrowseOutput_Click(object sender, RoutedEventArgs e)
        {
            var folder = await PickBatchFolderAsync("BatchExportOutput");
            if (folder == null) return;
            _isBatchOutputAuto = false;
            SetBatchOutputText(folder);
            UpdateBatchExportUi();
        }

        private async Task<string?> PickBatchFolderAsync(string settingsIdentifier)
        {
            try
            {
                var picker = new FolderPicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SettingsIdentifier = settingsIdentifier
                };
                WinRT_InterOp.InitializeWithWindow(picker, this);
                picker.FileTypeFilter.Add("*");
                var folder = await picker.PickSingleFolderAsync();
                return folder?.Path;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Folder picker failed: {ex.Message}");
                return null;
            }
        }

        private static string SafeDefaultOutputRoot(string source)
        {
            try
            {
                return BatchExportService.GetDefaultOutputRoot(source);
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private void UpdateBatchExportUi()
        {
            var format = SelectedBatchExportFormat;
            BatchExportFormatHint.Text = format switch
            {
                BatchExportFormat.Html => "One self-contained page per file; Mermaid is embedded, so it opens offline.",
                BatchExportFormat.Svg => "One vector image per Mermaid diagram (Markdown files can hold several).",
                BatchExportFormat.Png => $"One image per Mermaid diagram, at {DocumentExportService.ClampPngScale(_lastPngScale):0.#}x scale.",
                BatchExportFormat.Deck => "One offline HTML slide deck per Markdown file",
                BatchExportFormat.Pptx => "One 16:9 PowerPoint deck per file, one slide per diagram.",
                BatchExportFormat.Pack => "One portable .pack.zip per file: the Markdown with diagrams as images, plus an assets folder.",
                _ => "One PDF per file, with the page setup of File > Export > PDF."
            };

            var inputsEnabled = !_isBatchExporting;
            BatchExportSourceBox.IsEnabled = inputsEnabled;
            BatchExportOutputBox.IsEnabled = inputsEnabled;
            BatchExportBrowseSourceButton.IsEnabled = inputsEnabled;
            BatchExportBrowseOutputButton.IsEnabled = inputsEnabled;
            BatchExportFormatRadio.IsEnabled = inputsEnabled;
            BatchExportThemeComboBox.IsEnabled = inputsEnabled;
            // Diagram formats and PowerPoint are diagram-based already; a pack is always the whole document
            BatchExportDiagramsOnlyCheckBox.IsEnabled = inputsEnabled && !BatchExportService.IsDiagramFormat(format)
                && format is not (BatchExportFormat.Pptx or BatchExportFormat.Pack);

            BatchExportDialog.IsPrimaryButtonEnabled = !_isBatchExporting
                && !string.IsNullOrWhiteSpace(BatchExportSourceBox.Text);
            BatchExportDialog.CloseButtonText = _isBatchExporting ? "Cancel" : "Close";
        }

        private void ResetBatchExportStatus()
        {
            BatchExportProgressPanel.Visibility = Visibility.Collapsed;
            BatchExportSummaryInfoBar.IsOpen = false;
            BatchExportProgressBar.Value = 0;
            BatchExportProgressBar.IsIndeterminate = true;
            BatchExportProgressText.Text = string.Empty;
        }

        /// <summary>Export: validates, then runs in the dialog (which stays open for progress and the summary).</summary>
        private void BatchExportDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            args.Cancel = true;
            if (_isBatchExporting) return;

            var source = BatchExportSourceBox.Text.Trim();
            var output = BatchExportOutputBox.Text.Trim();
            var format = SelectedBatchExportFormat;

            string? problem = null;
            if (!Directory.Exists(source) && !(File.Exists(source) && BatchExportService.IsExportablePath(source)))
            {
                problem = "Choose an existing folder (or a Markdown / Mermaid file) to export.";
            }
            else if ((BatchExportService.IsDiagramFormat(format) || format is BatchExportFormat.Pptx or BatchExportFormat.Pack)
                && (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null))
            {
                problem = "The preview is still loading; SVG and PNG export use its diagram renderer. Try again in a moment.";
            }

            if (problem != null)
            {
                ShowBatchExportSummary(InfoBarSeverity.Warning, "Can't export yet", problem, folder: null);
                return;
            }

            var request = new BatchExportRequest(
                source,
                format,
                string.IsNullOrEmpty(output) ? null : output,
                DiagramsOnly: BatchExportDiagramsOnlyCheckBox.IsChecked == true && !BatchExportService.IsDiagramFormat(format)
                    && format is not (BatchExportFormat.Pptx or BatchExportFormat.Pack),
                ThemePresetId: SelectedBatchExportTheme.Id);
            _ = RunBatchExportAsync(request, MermaidThemeConfigBuilder.ForExport(SelectedBatchExportTheme));
        }

        private void BatchExportDialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
        {
            // Closing (Cancel / Esc) while running stops after the current file
            if (_isBatchExporting) _batchExportCts?.Cancel();
        }

        private async Task RunBatchExportAsync(BatchExportRequest request, MermaidThemeConfig theme)
        {
            _batchExportTheme = theme;
            _isBatchExporting = true;
            var cts = new CancellationTokenSource();
            _batchExportCts = cts;
            BatchExportSummaryInfoBar.IsOpen = false;
            BatchExportProgressPanel.Visibility = Visibility.Visible;
            BatchExportProgressBar.IsIndeterminate = true;
            BatchExportProgressText.Text = "Finding files…";
            UpdateBatchExportUi();

            string outputRoot = request.OutputPath ?? string.Empty;
            try
            {
                outputRoot = BatchExportService.ResolveOutputRoot(request, out _);

                var mermaidScriptPath = BatchExportHost.ResolveMermaidScriptPath(_mermaidLocation?.ScriptPath);
                var mermaidScript = request.Format is BatchExportFormat.Html or BatchExportFormat.Pdf or BatchExportFormat.Deck
                    ? await Task.Run(() => BatchExportHost.LoadMermaidScript(mermaidScriptPath), cts.Token)
                    : null;

                if (request.Format == BatchExportFormat.Pdf && _batchPdfRenderer == null)
                {
                    BatchExportProgressText.Text = "Starting the PDF renderer…";
                    _batchPdfRenderer = await OffscreenWebView2Renderer.CreateAsync(
                        WinRT.Interop.WindowNative.GetWindowHandle(this), mermaidScriptPath, _logger);
                }

                var exporter = BatchExportHost.CreateExporter(sourceFolder => CreateBatchExportRenderers(mermaidScript, sourceFolder, theme));
                var service = new BatchExportService(exporter);
                var progress = new Progress<BatchExportProgress>(ReportBatchExportProgress);

                _logger.LogInformation($"Batch export: {request.InputPath} -> {outputRoot} ({request.Format}{(request.DiagramsOnly ? ", diagrams only" : string.Empty)})");
                var summary = await service.ExportAsync(request, progress, cts.Token);
                _logger.LogInformation($"Batch export finished: {summary.SucceededCount} exported, {summary.FailedCount} failed, {summary.SkippedCount} skipped");

                ShowBatchExportResult(summary, outputRoot);
            }
            catch (OperationCanceledException)
            {
                ShowBatchExportSummary(InfoBarSeverity.Informational, "Export cancelled", "Files exported before cancelling were kept.", outputRoot);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Batch export failed: {ex.Message}", ex);
                ShowBatchExportSummary(InfoBarSeverity.Error, "Export failed", ex.Message, folder: null);
            }
            finally
            {
                _isBatchExporting = false;
                if (ReferenceEquals(_batchExportCts, cts)) _batchExportCts = null;
                cts.Dispose();
                _batchPdfRenderer?.Dispose();
                _batchPdfRenderer = null;
                BatchExportProgressPanel.Visibility = Visibility.Collapsed;
                UpdateBatchExportUi();
            }
        }

        /// <summary>
        /// Browser hooks for one task. They are called from the thread pool; the preview renderer
        /// is reached through the UI thread, the PDF renderer marshals itself.
        /// </summary>
        private BatchExportRenderers CreateBatchExportRenderers(string? mermaidScript, string? sourceFolder, MermaidThemeConfig theme)
        {
            var pdfRenderer = _batchPdfRenderer;
            var pngScale = DocumentExportService.ClampPngScale(_lastPngScale);
            return new BatchExportRenderers
            {
                MermaidScript = mermaidScript,
                Theme = theme,
                RenderMermaidSvgAsync = (code, ct) => DispatcherQueueTasks.RunAsync(DispatcherQueue, () => RenderBatchSvgWithPreviewAsync(code, ct)),
                RasterizeSvgToPngAsync = (svg, ct) =>
                    _diagramExportService.RasterizeSvgToPngAsync(svg, pngScale, theme.Background),
                PrintHtmlToPdfAsync = pdfRenderer == null
                    ? null
                    : (html, outputPath, ct) => pdfRenderer.PrintHtmlToPdfAsync(html, outputPath, sourceFolder, ct)
            };
        }

        /// <summary>
        /// Renders one diagram with the preview's export renderer (queued with preview renders, so
        /// it never disturbs the visible preview) with the preset's export variant, on its background
        /// (the built-in default: light theme on white, exactly as v1.4).
        /// </summary>
        private async Task<string> RenderBatchSvgWithPreviewAsync(string code, CancellationToken ct)
        {
            var theme = _batchExportTheme;
            if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null)
            {
                throw new InvalidOperationException("The preview renderer isn't available.");
            }

            var core = PreviewBrowser.CoreWebView2;
            var id = ++_batchSvgRequestId;
            await core.ExecuteScriptAsync(
                "(function () {" +
                " window.__batchSvg = window.__batchSvg || {};" +
                $" var id = {id};" +
                " window.__batchSvg[id] = null;" +
                $" window.renderMermaidForExport({JsonSerializer.Serialize(code)}, '{(theme.IsDark ? "dark" : "light")}'{ExportConfigArgument(theme)}).then(" +
                "  function () { window.__batchSvg[id] = { svg: window._exportSvg || '' }; }," +
                "  function (e) { window.__batchSvg[id] = { error: String((e && e.message) || e) }; });" +
                " return 'started';" +
                "})()");

            var deadline = DateTime.UtcNow + BatchSvgRenderTimeout;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var json = JsonSerializer.Deserialize<string>(
                    await core.ExecuteScriptAsync($"JSON.stringify((window.__batchSvg || {{}})[{id}] || null)"));
                if (!string.IsNullOrEmpty(json) && json != "null")
                {
                    await core.ExecuteScriptAsync($"window.__batchSvg && delete window.__batchSvg[{id}]");
                    using var result = JsonDocument.Parse(json);
                    if (result.RootElement.TryGetProperty("error", out var error))
                    {
                        throw new InvalidOperationException($"Mermaid error: {error.GetString()}");
                    }
                    var svg = result.RootElement.TryGetProperty("svg", out var svgElement) ? svgElement.GetString() : null;
                    return string.IsNullOrEmpty(svg) ? string.Empty : _exportService.AddBackgroundToSvg(svg, theme.Background);
                }

                if (DateTime.UtcNow > deadline) throw new TimeoutException("The diagram took too long to render.");
                await Task.Delay(50, ct);
            }
        }

        /// <summary>The optional third renderMermaidForExport argument: nothing for the built-in default (v1.4 output).</summary>
        private static string ExportConfigArgument(MermaidThemeConfig theme) =>
            theme.IsDefaultTheme ? string.Empty : ", " + theme.ToJson();

        private void ReportBatchExportProgress(BatchExportProgress progress)
        {
            if (progress.Total <= 0)
            {
                BatchExportProgressBar.IsIndeterminate = true;
                BatchExportProgressText.Text = "Finding files…";
                return;
            }

            BatchExportProgressBar.IsIndeterminate = false;
            BatchExportProgressBar.Maximum = progress.Total;
            BatchExportProgressBar.Value = progress.Completed;
            var current = string.IsNullOrEmpty(progress.CurrentFile) ? string.Empty : $" — {Path.GetFileName(progress.CurrentFile)}";
            BatchExportProgressText.Text = $"{progress.Completed} of {progress.Total}{current}";
        }

        private void ShowBatchExportResult(BatchExportSummary summary, string outputRoot)
        {
            var severity = summary.FailedCount > 0
                ? (summary.SucceededCount > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Error)
                : summary.SucceededCount > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Informational;

            var title = summary.TotalFiles == 0
                ? "Nothing to export"
                : $"{summary.SucceededCount} exported, {summary.FailedCount} failed" +
                  (summary.SkippedCount > 0 ? $", {summary.SkippedCount} skipped" : string.Empty);

            var failures = summary.Items.Where(i => !i.Success).Take(4)
                .Select(i => $"{Path.GetFileName(i.SourcePath)}: {i.ErrorMessage}")
                .ToList();
            var more = summary.FailedCount > failures.Count ? $"\n…and {summary.FailedCount - failures.Count} more (see the log)" : string.Empty;
            var message = summary.TotalFiles == 0
                ? "No Markdown or Mermaid files were found."
                : failures.Count > 0 ? string.Join("\n", failures) + more : outputRoot;

            ShowBatchExportSummary(severity, title, message, summary.SucceededCount > 0 ? outputRoot : null);
            if (summary.SucceededCount > 0)
            {
                ShowStatusNote($"Batch export: {summary.SucceededCount} file(s) exported", folderToOpen: outputRoot);
            }
        }

        private void ShowBatchExportSummary(InfoBarSeverity severity, string title, string message, string? folder)
        {
            _batchOutputFolder = !string.IsNullOrEmpty(folder) && Directory.Exists(folder) ? folder : null;
            BatchExportSummaryInfoBar.Severity = severity;
            BatchExportSummaryInfoBar.Title = title;
            BatchExportSummaryInfoBar.Message = message;
            BatchExportOpenFolderButton.Visibility = _batchOutputFolder != null ? Visibility.Visible : Visibility.Collapsed;
            BatchExportSummaryInfoBar.IsOpen = true;
        }

        private async void BatchExportOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            var folder = _batchOutputFolder;
            if (folder == null) return;
            try
            {
                var storageFolder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(folder);
                await Windows.System.Launcher.LaunchFolderAsync(storageFolder);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Could not open folder '{folder}': {ex.Message}");
            }
        }

        #endregion
    }
}
