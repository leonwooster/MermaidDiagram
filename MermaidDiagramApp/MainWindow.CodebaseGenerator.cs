// MainWindow.CodebaseGenerator.cs
// Partial class for MainWindow containing Tools > Generate from Folder… (v1.6): an offline scan of a
// source folder (CodebaseMermaidGeneratorService: .gitignore + skip list, bounded depth / files /
// nodes, no network, no external tools) into an ER diagram (Prisma / SQL), a class diagram (C#,
// TS/JS, Python), a dependency graph or a folder architecture diagram. Auto picks one. The result
// opens in a new untitled, dirty tab, so nothing is overwritten. Choices are remembered
// (GeneratorSettingsService).

using System;
using System.IO;
using System.Linq;
using System.Threading;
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
        #region Generate from Folder

        private readonly GeneratorSettingsService _generatorSettings = ResolveAppService<GeneratorSettingsService>() ?? new GeneratorSettingsService();
        private CodebaseMermaidGeneratorService? _codebaseGenerator;
        private CancellationTokenSource? _generateCts;
        private CodebaseGenerationResult? _generateResult;
        private CodebaseGenerationOptions? _generateResultOptions;
        private bool _isGenerating;
        private bool _isPopulatingGenerator;

        private CodebaseMermaidGeneratorService CodebaseGenerator =>
            _codebaseGenerator ??= ResolveAppService<CodebaseMermaidGeneratorService>() ?? new CodebaseMermaidGeneratorService();

        private async void GenerateFromFolder_Click(object sender, RoutedEventArgs e)
        {
            if (IsContentDialogOpen()) return;

            try
            {
                var settings = _generatorSettings.Load();
                _isPopulatingGenerator = true;
                try
                {
                    GenerateFolderPathTextBox.Text = _workspaceRoot ?? settings.LastFolder ?? string.Empty;
                    var modeItem = GenerateModeComboBox.Items.OfType<ComboBoxItem>()
                        .FirstOrDefault(i => string.Equals(i.Tag as string, settings.Mode.ToString(), StringComparison.Ordinal));
                    GenerateModeComboBox.SelectedItem = modeItem ?? GenerateModeComboBox.Items.FirstOrDefault();
                    GenerateMaxDepthNumberBox.Value = settings.MaxDepth;
                    GenerateMaxNodesNumberBox.Value = settings.MaxNodes;
                    GenerateRespectGitIgnoreCheckBox.IsChecked = settings.RespectGitIgnore;
                }
                finally
                {
                    _isPopulatingGenerator = false;
                }

                _generateResult = null;
                _generateResultOptions = null;
                GenerateStatsText.Text = string.Empty;
                GenerateWarningsText.Visibility = Visibility.Collapsed;
                GenerateErrorText.Visibility = Visibility.Collapsed;
                SetGeneratorBusy(false);

                await PrepareDialog(GenerateFromFolderDialog).ShowAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Generate from Folder dialog failed: {ex.Message}", ex);
            }
        }

        private CodebaseDiagramMode SelectedGenerateMode =>
            (GenerateModeComboBox.SelectedItem as ComboBoxItem)?.Tag is string tag && Enum.TryParse<CodebaseDiagramMode>(tag, out var mode)
                ? mode
                : CodebaseDiagramMode.Auto;

        private static int NumberBoxValue(NumberBox box, int fallback) =>
            double.IsFinite(box.Value) ? (int)System.Math.Round(box.Value) : fallback;

        /// <summary>The settings currently shown in the dialog.</summary>
        private GeneratorSettings ReadGeneratorDialogSettings() => new(
            SelectedGenerateMode,
            NumberBoxValue(GenerateMaxDepthNumberBox, CodebaseGenerationOptions.DefaultMaxDepth),
            NumberBoxValue(GenerateMaxNodesNumberBox, CodebaseGenerationOptions.DefaultMaxNodes),
            GenerateRespectGitIgnoreCheckBox.IsChecked == true,
            GenerateFolderPathTextBox.Text?.Trim());

        private void GenerateOption_Changed(object sender, TextChangedEventArgs e) => OnGenerateOptionsChanged();

        private void GenerateMode_SelectionChanged(object sender, SelectionChangedEventArgs e) => OnGenerateOptionsChanged();

        private void GenerateNumber_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args) => OnGenerateOptionsChanged();

        private void GenerateRespectGitIgnore_Click(object sender, RoutedEventArgs e) => OnGenerateOptionsChanged();

        private void OnGenerateOptionsChanged()
        {
            if (_isPopulatingGenerator) return;
            GenerateErrorText.Visibility = Visibility.Collapsed;
        }

        private async void GenerateBrowse_Click(object sender, RoutedEventArgs e)
        {
            var folder = await PickBatchFolderAsync("GenerateFromFolder");
            if (folder != null) GenerateFolderPathTextBox.Text = folder;
        }

        private async void GenerateScan_Click(object sender, RoutedEventArgs e)
        {
            await RunGenerateScanAsync();
        }

        /// <summary>Scans with the dialog's options; returns the result (null when the folder is missing or the scan was cancelled).</summary>
        private async Task<CodebaseGenerationResult?> RunGenerateScanAsync()
        {
            if (_isGenerating) return null;

            var settings = ReadGeneratorDialogSettings();
            var folder = settings.LastFolder;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                ShowGenerateError("Choose an existing folder");
                return null;
            }

            var options = settings.ToOptions(folder);
            _generateCts?.Cancel();
            var cts = new CancellationTokenSource();
            _generateCts = cts;
            SetGeneratorBusy(true);
            GenerateErrorText.Visibility = Visibility.Collapsed;
            GenerateWarningsText.Visibility = Visibility.Collapsed;
            GenerateStatsText.Text = "Scanning…";

            try
            {
                var progress = new Progress<CodebaseScanProgress>(p =>
                {
                    if (_isGenerating) GenerateStatsText.Text = $"Scanning… {p.FilesScanned:N0} files";
                });
                var result = await CodebaseGenerator.GenerateAsync(options, progress, cts.Token);
                _generateResult = result;
                _generateResultOptions = options;
                _generatorSettings.Save(settings);
                ShowGenerateResult(result);
                return result;
            }
            catch (OperationCanceledException)
            {
                GenerateStatsText.Text = "Scan cancelled";
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Generate from Folder failed: {ex.Message}", ex);
                ShowGenerateError(ex.Message);
                return null;
            }
            finally
            {
                if (ReferenceEquals(_generateCts, cts)) _generateCts = null;
                cts.Dispose();
                SetGeneratorBusy(false);
            }
        }

        private void ShowGenerateResult(CodebaseGenerationResult result)
        {
            if (!result.Success)
            {
                GenerateStatsText.Text = string.Empty;
                ShowGenerateError(result.ErrorMessage ?? "Nothing could be generated from this folder.");
                return;
            }

            var mode = CodebaseMermaidGeneratorService.GetDisplayName(result.ResolvedMode);
            var prefix = SelectedGenerateMode == CodebaseDiagramMode.Auto ? $"Auto → {mode}" : mode;
            var stats = result.Stats;
            GenerateStatsText.Text = $"{prefix} · {stats.FilesScanned:N0} files · {stats.NodeCount:N0} nodes · {stats.EdgeCount:N0} relations";
            if (result.Warnings.Count > 0)
            {
                GenerateWarningsText.Text = "⚠ " + string.Join("\n⚠ ", result.Warnings);
                GenerateWarningsText.Visibility = Visibility.Visible;
            }
        }

        private void ShowGenerateError(string message)
        {
            GenerateErrorText.Text = message;
            GenerateErrorText.Visibility = Visibility.Visible;
        }

        private void SetGeneratorBusy(bool busy)
        {
            _isGenerating = busy;
            GenerateProgressRing.IsActive = busy;
            GenerateProgressRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            GenerateScanButton.IsEnabled = !busy;
            GenerateBrowseButton.IsEnabled = !busy;
        }

        /// <summary>
        /// Open in New Tab: scans first when nothing was scanned or the options changed (the dialog
        /// stays open meanwhile), then opens the result in a new untitled, dirty tab.
        /// </summary>
        private async void GenerateFromFolderDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                var settings = ReadGeneratorDialogSettings();
                var current = string.IsNullOrWhiteSpace(settings.LastFolder) ? null : settings.ToOptions(settings.LastFolder);
                var result = _generateResult;
                if (result == null || current == null || _generateResultOptions != current)
                {
                    result = await RunGenerateScanAsync();
                }

                if (result is not { Success: true })
                {
                    args.Cancel = true;
                    return;
                }

                var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(settings.LastFolder ?? string.Empty));
                _pendingGeneratedDiagram = (result.MermaidSource,
                    $"Generated {CodebaseMermaidGeneratorService.GetDisplayName(result.ResolvedMode)} from {folderName} ({result.Stats.NodeCount} nodes). Save it to keep it");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Generate from Folder failed: {ex.Message}", ex);
                ShowGenerateError(ex.Message);
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        }

        /// <summary>Set by Open in New Tab; opened once the dialog has closed.</summary>
        private (string Source, string Note)? _pendingGeneratedDiagram;

        private void GenerateFromFolderDialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
        {
            // Closing the dialog cancels a running scan
            _generateCts?.Cancel();

            if (_pendingGeneratedDiagram is { } pending)
            {
                _pendingGeneratedDiagram = null;
                DispatcherQueue.TryEnqueue(() => _ = OpenGeneratedDiagramAsync(pending.Source, pending.Note));
            }
        }

        /// <summary>A new untitled Mermaid tab holding <paramref name="source"/>, marked dirty (never saved automatically).</summary>
        private async Task OpenGeneratedDiagramAsync(string source, string note)
        {
            try
            {
                SyncEditorToActiveTab();
                var tab = _tabService.AddTab(string.Empty, source, ContentType.Mermaid);
                await SwitchToTabAsync(tab);
                _tabService.MarkDirty(tab.Id, true);
                UpdateTabDirtyIndicator(tab.Id);
                ShowStatusNote(note, TimeSpan.FromSeconds(6));
                _logger.LogInformation($"Generated diagram opened in a new tab ({source.Length} chars)");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Could not open the generated diagram: {ex.Message}", ex);
            }
        }

        #endregion
    }
}
