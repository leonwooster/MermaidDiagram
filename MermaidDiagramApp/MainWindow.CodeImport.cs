// MainWindow.CodeImport.cs
// Partial class for MainWindow: the v2.0 Codebase & Schema importer UI (spec §4.6–4.7).
// - Tools ▸ Refresh Imported Diagram / the Tools.RefreshImportedDiagram palette action: regenerates the
//   diagram at the caret from its "%% mermaid-import:" metadata line (CodebaseRefreshService) and applies
//   the result as ONE TryApplySourceEdit (one undo step), with the toast "Refreshed · +3 −1 lines" or
//   "Already up to date". A refresh whose canonical text is unchanged but whose header / inputs hash moved
//   (Unchanged=true with an edit) is applied silently.
// - ImportRefreshInfoBar: when the active diagram has metadata and a re-hash of its inputs (off the UI
//   thread, at most once per 10 s per tab, capped by the metadata's MaxFiles) differs from "inputs=", the
//   bar offers Refresh. It never applies anything by itself. Checks run on tab activation and when the
//   window is activated (changes made in other apps while it was in the background).
// - Generate from Folder dialog helpers: Folder / Single file source, embed-metadata and external-package
//   options, the "Found: …" inputs line (CodebaseMermaidGeneratorService.DetectInputsAsync).
// Sources never leave the PC; nothing here logs file contents.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Import refresh: state

        /// <summary>The cheap re-hash runs at most once per this interval for a tab.</summary>
        private static readonly TimeSpan ImportStaleCheckInterval = TimeSpan.FromSeconds(10);

        private CodebaseRefreshService? _codebaseRefreshService;
        private CancellationTokenSource? _importRefreshCts;
        private CancellationTokenSource? _importStaleCts;
        private CancellationTokenSource? _generateDetectCts;
        private readonly ConcurrentDictionary<Guid, DateTime> _importStaleCheckedUtc = new();
        private bool _isRefreshingImport;
        private bool _isCodeImportInitialized;

        /// <summary>The stale diagram the info bar is about (tab + 0-based diagram index).</summary>
        private (Guid TabId, int DiagramIndex)? _importStaleTarget;

        private CodebaseRefreshService CodebaseRefresh =>
            _codebaseRefreshService ??= ResolveAppService<CodebaseRefreshService>() ?? new CodebaseRefreshService(CodebaseGenerator);

        #endregion

        #region Import refresh: startup / shutdown, triggers

        /// <summary>Called from InitializeAiCopilot (after the window has loaded). Never throws.</summary>
        private void InitializeCodeImport()
        {
            if (_isCodeImportInitialized) return;
            try
            {
                _tabService.ActiveTabChanged += CodeImport_ActiveTabChanged;
                Activated += CodeImport_WindowActivated;
                _isCodeImportInitialized = true;
                ScheduleImportStaleCheck(force: true);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Import refresh checks not started: {ex.Message}");
            }
        }

        private void CleanupCodeImport()
        {
            try
            {
                _importRefreshCts?.Cancel();
                _importStaleCts?.Cancel();
                _generateDetectCts?.Cancel();
                if (!_isCodeImportInitialized) return;
                _tabService.ActiveTabChanged -= CodeImport_ActiveTabChanged;
                Activated -= CodeImport_WindowActivated;
                _isCodeImportInitialized = false;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Import refresh cleanup: {ex.Message}");
            }
        }

        private void CodeImport_ActiveTabChanged(object? sender, TabChangedEventArgs e)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                HideImportRefreshInfoBar();
                ScheduleImportStaleCheck(force: false);
            });
        }

        private void CodeImport_WindowActivated(object sender, WindowActivatedEventArgs args)
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated) return;
            DispatcherQueue.TryEnqueue(() => ScheduleImportStaleCheck(force: false));
        }

        #endregion

        #region Import refresh: the diagram at the caret

        /// <summary>The diagram at the caret (else the nearest one above it) and the editor lines it was found in.</summary>
        private (DiagramBlock Block, List<string> Lines, bool IsMarkdown)? FindImportTarget(int? diagramIndex = null)
        {
            var lines = CodeEditor.Lines.ToList();
            var isMarkdown = IsMarkdownContent(_currentContentType);
            var blocks = MermaidElementLocator.EnumerateBlocks(string.Join("\n", lines), isMarkdown);
            var block = FindAiTargetBlock(blocks, diagramIndex);
            return block == null ? null : (block, lines, isMarkdown);
        }

        /// <summary>True when the diagram at the caret carries a %% mermaid-import: line (palette availability).</summary>
        internal bool ActiveDiagramHasImportMetadata()
        {
            try
            {
                if (_tabService.ActiveTab == null || FindImportTarget() is not { } target) return false;
                return ImportMetadataService.TryFindMetadataLine(GetBlockSource(target.Lines, target.Block), out _, out _);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Import metadata check failed: {ex.Message}");
                return false;
            }
        }

        #endregion

        #region Import refresh: apply

        private void RefreshImportedDiagram_Click(object sender, RoutedEventArgs e) => _ = RefreshImportedDiagramAsync();

        private void ImportRefreshInfoBarButton_Click(object sender, RoutedEventArgs e)
        {
            var target = _importStaleTarget;
            HideImportRefreshInfoBar();
            if (target is { } t && t.TabId == _tabService.ActiveTab?.Id)
            {
                _ = RefreshImportedDiagramCoreAsync(t.DiagramIndex);
            }
            else
            {
                _ = RefreshImportedDiagramAsync();
            }
        }

        private void ImportRefreshInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
        {
            // Dismissed: stay quiet for this tab until the next throttled check finds it stale again
            if (_importStaleTarget is { } t) _importStaleCheckedUtc[t.TabId] = DateTime.UtcNow;
            _importStaleTarget = null;
        }

        /// <summary>Tools ▸ Refresh Imported Diagram and the Tools.RefreshImportedDiagram palette action.</summary>
        internal Task RefreshImportedDiagramAsync() => RefreshImportedDiagramCoreAsync(null);

        /// <summary>
        /// Regenerates diagram <paramref name="diagramIndex"/> (null = the one at the caret) and applies it as
        /// one TryApplySourceEdit. Refused when the tab or the text changed while it ran.
        /// </summary>
        private async Task RefreshImportedDiagramCoreAsync(int? diagramIndex)
        {
            if (_isRefreshingImport || _isClosed) return;
            var tab = _tabService.ActiveTab;
            if (tab == null) return;

            try
            {
                if (FindImportTarget(diagramIndex) is not { } target)
                {
                    ShowToast("Put the cursor inside a Mermaid diagram first.");
                    return;
                }

                var linesBefore = target.Lines;
                var text = string.Join("\n", linesBefore);
                var documentPath = string.IsNullOrEmpty(_currentFilePath) ? null : _currentFilePath;

                _isRefreshingImport = true;
                _importRefreshCts?.Cancel();
                var cts = new CancellationTokenSource();
                _importRefreshCts = cts;
                ShowStatusNote("Refreshing the imported diagram…", TimeSpan.FromSeconds(3));

                CodebaseRefreshResult result;
                try
                {
                    var service = CodebaseRefresh;
                    var index = target.Block.Index;
                    var isMarkdown = target.IsMarkdown;
                    result = await Task.Run(() => service.RefreshAsync(text, index, isMarkdown, documentPath, cts.Token), cts.Token);
                }
                finally
                {
                    if (ReferenceEquals(_importRefreshCts, cts)) _importRefreshCts = null;
                    cts.Dispose();
                }

                if (_isClosed) return;
                if (_tabService.ActiveTab?.Id != tab.Id)
                {
                    ShowToast("Switch back to the diagram's tab and refresh again.");
                    return;
                }

                if (!result.Success)
                {
                    ShowToast(LogSanitizer.Sanitize(result.Error ?? result.Summary, 300));
                    return;
                }

                if (result.Edit is { } edit)
                {
                    // One undoable change; a stale guard mismatch means the text moved meanwhile
                    if (!TryApplySourceEdit(edit, out var error))
                    {
                        ShowToast(error ?? "The document changed. Refresh again.");
                        return;
                    }
                    RecordSourceEditInJournal(edit, linesBefore);
                }

                _importStaleCheckedUtc[tab.Id] = DateTime.UtcNow;
                HideImportRefreshInfoBar();
                var note = result.Unchanged ? CodebaseRefreshService.UpToDateSummary : result.Summary;
                if (result.Warnings.Count > 0) note += $" ({result.Warnings.Count} warning{(result.Warnings.Count == 1 ? string.Empty : "s")})";
                ShowToast(note);
                _logger.LogInformation($"Imported diagram refreshed: {(result.Unchanged ? "unchanged" : $"+{result.AddedLines} -{result.RemovedLines}")}");
            }
            catch (OperationCanceledException)
            {
                // A newer refresh or the window closing cancelled this one
            }
            catch (Exception ex)
            {
                _logger.LogError($"Refresh Imported Diagram failed: {ex.Message}", ex);
                ShowToast("The imported diagram couldn't be refreshed.");
            }
            finally
            {
                _isRefreshingImport = false;
            }
        }

        #endregion

        #region Import refresh: stale check (info bar)

        private void HideImportRefreshInfoBar()
        {
            _importStaleTarget = null;
            if (ImportRefreshInfoBar.IsOpen) ImportRefreshInfoBar.IsOpen = false;
        }

        /// <summary>
        /// Re-hashes the inputs of the diagram at the caret when it has metadata (throttled per tab unless
        /// <paramref name="force"/>), off the UI thread, and opens the info bar when they changed.
        /// </summary>
        private void ScheduleImportStaleCheck(bool force)
        {
            try
            {
                if (_isClosed || _isRefreshingImport) return;
                var tab = _tabService.ActiveTab;
                if (tab == null) return;

                var now = DateTime.UtcNow;
                if (!force && _importStaleCheckedUtc.TryGetValue(tab.Id, out var last) && now - last < ImportStaleCheckInterval) return;
                if (FindImportTarget() is not { } target) return;

                var blockText = GetBlockSource(target.Lines, target.Block);
                if (!ImportMetadataService.TryFindMetadataLine(blockText, out _, out _)) return;
                _importStaleCheckedUtc[tab.Id] = now;

                var documentFolder = string.IsNullOrEmpty(_currentFilePath) ? null : Path.GetDirectoryName(_currentFilePath);
                var diagramIndex = target.Block.Index;
                var generator = CodebaseGenerator;

                _importStaleCts?.Cancel();
                var cts = new CancellationTokenSource();
                _importStaleCts = cts;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var stale = await IsImportStaleAsync(generator, blockText, documentFolder, cts.Token).ConfigureAwait(false);
                        if (!stale || cts.IsCancellationRequested) return;
                        DispatcherQueue.TryEnqueue(() => ShowImportRefreshInfoBar(tab.Id, diagramIndex));
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug($"Import stale check failed: {ex.GetType().Name}");
                    }
                }, cts.Token);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Import stale check not scheduled: {ex.Message}");
            }
        }

        /// <summary>
        /// True when the metadata's inputs hash differs from a fresh scan of the same source (same options,
        /// so the MaxFiles cap applies). Unreadable metadata or a missing source is "not stale" (Refresh
        /// reports those errors when the user asks).
        /// </summary>
        private static async Task<bool> IsImportStaleAsync(CodebaseMermaidGeneratorService generator, string blockText, string? documentFolder, CancellationToken ct)
        {
            if (!ImportMetadataService.TryParse(blockText, out var meta, out _)) return false;
            if (!ImportMetadataService.TryResolve(meta, documentFolder, out var options, out _)) return false;
            var generated = await generator.GenerateAsync(options with { EmbedImportMetadata = false }, null, ct).ConfigureAwait(false);
            if (!generated.Success || string.IsNullOrEmpty(generated.InputsHash)) return false;
            return !string.Equals(generated.InputsHash, meta.InputsHash, StringComparison.OrdinalIgnoreCase);
        }

        private void ShowImportRefreshInfoBar(Guid tabId, int diagramIndex)
        {
            if (_isClosed || _tabService.ActiveTab?.Id != tabId) return;
            // The external-change notice shares the row and wins
            if (ExternalChangeInfoBar.IsOpen) return;
            _importStaleTarget = (tabId, diagramIndex);
            ImportRefreshInfoBar.Message = $"The source files of diagram {diagramIndex + 1} changed since it was generated.";
            ImportRefreshInfoBar.IsOpen = true;
        }

        #endregion

        #region Generate from Folder: v2.0 dialog options

        private bool IsGenerateFileSource => GenerateSourceFileRadio.IsChecked == true;

        private static string? SafeDirectoryName(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                return Path.GetDirectoryName(path);
            }
            catch (Exception ex) when (ex is ArgumentException or PathTooLongException)
            {
                return null;
            }
        }

        /// <summary>
        /// The dialog's options: GeneratorSettings.ToOptions (unchanged) plus the v2.0 values, passed
        /// explicitly. Null when no folder / file is entered.
        /// </summary>
        private CodebaseGenerationOptions? BuildGenerateDialogOptions(GeneratorSettings settings)
        {
            var path = GenerateFolderPathTextBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(settings.LastFolder)) return null;
            return settings.ToOptions(settings.LastFolder) with
            {
                EmbedImportMetadata = settings.EmbedMetadata,
                IncludeExternalDependencies = settings.IncludeExternal,
                SourceFile = IsGenerateFileSource ? path : null
            };
        }

        private void GenerateSourceKind_Checked(object sender, RoutedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingGenerator) return;
            ApplyGenerateSourceKindUi();
            OnGenerateOptionsChanged();
        }

        private void ApplyGenerateSourceKindUi()
        {
            var file = IsGenerateFileSource;
            GenerateFolderPathTextBox.Header = file ? "File" : "Folder";
            GenerateFolderPathTextBox.PlaceholderText = file ? "Source file, solution, project or OpenAPI spec" : "Source folder to scan";
            AutomationProperties.SetName(GenerateFolderPathTextBox, file ? "File to import" : "Folder to scan");
            AutomationProperties.SetName(GenerateBrowseButton, file ? "Browse for the file to import" : "Browse for the folder to scan");
        }

        private void GenerateEmbedMetadata_Click(object sender, RoutedEventArgs e) => OnGenerateOptionsChanged();

        private void GenerateIncludeExternal_Click(object sender, RoutedEventArgs e) => OnGenerateOptionsChanged();

        /// <summary>Files the single-file import accepts (spec §4.7).</summary>
        private static readonly string[] GenerateSourceFileTypes =
        {
            ".cs", ".ts", ".tsx", ".js", ".py", ".sql", ".prisma", ".sln", ".slnx", ".csproj", ".json", ".yaml", ".yml"
        };

        private async Task<string?> PickGenerateSourceFileAsync()
        {
            try
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SettingsIdentifier = "GenerateFromFile" };
                WinRT_InterOp.InitializeWithWindow(picker, this);
                foreach (var type in GenerateSourceFileTypes) picker.FileTypeFilter.Add(type);
                var file = await picker.PickSingleFileAsync();
                return file?.Path;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"File picker failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>"Found: 12 C# files, 3 projects, 1 OpenAPI spec" for the entered folder / file (debounced, off the UI thread).</summary>
        private void ScheduleGenerateInputsDetection()
        {
            _generateDetectCts?.Cancel();
            var options = BuildGenerateDialogOptions(ReadGeneratorDialogSettings());
            var path = GenerateFolderPathTextBox.Text?.Trim();
            var exists = !string.IsNullOrWhiteSpace(path) && (IsGenerateFileSource ? File.Exists(path) : Directory.Exists(path));
            if (options == null || !exists)
            {
                GenerateDetectedInputsText.Text = string.Empty;
                return;
            }

            var cts = new CancellationTokenSource();
            _generateDetectCts = cts;
            var generator = CodebaseGenerator;
            _ = DetectGenerateInputsAsync(generator, options, cts);
        }

        private async Task DetectGenerateInputsAsync(CodebaseMermaidGeneratorService generator, CodebaseGenerationOptions options, CancellationTokenSource cts)
        {
            try
            {
                await Task.Delay(350, cts.Token);
                var detected = await generator.DetectInputsAsync(options, cts.Token);
                if (cts.IsCancellationRequested || _isClosed) return;
                GenerateDetectedInputsText.Text = detected.ToDisplayText();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Input detection failed: {ex.GetType().Name}");
            }
        }

        #endregion
    }
}
