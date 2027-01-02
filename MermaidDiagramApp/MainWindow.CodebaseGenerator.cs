// MainWindow.CodebaseGenerator.cs
// Partial class for MainWindow containing Tools > Generate from Folder… (v1.6): an offline scan of a
// source folder (CodebaseMermaidGeneratorService: .gitignore + skip list, bounded depth / files /
// nodes, no network, no external tools) into an ER diagram (Prisma / SQL), a class diagram (C#,
// TS/JS, Python), a dependency graph or a folder architecture diagram. Auto picks one. The result
// opens in a new untitled, dirty tab, so nothing is overwritten. Choices are remembered
// (GeneratorSettingsService).
// v1.7: "Add a CI drift marker" (enabled for a saved Markdown file) inserts the diagram into that file
// instead, as a new fence (MermaidInsertionPlanner, one undo step) under a <!-- mermaid-drift: … -->
// marker (DriftMarkerParser.BuildMarker) so `--diff-pr` can check it in CI. OpenSourceInNewTabAsync is
// shared with the Studio and the AI Copilot.
// v2.0: Folder / Single file source, .sln/.csproj project graphs and OpenAPI modes, "Embed import
// metadata" (the %% mermaid-import: line that Tools > Refresh Imported Diagram reads, MainWindow.CodeImport.cs),
// "Include external packages" and the "Found: …" inputs line. GeneratorSettings.ToOptions is unchanged, so
// the v2.0 options are added explicitly (BuildGenerateDialogOptions).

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
                    var fileKind = string.Equals(settings.SourceKind, GeneratorSettingsService.SourceKindFile, StringComparison.Ordinal);
                    GenerateSourceFileRadio.IsChecked = fileKind;
                    GenerateSourceFolderRadio.IsChecked = !fileKind;
                    if (fileKind) GenerateFolderPathTextBox.Text = string.Empty;
                    ApplyGenerateSourceKindUi();
                    GenerateEmbedMetadataCheckBox.IsChecked = settings.EmbedMetadata;
                    GenerateIncludeExternalCheckBox.IsChecked = settings.IncludeExternal;
                    GenerateDetectedInputsText.Text = string.Empty;
                    var modeItem = GenerateModeComboBox.Items.OfType<ComboBoxItem>()
                        .FirstOrDefault(i => string.Equals(i.Tag as string, settings.Mode.ToString(), StringComparison.Ordinal));
                    GenerateModeComboBox.SelectedItem = modeItem ?? GenerateModeComboBox.Items.FirstOrDefault();
                    GenerateMaxDepthNumberBox.Value = settings.MaxDepth;
                    GenerateMaxNodesNumberBox.Value = settings.MaxNodes;
                    GenerateRespectGitIgnoreCheckBox.IsChecked = settings.RespectGitIgnore;

                    // The drift marker needs a saved Markdown file to insert into (its source path is relative to it)
                    var canAddMarker = CanInsertGeneratedDiagramWithMarker();
                    GenerateAddDriftMarkerCheckBox.IsEnabled = canAddMarker;
                    GenerateAddDriftMarkerCheckBox.IsChecked = false;
                    ToolTipService.SetToolTip(GenerateAddDriftMarkerCheckBox, canAddMarker
                        ? "Inserts the diagram into the active Markdown file under a mermaid-drift marker, so --diff-pr can check it in CI"
                        : "Open a saved Markdown file to add a CI drift marker");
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
                ScheduleGenerateInputsDetection();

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
            IsGenerateFileSource ? SafeDirectoryName(GenerateFolderPathTextBox.Text?.Trim()) : GenerateFolderPathTextBox.Text?.Trim())
        {
            EmbedMetadata = GenerateEmbedMetadataCheckBox.IsChecked == true,
            IncludeExternal = GenerateIncludeExternalCheckBox.IsChecked == true,
            SourceKind = IsGenerateFileSource ? GeneratorSettingsService.SourceKindFile : GeneratorSettingsService.SourceKindFolder
        };

        private void GenerateOption_Changed(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            OnGenerateOptionsChanged();
        }

        private void GenerateMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            OnGenerateOptionsChanged();
        }

        private void GenerateNumber_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (!_isWindowInitialized) return;
            OnGenerateOptionsChanged();
        }

        private void GenerateRespectGitIgnore_Click(object sender, RoutedEventArgs e) => OnGenerateOptionsChanged();

        private void OnGenerateOptionsChanged()
        {
            if (_isPopulatingGenerator) return;
            GenerateErrorText.Visibility = Visibility.Collapsed;
            ScheduleGenerateInputsDetection();
        }

        private async void GenerateBrowse_Click(object sender, RoutedEventArgs e)
        {
            if (IsGenerateFileSource)
            {
                var file = await PickGenerateSourceFileAsync();
                if (file != null) GenerateFolderPathTextBox.Text = file;
                return;
            }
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
            var sourcePath = GenerateFolderPathTextBox.Text?.Trim();
            if (IsGenerateFileSource ? string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath) : string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                ShowGenerateError(IsGenerateFileSource ? "Choose an existing file" : "Choose an existing folder");
                return null;
            }

            var options = BuildGenerateDialogOptions(settings)!;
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
                var current = BuildGenerateDialogOptions(settings);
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
                if (GenerateAddDriftMarkerCheckBox.IsChecked == true && GenerateAddDriftMarkerCheckBox.IsEnabled && current != null)
                {
                    var marker = BuildGeneratedDriftMarker(current, result.ResolvedMode);
                    if (marker == null)
                    {
                        ShowGenerateError("The drift marker needs the folder and the Markdown file on the same drive");
                        args.Cancel = true;
                        return;
                    }
                    // v2.0: an embedded %% mermaid-import: source becomes relative to the Markdown file it goes into
                    var markdownFolder = Path.GetDirectoryName(_currentFilePath);
                    var insertSource = string.IsNullOrEmpty(markdownFolder) ? result.MermaidSource : ImportMetadataService.RelativizeText(result.MermaidSource, markdownFolder);
                    _pendingGeneratedInsert = (insertSource, marker,
                        $"Inserted {CodebaseMermaidGeneratorService.GetDisplayName(result.ResolvedMode)} from {folderName} with a CI drift marker. Press Ctrl+Z to undo");
                    return;
                }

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

            if (_pendingGeneratedInsert is { } insert)
            {
                _pendingGeneratedInsert = null;
                DispatcherQueue.TryEnqueue(() => _ = InsertGeneratedDiagramWithMarkerAsync(insert.Source, insert.Marker, insert.Note));
            }
        }

        /// <summary>Set by Open in New Tab with "Add a CI drift marker"; inserted once the dialog has closed.</summary>
        private (string Source, string Marker, string Note)? _pendingGeneratedInsert;

        /// <summary>A drift marker needs the active tab to be a saved Markdown file.</summary>
        private bool CanInsertGeneratedDiagramWithMarker() =>
            _tabService.ActiveTab != null
            && !string.IsNullOrEmpty(_currentFilePath)
            && IsMarkdownContent(_currentContentType)
            && !IsDiagramBuilderFile(_currentFilePath);

        /// <summary>
        /// <c>&lt;!-- mermaid-drift: source=../src mode=class --&gt;</c>: the scanned folder relative to the
        /// active Markdown file (the parser resolves it from there), the resolved mode and non-default limits.
        /// Null when no relative path exists (another drive).
        /// </summary>
        private string? BuildGeneratedDriftMarker(CodebaseGenerationOptions options, CodebaseDiagramMode resolvedMode)
        {
            var markdownFolder = Path.GetDirectoryName(_currentFilePath);
            if (string.IsNullOrEmpty(markdownFolder)) return null;
            var relative = Path.GetRelativePath(markdownFolder, Path.GetFullPath(options.RootPath));
            if (Path.IsPathRooted(relative)) return null;

            var mode = resolvedMode == CodebaseDiagramMode.Auto ? options.Mode : resolvedMode;
            return DriftMarkerParser.BuildMarker(
                relative.Replace('\\', '/'),
                mode,
                markdown: true,
                maxDepth: options.MaxDepth != CodebaseGenerationOptions.DefaultMaxDepth ? options.MaxDepth : null,
                maxNodes: options.MaxNodes != CodebaseGenerationOptions.DefaultMaxNodes ? options.MaxNodes : null,
                includeExternal: options.IncludeExternalDependencies ? true : null);
        }

        /// <summary>
        /// Inserts the generated diagram into the active Markdown file as a new fence after the caret
        /// line, with the drift marker on the line above the fence (one undo step). When it can't go
        /// there (the caret is inside a diagram), the diagram opens in a new tab instead.
        /// </summary>
        private async Task InsertGeneratedDiagramWithMarkerAsync(string source, string marker, string note)
        {
            try
            {
                var text = string.Join("\n", CodeEditor.Lines);
                var caretLine = (CodeEditor.CursorPosition?.LineNumber ?? System.Math.Max(0, CodeEditor.CurrentLineIndex)) + 1;
                var caretColumn = (CodeEditor.CursorPosition?.CharacterPosition ?? 0) + 1;
                var plan = MermaidInsertionPlanner.PlanInsert(text, true, caretLine, caretColumn, source, true);
                if (!plan.Success || plan.Edit == null)
                {
                    await OpenSourceInNewTabAsync(source, ContentType.Mermaid,
                        $"{plan.Error ?? "The diagram couldn't be inserted here"}. Opened in a new tab without the drift marker");
                    return;
                }

                // The marker goes on the line right above the inserted ```mermaid fence
                var newLines = plan.Edit.NewLines.ToList();
                var fenceIndex = newLines.FindIndex(l => l.TrimStart().StartsWith("```", StringComparison.Ordinal)
                                                         || l.TrimStart().StartsWith("~~~", StringComparison.Ordinal));
                newLines.Insert(fenceIndex < 0 ? 0 : fenceIndex, marker);
                var edit = plan.Edit with { NewLines = newLines };

                if (!TryApplySourceEdit(edit, out var error))
                {
                    ShowToast(error ?? "The document changed. Try again.");
                    return;
                }

                RevealSourceLine(plan.CaretLineAfter + 1);
                ShowStatusNote(note, TimeSpan.FromSeconds(6));
                _logger.LogInformation($"Generated diagram inserted with a drift marker ({source.Length} chars)");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Could not insert the generated diagram: {ex.Message}", ex);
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

        /// <summary>
        /// A new untitled tab holding <paramref name="source"/> as <paramref name="contentType"/>, marked
        /// dirty (never saved automatically), with an optional status note. Used by the Studio
        /// ("Open in New Tab"), the AI Copilot ("Insert in New Tab") and the generator fallbacks.
        /// </summary>
        private async Task OpenSourceInNewTabAsync(string source, ContentType contentType, string? note = null)
        {
            try
            {
                SyncEditorToActiveTab();
                var tab = _tabService.AddTab(string.Empty, source ?? string.Empty, contentType);
                await SwitchToTabAsync(tab);
                _tabService.MarkDirty(tab.Id, true);
                UpdateTabDirtyIndicator(tab.Id);
                if (!string.IsNullOrEmpty(note)) ShowStatusNote(note, TimeSpan.FromSeconds(6));
                _logger.LogInformation($"Source opened in a new {contentType} tab ({source?.Length ?? 0} chars)");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Could not open the source in a new tab: {ex.Message}", ex);
            }
        }

        #endregion
    }
}
