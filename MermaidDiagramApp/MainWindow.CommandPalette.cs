// MainWindow.CommandPalette.cs
// Partial class for MainWindow containing the v1.9 Command Palette (spec §2, §4.4, C2): a third card
// (CommandPaletteCard) in the shared CommandOverlay, opened by Ctrl+Shift+P (TryHandleV190Key, also
// forwarded from the preview), View > Command Palette… or ">" typed first in Quick Open. Commands come
// from the pure CommandPaletteService: the curated built-in list (each id mapped to an existing click
// handler through a dictionary, no reflection), the dynamic draw.io / importer / exporter entries and
// the enabled plugin commands. Unavailable commands stay listed (dimmed) and the status says why.
// Running a command closes the overlay first, then invokes it (so dialogs can open). Also Ctrl+Shift+X
// (Plugin Manager, MainWindow.Plugins.cs) and Help > Plugin SDK Documentation.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Command Palette

        /// <summary>The https page of docs/PLUGIN_SDK.md (Help > Plugin SDK Documentation).</summary>
        internal const string PluginSdkDocsUrl = "https://github.com/leonwooster/MermaidDiagram/blob/main/docs/PLUGIN_SDK.md";

        private const string DrawioExportPaletteId = "File.ExportDrawio";
        private const string DrawioExportSvgPaletteId = "File.ExportDrawioSvg";
        private const string ImportPaletteIdPrefix = "File.Import.";
        private const string ExportPaletteIdPrefix = "File.Export.";

        private readonly ObservableCollection<CommandPaletteItem> _commandPaletteItems = new();
        private CommandPaletteService? _commandPalette;
        private Dictionary<string, Action>? _paletteActions;
        private readonly List<string> _dynamicPaletteIds = new();

        private bool IsCommandPaletteOpen => IsCommandOverlayOpen && CommandPaletteCard.Visibility == Visibility.Visible;

        /// <summary>
        /// Creates the palette service and registers the built-ins once (idempotent). Called lazily on first
        /// use and from <see cref="InitializeCommandPaletteAndDrawio"/>.
        /// </summary>
        private CommandPaletteService EnsureCommandPalette()
        {
            if (_commandPalette != null) return _commandPalette;

            var palette = new CommandPaletteService(_pluginSettings);
            _paletteActions = BuildPaletteActions();
            foreach (var command in CommandPaletteService.CreateBuiltIns(DistributionPolicy.Current.IsPackaged, PaletteAvailability))
            {
                // Only ids the window can run are listed (Help.CheckForUpdates is standalone-only, C8)
                if (_paletteActions.ContainsKey(command.Id))
                {
                    palette.Register(command with { UnavailableReason = PaletteUnavailableReason(command.Id) ?? command.UnavailableReason });
                }
            }
            _commandPalette = palette;
            CommandPaletteListView.ItemsSource = _commandPaletteItems;
            return palette;
        }

        /// <summary>Built-in palette id → existing click handler or method (spec §2.3).</summary>
        private Dictionary<string, Action> BuildPaletteActions()
        {
            var none = new RoutedEventArgs();
            var actions = new Dictionary<string, Action>(StringComparer.Ordinal)
            {
                ["Edit.Find"] = () => Find_Click(this, none),
                ["Edit.Replace"] = () => Replace_Click(this, none),
                ["Edit.CopyAsImage"] = () => CopyAsImage_Click(this, none),
                ["Tools.CheckMermaidSyntax"] = () => CheckSyntax_Click(this, none),
                ["Edit.InsertSnippet"] = () => _ = ShowSnippetPickerAsync(),
                ["Edit.SearchInWorkspace"] = ShowWorkspaceSearch,
                ["View.CyclePanelLayout"] = CyclePanelLayout,
                ["View.ToggleSidebar"] = ToggleOutline,
                ["View.FullScreenPreview"] = () => ToggleFullScreen_Click(this, none),
                ["View.RefreshPreview"] = () => RefreshPreview_Click(this, none),
                ["View.FocusMode"] = ToggleFocusMode,
                ["View.PresentationMode"] = () => TogglePresentationMode(false),
                ["View.PresentFromCurrentSlide"] = () => TogglePresentationMode(true),
                ["View.ToggleSplitCompare"] = ToggleSplitCompare,
                ["File.QuickOpen"] = ShowQuickOpen,
                ["File.ExportPdf"] = () => RunExport(ExportFormat.Pdf),
                ["File.ReopenClosedTab"] = () => _ = ReopenClosedTabAsync(),
                ["Tools.GitDiagramHistory"] = ToggleDiagramHistory,
                ["View.CanvasEdit"] = ToggleCanvasEdit,
                ["Tools.AiCopilot"] = ToggleAiCopilot,
                ["View.WorkspaceExplorer"] = ToggleWorkspaceExplorer,
                ["Tools.ModernDiagramStudio"] = () => _ = ShowModernDiagramStudioAsync(),
                ["View.StyleInspector"] = () => ToggleToolDrawer(ToolDrawerTab.Style),
                ["View.IconPacks"] = () => ToggleToolDrawer(ToolDrawerTab.Icons),
                ["File.PublishSync"] = () => ShowToolDrawer(ToolDrawerTab.Publish),
                ["Tools.LanCoEdit"] = ShowCoEditPopover,
                ["View.DrillBack"] = () => _ = DrillNavigateAsync(DrillAction.Back),
                ["View.DrillForward"] = () => _ = DrillNavigateAsync(DrillAction.Forward),
                ["View.DrillUp"] = () => _ = DrillNavigateAsync(DrillAction.Up),

                ["File.New.Class"] = () => NewClassDiagram_Click(this, none),
                ["File.New.Sequence"] = () => NewSequenceDiagram_Click(this, none),
                ["File.New.State"] = () => NewStateDiagram_Click(this, none),
                ["File.New.Activity"] = () => NewActivityDiagram_Click(this, none),
                ["File.New.Flowchart"] = () => NewFlowchart_Click(this, none),
                ["File.New.Gantt"] = () => NewGanttChart_Click(this, none),
                ["File.New.Pie"] = () => NewPieChart_Click(this, none),
                ["File.New.GitGraph"] = () => NewGitGraph_Click(this, none),
                ["File.Open"] = () => Open_Click(this, none),
                ["File.OpenFolder"] = () => OpenFolder_Click(this, none),
                ["File.Save"] = () => Save_Click(this, none),
                ["File.ExportSvg"] = () => RunExport(ExportFormat.Svg),
                ["File.ExportPng"] = () => RunExport(ExportFormat.Png),
                ["File.ExportWord"] = () => ExportToWord_Click(this, none),
                ["File.ExportSlideDeck"] = () => ExportSlideDeck_Click(this, none),
                ["File.ExportPptx"] = () => ExportPptx_Click(this, none),
                ["File.ExportPortablePack"] = () => ExportPortablePack_Click(this, none),
                ["File.BatchExport"] = () => BatchExport_Click(this, none),
                ["File.ExportCommentableSnapshot"] = () => ExportCommentableSnapshotMenuItem_Click(this, none),
                ["Tools.GenerateFromFolder"] = () => GenerateFromFolder_Click(this, none),
                ["Tools.WatchAutoExport"] = () => WatchAutoExport_Click(this, none),
                ["Tools.SmartLayout.compact"] = () => LayoutPresetMenuItem_Click(LayoutPreset_compact, none),
                ["Tools.SmartLayout.balanced"] = () => LayoutPresetMenuItem_Click(LayoutPreset_balanced, none),
                ["Tools.SmartLayout.spacious"] = () => LayoutPresetMenuItem_Click(LayoutPreset_spacious, none),
                ["Tools.SmartLayout.swimlane"] = () => LayoutPresetMenuItem_Click(LayoutPreset_swimlane, none),
                ["Tools.SmartLayout.elk_hierarchical"] = () => LayoutPresetMenuItem_Click(LayoutPreset_elk_hierarchical, none),
                ["Tools.SmartLayout.dagre_tb"] = () => LayoutPresetMenuItem_Click(LayoutPreset_dagre_tb, none),
                ["Tools.SmartLayout.dagre_lr"] = () => LayoutPresetMenuItem_Click(LayoutPreset_dagre_lr, none),
                ["Help.About"] = () => About_Click(this, none),
                ["Help.OpenLogFolder"] = () => OpenLogFolder_Click(this, none),
                ["Plugins.Manage"] = () => _ = OpenPluginManagerAsync(),
                ["Plugins.InstallFromFolder"] = () => _ = OpenPluginManagerAndInstallAsync(fromZip: false),
                ["Plugins.InstallFromZip"] = () => _ = OpenPluginManagerAndInstallAsync(fromZip: true),
                ["Plugins.ReloadAll"] = () => _ = ReloadAllPluginsAsync(),

                // v2.0 (spec §2.3)
                ["Ai.Generate"] = () => RunAiPaletteCommand("Ai.Generate"),
                ["Ai.FixError"] = () => RunAiPaletteCommand("Ai.FixError"),
                ["Ai.Explain"] = () => RunAiPaletteCommand("Ai.Explain"),
                ["Ai.Refactor"] = () => RunAiPaletteCommand("Ai.Refactor"),
                ["Ai.CleanLayout"] = () => RunAiPaletteCommand("Ai.CleanLayout"),
                ["Tools.RefreshImportedDiagram"] = () => _ = RefreshImportedDiagramAsync(),
                ["View.StartWalkthrough"] = () => StartWalkthrough(),
                ["Tools.GenerateWalkthroughSteps"] = () => _ = GenerateWalkthroughStepsAsync(),
                ["File.ExportWalkthroughHtml"] = () => _ = ExportWalkthroughAsync(png: false),
                ["File.ExportWalkthroughPng"] = () => _ = ExportWalkthroughAsync(png: true),
                ["Plugins.Marketplace"] = () => _ = OpenPluginManagerAsync(PluginManagerTab.Marketplace),

                // v2.1 (spec §7.4): MainWindow.V210Insights/Lint/Workspace.cs (H1) and V210History/Pptx/Wiki.cs
                ["Tools.LintDiagram"] = RunLintAndShowProblems,
                ["Tools.LintWorkspace"] = () => _ = LintWorkspaceAsync(),
                ["Tools.LintFixAll"] = PlanAllSafeLintFixes,
                ["Tools.CreateLintConfig"] = () => _ = CreateLintConfigAsync(),
                ["Tools.CheckWorkspaceLinks"] = CheckWorkspaceLinks,
                ["Tools.SaveLocalVersion"] = () => _ = SaveLocalVersionNowAsync(),
                ["View.InsightsDock"] = ToggleInsightsDock,
                ["View.DiffSideBySide"] = () => ToggleDiagramHistoryWithMode("side"),
                ["View.DiffOverlay"] = () => ToggleDiagramHistoryWithMode("overlay"),
                ["File.ExportPrReview"] = () => _ = ExportPrReviewAsync(),
                ["File.WorkspaceBatchExport"] = () => _ = ShowWorkspaceExportDialogAsync(),
                ["File.ExportWalkthroughPptx"] = () => _ = ExportWalkthroughPptxAsync(),
                ["File.ExportWiki"] = () => _ = ExportDiagramToWikiFileAsync(),
                ["File.ImportFromWiki"] = () => _ = ImportDiagramFromWikiFileAsync(),
                ["File.WikiPullCompare"] = () => _ = WikiPullAndCompareAsync(),
            };

            // Store edition (C8): the Store manages updates, so the entry only exists in the standalone edition
            if (DistributionPolicy.Current.AllowsInAppAppUpdates)
            {
                actions["Help.CheckForUpdates"] = () => CheckAppUpdates_Click(this, none);
            }
            return actions;
        }

        /// <summary>Availability of built-ins that depend on the current state (listed disabled with a reason otherwise).</summary>
        private Func<bool>? PaletteAvailability(string id) => id switch
        {
            "File.ReopenClosedTab" => () => ReopenClosedTabMenuItem.IsEnabled,
            "View.DrillBack" or "View.DrillForward" or "View.DrillUp" => () => _activeTrail?.IsActive == true,
            "Tools.SmartLayout.compact" or "Tools.SmartLayout.balanced" or "Tools.SmartLayout.spacious" or "Tools.SmartLayout.swimlane"
                or "Tools.SmartLayout.elk_hierarchical" or "Tools.SmartLayout.dagre_tb" or "Tools.SmartLayout.dagre_lr" => ActiveDocumentHasDiagram,
            "Ai.FixError" => () => HasActiveSyntaxError,
            "Tools.RefreshImportedDiagram" => ActiveDiagramHasImportMetadata,
            "View.StartWalkthrough" or "Tools.GenerateWalkthroughSteps" or "File.ExportWalkthroughHtml" or "File.ExportWalkthroughPng" => ActiveDocumentHasDiagram,
            "File.ExportWalkthroughPptx" or "File.ExportWiki" or "Tools.LintFixAll" => ActiveDocumentHasDiagram,
            "Tools.LintWorkspace" or "Tools.CheckWorkspaceLinks" or "File.WorkspaceBatchExport" => () => !string.IsNullOrEmpty(_workspaceRoot),
            _ => null
        };

        private static string? PaletteUnavailableReason(string id) => id switch
        {
            "File.ReopenClosedTab" => "No closed tabs to reopen.",
            "View.DrillBack" or "View.DrillForward" or "View.DrillUp" => "Drill into a sub-diagram first.",
            _ when id.StartsWith("Tools.SmartLayout.", StringComparison.Ordinal) => "Open a document with a diagram first.",
            "View.StartWalkthrough" or "Tools.GenerateWalkthroughSteps" or "File.ExportWalkthroughHtml" or "File.ExportWalkthroughPng" => "Open a document with a diagram first.",
            "File.ExportWalkthroughPptx" or "File.ExportWiki" or "Tools.LintFixAll" => "Open a document with a diagram first.",
            "Tools.LintWorkspace" or "Tools.CheckWorkspaceLinks" or "File.WorkspaceBatchExport" => "Open a folder first.",
            _ => null
        };

        /// <summary>
        /// Rebuilds the registry-driven palette entries: plugin commands ("&lt;Plugin&gt;: &lt;title&gt;"), one
        /// <c>File.Import.&lt;importer&gt;</c> per enabled importer, the draw.io exports and other plugin exporters.
        /// </summary>
        private void RefreshPalettePluginCommands()
        {
            if (_commandPalette == null || _paletteActions == null) return;
            var registry = PluginRegistryOrNull;

            foreach (var id in _dynamicPaletteIds)
            {
                _commandPalette.Unregister(id);
                _paletteActions.Remove(id);
            }
            _dynamicPaletteIds.Clear();

            if (registry == null)
            {
                _commandPalette.SetPluginCommands(null);
                return;
            }

            foreach (var importer in registry.Importers)
            {
                var captured = importer;
                AddDynamicPaletteCommand(new PaletteCommand(ImportPaletteIdPrefix + importer.Key,
                    $"Import {importer.Contribution.Label} ({string.Join(", ", importer.Contribution.Extensions)})…", "File"),
                    () => _ = ImportWithImporterAsync(captured));
            }

            if (IsDrawioPluginActive)
            {
                AddDynamicPaletteCommand(new PaletteCommand(DrawioExportPaletteId, "Export draw.io Diagram (.drawio)…", "File", null,
                    CanExportDrawio, DrawioUnsupportedTypeMessage), () => _ = ExportDrawioAsync(DrawioFormatDrawio));
                AddDynamicPaletteCommand(new PaletteCommand(DrawioExportSvgPaletteId, "Export Editable SVG for draw.io (.drawio.svg)…", "File", null,
                    CanExportDrawio, DrawioUnsupportedTypeMessage), () => _ = ExportDrawioAsync(DrawioFormatDrawioSvg));
            }

            foreach (var exporter in registry.Exporters.Where(x => !IsBundledDrawioExporter(x)))
            {
                var captured = exporter;
                AddDynamicPaletteCommand(new PaletteCommand(ExportPaletteIdPrefix + exporter.Key,
                    $"Export {exporter.Contribution.Label} ({exporter.Contribution.Extension})…", "File", null, ActiveDocumentHasDiagram,
                    "Open a document with a diagram first."), () => _ = ExportWithPluginAsync(captured));
            }

            _commandPalette.SetPluginCommands(CommandPaletteService.FromRegistry(registry.Commands,
                c => PluginRegistry.IsAvailable(c.Contribution.When, ActiveDocumentHasDiagram(), IsDrawioBridgeActive())));
        }

        private void AddDynamicPaletteCommand(PaletteCommand command, Action action)
        {
            if (_commandPalette == null || _paletteActions == null || _paletteActions.ContainsKey(command.Id)) return;
            _commandPalette.Register(command);
            _paletteActions[command.Id] = action;
            _dynamicPaletteIds.Add(command.Id);
        }

        private void CommandPaletteMenuItem_Click(object sender, RoutedEventArgs e) => ShowCommandPalette(string.Empty);

        /// <summary>Ctrl+Shift+P: opens the palette, or closes it when it is already open.</summary>
        private void ToggleCommandPalette()
        {
            if (IsCommandPaletteOpen)
            {
                CloseCommandOverlay();
                return;
            }
            ShowCommandPalette(string.Empty);
        }

        /// <summary>Shows the palette card with <paramref name="query"/> (the text after "&gt;" when switched from Quick Open).</summary>
        private void ShowCommandPalette(string query)
        {
            try
            {
                if (IsContentDialogOpen()) return;
                EnsureCommandPalette();
                RefreshPalettePluginCommands();
                ShowCommandOverlay(CommandPaletteCard);
                CommandPaletteTextBox.Text = query ?? string.Empty;
                UpdateCommandPaletteResults();
                DispatcherQueue.TryEnqueue(() =>
                {
                    CommandPaletteTextBox.Focus(FocusState.Programmatic);
                    CommandPaletteTextBox.SelectionStart = CommandPaletteTextBox.Text.Length;
                });
            }
            catch (Exception ex)
            {
                _logger.LogError($"Command Palette failed to open: {ex.Message}", ex);
            }
        }

        private void CommandPaletteTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            UpdateCommandPaletteResults();
        }

        /// <summary>Ranks the commands for the current query and selects the first available one.</summary>
        private void UpdateCommandPaletteResults()
        {
            try
            {
                var palette = EnsureCommandPalette();
                var matches = palette.Search(CommandPaletteTextBox.Text);

                _commandPaletteItems.Clear();
                foreach (var match in matches)
                {
                    _commandPaletteItems.Add(CommandPaletteItem.From(match));
                }

                var first = _commandPaletteItems.ToList().FindIndex(i => i.IsAvailable);
                CommandPaletteListView.SelectedIndex = _commandPaletteItems.Count == 0 ? -1 : System.Math.Max(0, first);
                UpdateCommandPaletteStatus();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Command Palette search failed: {ex.Message}", ex);
            }
        }

        private void UpdateCommandPaletteStatus()
        {
            if (_commandPaletteItems.Count == 0)
            {
                CommandPaletteStatusText.Text = "No matching commands";
                return;
            }
            if (CommandPaletteListView.SelectedItem is CommandPaletteItem { IsAvailable: false } item)
            {
                CommandPaletteStatusText.Text = string.IsNullOrEmpty(item.ReasonText) ? CommandPaletteService.DefaultUnavailableReason : item.ReasonText;
                return;
            }
            CommandPaletteStatusText.Text = $"{_commandPaletteItems.Count} command(s) — Enter to run, Esc to close";
        }

        private void CommandPaletteListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            UpdateCommandPaletteStatus();
        }

        private void CommandPaletteTextBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            switch (e.Key)
            {
                case VirtualKey.Down:
                    MoveListSelection(CommandPaletteListView, _commandPaletteItems.Count, 1);
                    e.Handled = true;
                    break;
                case VirtualKey.Up:
                    MoveListSelection(CommandPaletteListView, _commandPaletteItems.Count, -1);
                    e.Handled = true;
                    break;
                case VirtualKey.Enter:
                    if (CommandPaletteListView.SelectedItem is CommandPaletteItem selected)
                    {
                        RunCommandPaletteItem(selected);
                    }
                    e.Handled = true;
                    break;
                case VirtualKey.Escape:
                    CloseCommandOverlay();
                    e.Handled = true;
                    break;
            }
        }

        private void CommandPaletteListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is CommandPaletteItem item)
            {
                RunCommandPaletteItem(item);
            }
        }

        /// <summary>
        /// Runs one palette row: unavailable rows only explain why (Enter does nothing else). Otherwise the
        /// overlay closes first and the command runs on the next dispatcher turn, so dialogs can open.
        /// </summary>
        private void RunCommandPaletteItem(CommandPaletteItem item)
        {
            var palette = EnsureCommandPalette();
            var command = palette.Find(item.CommandKey);
            if (command == null)
            {
                CommandPaletteStatusText.Text = "That command is no longer available.";
                return;
            }
            if (!CommandPaletteService.CanRun(command, out var reason))
            {
                CommandPaletteStatusText.Text = reason ?? CommandPaletteService.DefaultUnavailableReason;
                return;
            }

            palette.RecordUsed(command.Id);
            CloseCommandOverlay();
            DispatcherQueue.TryEnqueue(() => RunPaletteCommand(command));
        }

        private void RunPaletteCommand(PaletteCommand command)
        {
            try
            {
                if (command.IsPlugin)
                {
                    // draw.io commands run through the same host flow as Tools > draw.io (bridge bar, fallbacks)
                    if (TryGetDrawioCommandId(command.Id, out var drawioCommand))
                    {
                        _ = RunDrawioCommandAsync(drawioCommand);
                    }
                    else
                    {
                        _ = RunPluginCommandAsync(command.Id);
                    }
                    return;
                }
                if (_paletteActions != null && _paletteActions.TryGetValue(command.Id, out var action))
                {
                    action();
                }
                _logger.LogInformation($"Command Palette ran {command.Id}");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Command '{command.Id}' failed: {ex.Message}", ex);
                ShowToast("The command couldn't run. See the log for details.");
            }
        }

        /// <summary>
        /// v1.9 keys: Ctrl+Shift+P (Command Palette, toggles) and Ctrl+Shift+X (Plugin Manager). Handled here
        /// rather than as KeyboardAccelerators so they also work while Focus Mode hides the menu bar. Not while
        /// Alt is down, a ContentDialog is open (which covers text boxes of the Plugin Manager), or presenting.
        /// </summary>
        private bool TryHandleV190Key(KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.P && e.Key != VirtualKey.X) return false;
            if (!IsKeyDown(VirtualKey.Control) || !IsKeyDown(VirtualKey.Shift) || IsKeyDown(VirtualKey.Menu)) return false;
            if (IsContentDialogOpen() || _presentation.IsActive || _walkthrough.IsActive) return false;

            if (e.Key == VirtualKey.P)
            {
                ToggleCommandPalette();
            }
            else
            {
                CloseCommandOverlay();
                _ = OpenPluginManagerAsync();
            }
            return true;
        }

        private async void PluginSdkDocsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await LaunchUrlAsync(PluginSdkDocsUrl);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Plugin SDK documentation couldn't be opened: {ex.Message}", ex);
            }
        }

        #endregion
    }
}
