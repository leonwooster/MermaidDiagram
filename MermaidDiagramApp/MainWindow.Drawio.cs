// MainWindow.Drawio.cs
// Partial class for MainWindow containing the v1.9 draw.io flows (spec §5.2, C14–C16) and the
// registry-driven plugin menus (§2.3):
// - File > Import (one item per enabled importer), File > Export > draw.io items (+ other plugin
//   exporters after PluginExportersSeparator), Tools > Plugin Commands, Tools > draw.io. Everything is
//   rebuilt from the plugin registry (RefreshPluginMenus, called by MainWindow.Plugins.cs after every
//   registry change) and stays collapsed while the draw.io plugin is disabled ("off means invisible").
// - Export: the diagram at the caret (picker flyout when the caret is outside several diagrams) runs
//   through the bundled plugin's exporter (which calls host service drawio.export), then a save picker.
// - Import: File > Import, File > Open / drag-and-drop / command line of .drawio, .drawio.svg,
//   .drawio.xml. Multi-page files show DrawioImportPageFlyout. The result always opens in a NEW untitled
//   tab (never saved automatically); the source file is never written.
// - Open in draw.io (bridge): the host service exports to TempFolder\drawio-bridge, launches draw.io
//   Desktop (app picker fallback through Launcher.LaunchFileAsync when it isn't installed), watches the
//   file (FileChangeMonitor) and shows DrawioBridgeInfoBar; re-import is one undoable SourceEdit checked
//   with MatchesExpected, or a new tab when the diagram changed meanwhile. Never auto-applied.
// - IDrawioHostEnvironment (the seams of DrawioHostService) and the host.invoke('drawio', …) entry point
//   used by the plugin runtime (MainWindow.Plugins.cs).
// When the plugin runtime isn't available (renderer not ready), the same host service runs directly.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region draw.io

        /// <summary>The bundled draw.io plugin (its commands are surfaced with fixed names under Tools > draw.io).</summary>
        internal const string DrawioPluginId = "com.mermaiddiagram.drawio-interop";

        private const string DrawioFormatDrawio = "drawio";
        private const string DrawioFormatDrawioSvg = "drawio-svg";
        private const string DrawioCommandOpenDesktop = "open-desktop";
        private const string DrawioCommandOpenWeb = "open-web";
        private const string DrawioCommandReimport = "reimport";
        private const string DrawioCommandCopyXml = "copy-xml";
        private const string DrawioUnsupportedTypeMessage = "draw.io export supports flowchart, sequence, ER, class and state diagrams";
        private const string DrawioImportedFormat = "Imported from draw.io ({0}). Save to keep it.";
        private const string DrawioGetDesktopUrl = "https://www.drawio.com/";
        private const long DrawioMaxImportBytes = DrawioXmlReader.MaxInputChars;

        private static readonly TimeSpan DrawioBridgePollInterval = TimeSpan.FromMilliseconds(250);

        private readonly DrawioInteropService _drawioInterop = new();
        private readonly DrawioDesktopLauncher _drawioLauncher = new();
        private DrawioHostService? _drawioHostService;
        private FileChangeMonitor? _drawioBridgeMonitor;
        private DispatcherTimer? _drawioBridgeTimer;
        private bool _drawioUiInitialized;
        private bool _drawioBridgeConflict;
        private string? _drawioNotFoundPath;
        private TaskCompletionSource<(int PageIndex, bool AllPages)?>? _drawioPageChoice;
        private readonly List<MenuFlyoutItemBase> _pluginExportMenuItems = new();
        /// <summary>Default Save As names of imported untitled tabs (<c>&lt;stem&gt;.mmd</c> / <c>.md</c>), by tab id.</summary>
        private readonly Dictionary<Guid, string> _suggestedSaveNames = new();

        /// <summary>True while the bundled draw.io plugin contributes (enabled or faulted, i.e. in the registry).</summary>
        private bool IsDrawioPluginActive =>
            PluginRegistryOrNull is { } registry
            && (registry.Exporters.Any(IsBundledDrawioExporter) || registry.Commands.Any(c => c.PluginId == DrawioPluginId));

        private static bool IsBundledDrawioExporter(RegisteredExporter exporter) => exporter.PluginId == DrawioPluginId;

        private DrawioHostService EnsureDrawioHostService() =>
            _drawioHostService ??= new DrawioHostService(_drawioInterop, new DrawioHostEnvironment(this));

        /// <summary>
        /// One-time wiring (idempotent): palette built-ins, editor drag-and-drop of draw.io files, tab-close
        /// handling of the bridge, first menu build. Called from MainWindow_Loaded (after InitializePlugins)
        /// and lazily from <see cref="RefreshPluginMenus"/>.
        /// </summary>
        private void InitializeCommandPaletteAndDrawio()
        {
            if (_drawioUiInitialized) return;
            _drawioUiInitialized = true;
            try
            {
                EnsureCommandPalette();

                CodeEditor.AllowDrop = true;
                CodeEditor.AddHandler(UIElement.DragOverEvent, new DragEventHandler(CodeEditor_FileDragOver), true);
                CodeEditor.AddHandler(UIElement.DropEvent, new DragEventHandler(CodeEditor_FileDrop), true);

                _tabService.TabClosed += TabService_DrawioTabClosed;
                RefreshPluginMenus();
            }
            catch (Exception ex)
            {
                _logger.LogError($"draw.io / palette wiring failed: {ex.Message}", ex);
            }
        }

        /// <summary>On close: ends the bridge (deletes its temp file) and stops the watcher. Never throws.</summary>
        private void CleanupDrawio()
        {
            try
            {
                _drawioHostService?.Invoke("stopBridge", default(JsonElement));
                _drawioBridgeTimer?.Stop();
                _drawioBridgeMonitor?.Dispose();
                _drawioBridgeMonitor = null;
                _tabService.TabClosed -= TabService_DrawioTabClosed;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"draw.io cleanup: {ex.Message}");
            }
        }

        #region Hooks called by MainWindow.Plugins.cs

        partial void OnPluginContributionsChanged() => RefreshPluginMenus();

        partial void InvokeDrawioHostService(string method, JsonElement parameters, ref DrawioHostResponse? response) =>
            response = InvokeDrawioHostService(method, parameters);

        partial void QueryDrawioBridgeActive(ref bool active) => active = IsDrawioBridgeActive();

        /// <summary>
        /// <c>host.invoke('drawio', method, params)</c> after validation and the <c>host.drawio</c> permission
        /// check (UI thread): runs the host service and reflects bridge changes in the UI. Never throws.
        /// </summary>
        internal DrawioHostResponse InvokeDrawioHostService(string method, JsonElement parameters)
        {
            DrawioHostResponse response;
            try
            {
                response = EnsureDrawioHostService().Invoke(method, parameters);
            }
            catch (Exception ex)
            {
                _logger.LogError($"draw.io host service '{method}' failed: {ex.Message}", ex);
                return DrawioHostResponse.Error(DrawioHostService.Failed, "The draw.io operation failed.");
            }
            try
            {
                AfterDrawioHostCall(method, response);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"draw.io UI update failed: {ex.Message}");
            }
            return response;
        }

        #endregion

        /// <summary>True when a bridge is active for the active tab (<c>when: "bridgeActive"</c>).</summary>
        private bool IsDrawioBridgeActive()
        {
            var bridge = _drawioHostService?.Bridge;
            var active = _tabService.ActiveTab;
            return bridge != null && active != null && bridge.BelongsTo(active.Id.ToString());
        }

        private static bool TryGetDrawioCommandId(string? commandKey, out string commandId)
        {
            commandId = string.Empty;
            var prefix = DrawioPluginId + "/";
            if (commandKey == null || !commandKey.StartsWith(prefix, StringComparison.Ordinal)) return false;
            commandId = commandKey.Substring(prefix.Length);
            return commandId is DrawioCommandOpenDesktop or DrawioCommandOpenWeb or DrawioCommandReimport or DrawioCommandCopyXml;
        }

        #region Plugin menus

        /// <summary>
        /// Rebuilds every registry-driven menu (File > Import, File > Export plugin items, Tools > Plugin Commands,
        /// Tools > draw.io) and the palette's plugin entries. UI thread; never throws.
        /// </summary>
        internal void RefreshPluginMenus()
        {
            if (!_drawioUiInitialized)
            {
                InitializeCommandPaletteAndDrawio();
                return;
            }
            try
            {
                var registry = PluginRegistryOrNull;
                RebuildImportMenu(registry);
                RebuildExportMenus(registry);
                RebuildPluginCommandsMenu(registry);
                UpdateDrawioMenu(registry);
                RefreshPalettePluginCommands();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Plugin menus couldn't be rebuilt: {ex.Message}", ex);
            }
        }

        private void RebuildImportMenu(PluginRegistry? registry)
        {
            ImportMenuSubItem.Items.Clear();
            foreach (var importer in registry?.Importers ?? Array.Empty<RegisteredImporter>())
            {
                var captured = importer;
                var text = importer.PluginId == DrawioPluginId
                    ? "draw.io Diagram (.drawio, .drawio.svg)…"
                    : $"{importer.Contribution.Label} ({string.Join(", ", importer.Contribution.Extensions.Take(3))})…";
                var item = new MenuFlyoutItem { Text = text, Tag = importer.Key };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, "Import " + importer.Contribution.Label);
                item.Click += (_, _) => _ = ImportWithImporterAsync(captured);
                ImportMenuSubItem.Items.Add(item);
            }
            ImportMenuSubItem.Visibility = ImportMenuSubItem.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RebuildExportMenus(PluginRegistry? registry)
        {
            var hasDrawio = registry?.FindExporter(DrawioPluginId + "/" + DrawioFormatDrawio) != null;
            var hasDrawioSvg = registry?.FindExporter(DrawioPluginId + "/" + DrawioFormatDrawioSvg) != null;
            ExportDrawioMenuItem.Visibility = hasDrawio ? Visibility.Visible : Visibility.Collapsed;
            ToolbarExportDrawioMenuItem.Visibility = ExportDrawioMenuItem.Visibility;
            ExportDrawioSvgMenuItem.Visibility = hasDrawioSvg ? Visibility.Visible : Visibility.Collapsed;
            ToolbarExportDrawioSvgMenuItem.Visibility = ExportDrawioSvgMenuItem.Visibility;

            // Other plugins' exporters go after PluginExportersSeparator in File > Export
            var parent = FindParentSubItem(PluginExportersSeparator);
            foreach (var old in _pluginExportMenuItems) parent?.Items.Remove(old);
            _pluginExportMenuItems.Clear();

            var others = (registry?.Exporters ?? Array.Empty<RegisteredExporter>()).Where(x => !IsBundledDrawioExporter(x)).ToList();
            if (parent != null)
            {
                var index = parent.Items.IndexOf(PluginExportersSeparator) + 1;
                foreach (var exporter in others)
                {
                    var captured = exporter;
                    var item = new MenuFlyoutItem { Text = $"{exporter.Contribution.Label} ({exporter.Contribution.Extension})…", Tag = exporter.Key };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, $"Export {exporter.Contribution.Label} ({exporter.PluginName})");
                    item.Click += (_, _) => _ = ExportWithPluginAsync(captured);
                    parent.Items.Insert(index++, item);
                    _pluginExportMenuItems.Add(item);
                }
            }
            PluginExportersSeparator.Visibility = _pluginExportMenuItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RebuildPluginCommandsMenu(PluginRegistry? registry)
        {
            PluginCommandsMenuSubItem.Items.Clear();
            // The draw.io plugin's commands have their fixed Tools > draw.io items
            var groups = (registry?.CommandsByPlugin() ?? Array.Empty<IGrouping<string, RegisteredCommand>>())
                .Where(g => g.Key != DrawioPluginId)
                .ToList();
            foreach (var group in groups)
            {
                var pluginName = group.First().PluginName;
                var sub = new MenuFlyoutSubItem { Text = pluginName };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(sub, pluginName + " commands");
                foreach (var command in group)
                {
                    var key = command.Key;
                    var item = new MenuFlyoutItem { Text = command.Contribution.Title, Tag = key };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, command.PaletteTitle);
                    item.Click += (_, _) => _ = RunPluginCommandAsync(key);
                    sub.Items.Add(item);
                }
                PluginCommandsMenuSubItem.Items.Add(sub);
            }
            PluginCommandsMenuSubItem.Visibility = PluginCommandsMenuSubItem.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateDrawioMenu(PluginRegistry? registry)
        {
            bool Has(string id) => registry?.FindCommand(DrawioPluginId + "/" + id) != null;
            DrawioOpenDesktopMenuItem.Visibility = Has(DrawioCommandOpenDesktop) ? Visibility.Visible : Visibility.Collapsed;
            DrawioOpenWebMenuItem.Visibility = Has(DrawioCommandOpenWeb) ? Visibility.Visible : Visibility.Collapsed;
            DrawioReimportMenuItem.Visibility = Has(DrawioCommandReimport) ? Visibility.Visible : Visibility.Collapsed;
            DrawioCopyXmlMenuItem.Visibility = Has(DrawioCommandCopyXml) ? Visibility.Visible : Visibility.Collapsed;
            var any = Has(DrawioCommandOpenDesktop) || Has(DrawioCommandOpenWeb) || Has(DrawioCommandReimport) || Has(DrawioCommandCopyXml);
            DrawioMenuSubItem.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            DrawioReimportMenuItem.IsEnabled = _drawioHostService?.Bridge.IsActive == true;
        }

        /// <summary>The menu sub-item whose items contain <paramref name="item"/> (menus have no parent pointer).</summary>
        private MenuFlyoutSubItem? FindParentSubItem(MenuFlyoutItemBase item)
        {
            static MenuFlyoutSubItem? Search(IList<MenuFlyoutItemBase> items, MenuFlyoutItemBase target)
            {
                foreach (var candidate in items)
                {
                    if (candidate is not MenuFlyoutSubItem sub) continue;
                    if (sub.Items.Contains(target)) return sub;
                    var nested = Search(sub.Items, target);
                    if (nested != null) return nested;
                }
                return null;
            }

            foreach (var menu in MainMenuBar.Items)
            {
                var found = Search(menu.Items, item);
                if (found != null) return found;
            }
            return null;
        }

        #endregion

        #region Menu handlers

        private void ExportDrawio_Click(object sender, RoutedEventArgs e) => _ = ExportDrawioAsync(DrawioFormatDrawio);

        private void ExportDrawioSvg_Click(object sender, RoutedEventArgs e) => _ = ExportDrawioAsync(DrawioFormatDrawioSvg);

        private void DrawioOpenDesktopMenuItem_Click(object sender, RoutedEventArgs e) => _ = RunDrawioCommandAsync(DrawioCommandOpenDesktop);

        private void DrawioOpenWebMenuItem_Click(object sender, RoutedEventArgs e) => _ = RunDrawioCommandAsync(DrawioCommandOpenWeb);

        private void DrawioReimportMenuItem_Click(object sender, RoutedEventArgs e) => _ = RunDrawioCommandAsync(DrawioCommandReimport);

        private void DrawioCopyXmlMenuItem_Click(object sender, RoutedEventArgs e) => _ = RunDrawioCommandAsync(DrawioCommandCopyXml);

        private void DrawioBridgeReimport_Click(object sender, RoutedEventArgs e) => _ = RunDrawioCommandAsync(DrawioCommandReimport);

        private void DrawioBridgeNewTab_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var host = EnsureDrawioHostService();
                _drawioBridgeConflict = false;
                if (!host.ReimportAsNewTab(out var message))
                {
                    ShowDrawioStatus(InfoBarSeverity.Error, "Couldn't re-import from draw.io", message);
                }
                UpdateDrawioBridgeBar();
            }
            catch (Exception ex)
            {
                _logger.LogError($"draw.io import as new tab failed: {ex.Message}", ex);
            }
        }

        /// <summary>Stop ends the bridge (deletes the temp file); in the conflict prompt it is "Cancel".</summary>
        private void DrawioBridgeStop_Click(object sender, RoutedEventArgs e)
        {
            if (_drawioBridgeConflict)
            {
                _drawioBridgeConflict = false;
                UpdateDrawioBridgeBar();
                return;
            }
            InvokeDrawioHostService("stopBridge", default(JsonElement));
            ShowToast("Stopped editing in draw.io");
        }

        private async void DrawioGetDesktop_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await LaunchUrlAsync(DrawioGetDesktopUrl);
            }
            catch (Exception ex)
            {
                _logger.LogError($"draw.io download page couldn't be opened: {ex.Message}", ex);
            }
        }

        /// <summary>"Save a copy…" when draw.io Desktop wasn't found: the bridge file to a place the user picks.</summary>
        private async void DrawioSaveCopy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var source = _drawioNotFoundPath ?? _drawioHostService?.Bridge.TempFilePath;
                if (string.IsNullOrEmpty(source) || !File.Exists(source))
                {
                    ShowToast("The draw.io file is no longer available. Open it in draw.io again.");
                    return;
                }
                var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                WinRT_InterOp.InitializeWithWindow(picker, this);
                picker.FileTypeChoices.Add("draw.io Diagram", new List<string> { ".drawio" });
                picker.SuggestedFileName = _drawioHostService?.Bridge.Stem ?? "diagram";
                var file = await picker.PickSaveFileAsync();
                if (file == null) return;
                var content = await File.ReadAllTextAsync(source);
                await FileIO.WriteTextAsync(file, content);
                DrawioStatusInfoBar.IsOpen = false;
                ShowToast($"Saved {file.Name}. Open it in draw.io, then File > Import it back.");
            }
            catch (Exception ex)
            {
                _logger.LogError($"draw.io copy couldn't be saved: {ex.Message}", ex);
                ShowDrawioStatus(InfoBarSeverity.Error, "Couldn't save the copy", ex.Message);
            }
        }

        #endregion

        #region Commands (Tools > draw.io, palette, bridge bar)

        /// <summary>
        /// Runs a draw.io command through the bundled plugin (which calls the host service); when the plugin
        /// runtime isn't available the host service runs directly for the diagram at the caret.
        /// </summary>
        private async Task RunDrawioCommandAsync(string commandId)
        {
            try
            {
                CloseCommandOverlay();
                if (commandId == DrawioCommandReimport)
                {
                    // Re-import edits the tab the bridge came from: bring it to the front first
                    var bridge = EnsureDrawioHostService().Bridge;
                    if (!bridge.IsActive)
                    {
                        ShowToast(DrawioHostService.NoBridgeMessage);
                        return;
                    }
                    var tab = _tabService.Tabs.FirstOrDefault(t => t.Id.ToString() == bridge.TabId);
                    if (tab != null && tab.Id != _tabService.ActiveTab?.Id) await SwitchToTabAsync(tab);
                }
                else if (!ActiveDocumentHasDiagram())
                {
                    ShowToast("Open a document with a diagram first");
                    return;
                }

                PluginCallCompletion? completion = null;
                if (PluginRegistryOrNull?.FindCommand(DrawioPluginId + "/" + commandId) != null)
                {
                    completion = await InvokePluginAsync(DrawioPluginId, PluginCallKind.Command, commandId, new Dictionary<string, object?>());
                }
                if (completion == null)
                {
                    await RunDrawioCommandDirectAsync(commandId);
                    return;
                }
                if (!completion.Ok)
                {
                    ShowDrawioStatus(InfoBarSeverity.Error, "draw.io", completion.ErrorMessage ?? "The draw.io command failed.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"draw.io command '{commandId}' failed: {ex.Message}", ex);
                ShowDrawioStatus(InfoBarSeverity.Error, "draw.io", "The draw.io command failed. See the log for details.");
            }
        }

        private async Task RunDrawioCommandDirectAsync(string commandId)
        {
            _logger.LogInformation($"draw.io '{commandId}' runs without the plugin runtime");
            if (commandId == DrawioCommandReimport)
            {
                ReportDrawioHostError(InvokeDrawioHostServiceWith("reimport", new Dictionary<string, object?>()));
                return;
            }

            var index = await ChooseDiagramForDrawioAsync();
            if (index < 0) return;
            var parameters = new Dictionary<string, object?> { ["diagramIndex"] = index };
            switch (commandId)
            {
                case DrawioCommandOpenDesktop:
                    ReportDrawioHostError(InvokeDrawioHostServiceWith("openInDesktop", parameters));
                    break;
                case DrawioCommandOpenWeb:
                    ReportDrawioHostError(InvokeDrawioHostServiceWith("openInWeb", parameters));
                    break;
                case DrawioCommandCopyXml:
                    parameters["format"] = "xml";
                    var response = InvokeDrawioHostServiceWith("export", parameters);
                    if (ReportDrawioHostError(response)) return;
                    var xml = ResultString(response, "content") ?? string.Empty;
                    ShowToast(CopyTextToClipboard(xml) ? "Copied as draw.io XML" : "The diagram couldn't be copied");
                    break;
            }
        }

        private DrawioHostResponse InvokeDrawioHostServiceWith(string method, Dictionary<string, object?> parameters)
        {
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
            return InvokeDrawioHostService(method, document.RootElement.Clone());
        }

        /// <summary>Shows a host-service error; true when <paramref name="response"/> is one.</summary>
        private bool ReportDrawioHostError(DrawioHostResponse response)
        {
            if (response.Ok) return false;
            ShowDrawioStatus(InfoBarSeverity.Error, "draw.io", response.Message ?? "The draw.io operation failed.");
            return true;
        }

        private static bool ResultBool(DrawioHostResponse response, string name) =>
            response.Result is System.Text.Json.Nodes.JsonObject result && result[name] is System.Text.Json.Nodes.JsonValue value
            && value.TryGetValue<bool>(out var flag) && flag;

        private static string? ResultString(DrawioHostResponse response, string name) =>
            response.Result is System.Text.Json.Nodes.JsonObject result && result[name] is System.Text.Json.Nodes.JsonValue value
            && value.TryGetValue<string>(out var text) ? text : null;

        /// <summary>UI side effects of a host-service call, whichever path (plugin or direct) made it.</summary>
        private void AfterDrawioHostCall(string method, DrawioHostResponse response)
        {
            switch (method)
            {
                case "openInDesktop":
                    _drawioBridgeConflict = false;
                    if (response.Ok) DrawioStatusInfoBar.IsOpen = false;
                    break;
                case "openInWeb" when response.Ok && ResultBool(response, "copiedToClipboard"):
                    ShowToast(DrawioWebLink.ClipboardMessage);
                    break;
                case "reimport" when response.Ok:
                    var applied = ResultBool(response, "applied");
                    var conflict = ResultBool(response, "conflict");
                    var message = ResultString(response, "message");
                    _drawioBridgeConflict = !applied && conflict;
                    if (applied)
                    {
                        var newTab = ResultBool(response, "newTab");
                        ShowToast(newTab ? message ?? "Opened the draw.io diagram in a new tab" : "Re-imported from draw.io — Ctrl+Z to undo");
                    }
                    else if (!conflict && !string.IsNullOrEmpty(message))
                    {
                        ShowToast(message);
                    }
                    break;
                case "stopBridge":
                    _drawioBridgeConflict = false;
                    break;
            }
            UpdateDrawioBridgeBar();
        }

        #endregion

        #region Bridge bar and watcher

        /// <summary>Reflects the bridge state in DrawioBridgeInfoBar, Tools > draw.io and the watcher timer.</summary>
        private void UpdateDrawioBridgeBar()
        {
            var bridge = _drawioHostService?.Bridge;
            var active = bridge?.IsActive == true;
            DrawioReimportMenuItem.IsEnabled = active;
            if (!active)
            {
                _drawioBridgeConflict = false;
                DrawioBridgeInfoBar.IsOpen = false;
                _drawioBridgeTimer?.Stop();
                return;
            }

            EnsureDrawioBridgeTimer();
            if (_drawioBridgeConflict)
            {
                DrawioBridgeInfoBar.Severity = InfoBarSeverity.Warning;
                DrawioBridgeInfoBar.Message = DrawioBridgeSession.BlockChangedMessage;
                DrawioBridgeReimportButton.Visibility = Visibility.Collapsed;
                DrawioBridgeNewTabButton.Visibility = Visibility.Visible;
                DrawioBridgeStopButton.Content = "Cancel";
            }
            else
            {
                DrawioBridgeInfoBar.Severity = bridge!.HasChanges ? InfoBarSeverity.Success : InfoBarSeverity.Informational;
                DrawioBridgeInfoBar.Message = bridge.StatusMessage ?? string.Empty;
                DrawioBridgeReimportButton.Visibility = Visibility.Visible;
                DrawioBridgeNewTabButton.Visibility = Visibility.Collapsed;
                DrawioBridgeStopButton.Content = "Stop";
            }
            DrawioBridgeInfoBar.IsOpen = true;
        }

        private void EnsureDrawioBridgeTimer()
        {
            if (_drawioBridgeTimer == null)
            {
                _drawioBridgeTimer = new DispatcherTimer { Interval = DrawioBridgePollInterval };
                _drawioBridgeTimer.Tick += DrawioBridgeTimer_Tick;
            }
            if (!_drawioBridgeTimer.IsEnabled) _drawioBridgeTimer.Start();
        }

        /// <summary>Debounced "draw.io saved" detection (800 ms, DrawioBridgeSession): the bar changes, nothing is applied.</summary>
        private void DrawioBridgeTimer_Tick(object? sender, object e)
        {
            var host = _drawioHostService;
            if (host == null || !host.Bridge.IsActive)
            {
                _drawioBridgeTimer?.Stop();
                return;
            }
            if (host.PollBridge(DateTime.UtcNow))
            {
                UpdateDrawioBridgeBar();
            }
        }

        private void StartDrawioBridgeWatch(string path)
        {
            StopDrawioBridgeWatch();
            var monitor = new FileChangeMonitor();
            monitor.FileChanged += DrawioBridgeMonitor_FileChanged;
            if (!monitor.Watch(path))
            {
                _logger.LogWarning("The draw.io bridge file can't be watched; use Re-import after saving in draw.io");
            }
            _drawioBridgeMonitor = monitor;
        }

        private void StopDrawioBridgeWatch()
        {
            var monitor = _drawioBridgeMonitor;
            _drawioBridgeMonitor = null;
            if (monitor == null) return;
            monitor.FileChanged -= DrawioBridgeMonitor_FileChanged;
            monitor.Dispose();
        }

        /// <summary>Watcher callback (thread pool): marshalled to the UI thread.</summary>
        private void DrawioBridgeMonitor_FileChanged(object? sender, FileChangeEventArgs e)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    if (e.Kind == FileChangeKind.Deleted) return;
                    _drawioHostService?.OnBridgeFileChanged(DateTime.UtcNow);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug($"draw.io bridge change not recorded: {ex.Message}");
                }
            });
        }

        /// <summary>Closing the bridge's tab ends the bridge and deletes the temp file.</summary>
        private void TabService_DrawioTabClosed(object? sender, TabChangedEventArgs e)
        {
            try
            {
                if (e.Tab == null) return;
                _suggestedSaveNames.Remove(e.Tab.Id);
                if (_drawioHostService?.Bridge.BelongsTo(e.Tab.Id.ToString()) == true)
                {
                    _drawioHostService.OnTabClosed(e.Tab.Id.ToString());
                    UpdateDrawioBridgeBar();
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"draw.io tab close handling failed: {ex.Message}");
            }
        }

        /// <summary>draw.io Desktop not installed: the Windows app picker for the file, then the fallback choices.</summary>
        private async Task LaunchDrawioWithPickerAsync(string path)
        {
            var launched = false;
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(path);
                launched = await Windows.System.Launcher.LaunchFileAsync(file, new Windows.System.LauncherOptions { DisplayApplicationPicker = true });
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"The app picker for the draw.io file failed: {ex.Message}");
            }
            if (launched) return;

            _drawioNotFoundPath = path;
            ShowDrawioStatus(InfoBarSeverity.Warning, DrawioDesktopLauncher.NotFoundMessage,
                "Install draw.io Desktop, open the diagram in draw.io on the web, or save a copy and open it yourself.", showNotFoundActions: true);
        }

        #endregion

        #region Export

        /// <summary>Whether the diagram at the caret can be exported to draw.io (palette availability).</summary>
        private bool CanExportDrawio()
        {
            var document = GetActiveDrawioDocument();
            if (document == null) return false;
            var diagrams = _drawioInterop.ListDiagrams(document.Text, document.IsMarkdown);
            if (diagrams.Count == 0) return false;
            var index = _drawioInterop.FindDiagramAt(document.Text, document.IsMarkdown, GetEditorCaretLine());
            return index < 0 ? diagrams.Any(d => d.IsExportable) : diagrams.FirstOrDefault(d => d.Index == index)?.IsExportable == true;
        }

        /// <summary>
        /// File > Export > draw.io: the diagram at the caret through the bundled exporter, then a save picker.
        /// Success → toast with shape/connector counts; conversion warnings → DrawioStatusInfoBar with Details.
        /// </summary>
        private async Task ExportDrawioAsync(string format)
        {
            try
            {
                var document = GetActiveDrawioDocument();
                if (document == null || MermaidElementLocator.EnumerateBlocks(document.Text, document.IsMarkdown).Count == 0)
                {
                    ShowToast("Open a document with a diagram first");
                    return;
                }
                var index = await ChooseDiagramForDrawioAsync();
                if (index < 0) return;

                string? content = null;
                var warnings = new List<string>();
                var completion = IsDrawioPluginActive
                    ? await InvokePluginAsync(DrawioPluginId, PluginCallKind.Export, format, new Dictionary<string, object?> { ["diagramIndex"] = index })
                    : null;
                if (completion != null)
                {
                    if (!completion.Ok || completion.Export == null)
                    {
                        ShowDrawioStatus(InfoBarSeverity.Error, "Couldn't export to draw.io", completion.ErrorMessage ?? MermaidToDrawioConverter.FailedMessage);
                        return;
                    }
                    content = completion.Export.Text ?? (completion.Export.Bytes != null ? Encoding.UTF8.GetString(completion.Export.Bytes) : null);
                    warnings.AddRange(completion.Warnings);
                    warnings.AddRange(completion.Export.Warnings);
                }
                else
                {
                    // Plugin runtime not available: the host service with the page's layout hint and SVG when it has them
                    var layout = await GetDiagramLayoutAtAsync(index);
                    var svg = format == DrawioFormatDrawioSvg ? await GetDiagramSvgAtAsync(index) : null;
                    var result = _drawioInterop.Export(document.Text, document.IsMarkdown, index, layout, string.IsNullOrEmpty(svg) ? null : svg,
                        new DrawioExportOptions { Format = format });
                    if (!result.Success)
                    {
                        ShowDrawioStatus(InfoBarSeverity.Error, "Couldn't export to draw.io", result.Error ?? MermaidToDrawioConverter.FailedMessage);
                        return;
                    }
                    content = result.Content;
                    warnings.AddRange(result.Warnings.Select(w => w.Message));
                }
                if (string.IsNullOrEmpty(content))
                {
                    ShowDrawioStatus(InfoBarSeverity.Error, "Couldn't export to draw.io", MermaidToDrawioConverter.FailedMessage);
                    return;
                }

                var extension = format == DrawioFormatDrawioSvg ? ".drawio.svg" : ".drawio";
                var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                WinRT_InterOp.InitializeWithWindow(picker, this);
                picker.FileTypeChoices.Add(format == DrawioFormatDrawioSvg ? "Editable SVG for draw.io" : "draw.io Diagram", new List<string> { extension });
                picker.SuggestedFileName = DrawioBridgeSession.DefaultExportStem(document.FileName, index) + (format == DrawioFormatDrawioSvg ? ".drawio" : string.Empty);
                var file = await picker.PickSaveFileAsync();
                if (file == null) return;

                await FileIO.WriteTextAsync(file, content);
                _pluginSettings.SaveDrawioLastExportFormat(format);

                var (shapes, connectors) = CountDrawioCells(content);
                var summary = $"Exported to {file.Name} ({shapes} shape{(shapes == 1 ? string.Empty : "s")}, {connectors} connector{(connectors == 1 ? string.Empty : "s")})";
                ShowToast(summary);
                if (warnings.Count > 0)
                {
                    ShowDrawioStatus(InfoBarSeverity.Warning, summary,
                        $"{warnings.Count} Mermaid feature{(warnings.Count == 1 ? " has" : "s have")} no draw.io equivalent.", details: warnings);
                }
                else
                {
                    DrawioStatusInfoBar.IsOpen = false;
                }
                _logger.LogInformation($"draw.io export: {format}, diagram {index}, {shapes} shapes, {connectors} connectors, {warnings.Count} warnings");
            }
            catch (Exception ex)
            {
                _logger.LogError($"draw.io export failed: {ex.Message}", ex);
                ShowDrawioStatus(InfoBarSeverity.Error, "Couldn't export to draw.io", "The export failed. See the log for details.");
            }
        }

        /// <summary>Another plugin's exporter (File > Export section / palette): content from the plugin, then a save picker.</summary>
        private async Task ExportWithPluginAsync(RegisteredExporter exporter)
        {
            try
            {
                if (!ActiveDocumentHasDiagram())
                {
                    ShowToast("Open a document with a diagram first");
                    return;
                }
                var index = await ChooseDiagramForDrawioAsync(requireDrawioType: false);
                if (index < 0) return;

                var completion = await InvokePluginAsync(exporter.PluginId, PluginCallKind.Export, exporter.Contribution.Id,
                    new Dictionary<string, object?> { ["diagramIndex"] = index });
                if (completion == null)
                {
                    ShowToast($"{exporter.PluginName} isn't available right now. Check Tools > Plugins…");
                    return;
                }
                if (!completion.Ok || completion.Export == null)
                {
                    ShowToast($"{exporter.PluginName}: {completion.ErrorMessage ?? "the export failed"}");
                    return;
                }

                var extension = exporter.Contribution.Extension;
                var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                WinRT_InterOp.InitializeWithWindow(picker, this);
                picker.FileTypeChoices.Add(exporter.Contribution.Label, new List<string> { extension });
                picker.SuggestedFileName = DrawioBridgeSession.DefaultExportStem(GetActiveDrawioDocument()?.FileName, index);
                var file = await picker.PickSaveFileAsync();
                if (file == null) return;

                if (completion.Export.Bytes != null)
                {
                    await FileIO.WriteBytesAsync(file, completion.Export.Bytes);
                }
                else
                {
                    await FileIO.WriteTextAsync(file, completion.Export.Text ?? string.Empty);
                }
                ShowToast($"Exported to {file.Name}");
                var warnings = completion.Warnings.Concat(completion.Export.Warnings).ToList();
                if (warnings.Count > 0) ShowDrawioStatus(InfoBarSeverity.Warning, $"Exported to {file.Name}", $"{exporter.PluginName} reported warnings.", details: warnings);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Plugin export failed: {ex.Message}", ex);
                ShowToast("The export failed. See the log for details.");
            }
        }

        /// <summary>
        /// The diagram to export: the one at the caret, else a picker flyout of the document's diagrams.
        /// -1 when cancelled or (for draw.io) the chosen diagram type can't be exported.
        /// </summary>
        private async Task<int> ChooseDiagramForDrawioAsync(bool requireDrawioType = true)
        {
            var document = GetActiveDrawioDocument();
            if (document == null) return -1;
            var diagrams = _drawioInterop.ListDiagrams(document.Text, document.IsMarkdown);
            if (diagrams.Count == 0) return -1;

            var index = _drawioInterop.FindDiagramAt(document.Text, document.IsMarkdown, GetEditorCaretLine());
            if (index < 0)
            {
                index = await PickDiagramAsync(diagrams, requireDrawioType);
                if (index < 0) return -1;
            }

            if (requireDrawioType && diagrams.FirstOrDefault(d => d.Index == index)?.IsExportable != true)
            {
                ShowDrawioStatus(InfoBarSeverity.Informational, "Not exportable to draw.io", DrawioUnsupportedTypeMessage + ".");
                return -1;
            }
            return index;
        }

        private Task<int> PickDiagramAsync(IReadOnlyList<DrawioDiagramChoice> diagrams, bool requireDrawioType)
        {
            var choice = new TaskCompletionSource<int>();
            var flyout = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
            foreach (var diagram in diagrams)
            {
                var captured = diagram.Index;
                var header = string.IsNullOrWhiteSpace(diagram.Header) ? diagram.Type : diagram.Header;
                var item = new MenuFlyoutItem
                {
                    Text = $"Diagram {diagram.Index + 1}: {header}",
                    IsEnabled = !requireDrawioType || diagram.IsExportable
                };
                if (requireDrawioType && !diagram.IsExportable) ToolTipService.SetToolTip(item, DrawioUnsupportedTypeMessage);
                item.Click += (_, _) => choice.TrySetResult(captured);
                flyout.Items.Add(item);
            }
            flyout.Closed += (_, _) => DispatcherQueue.TryEnqueue(() => choice.TrySetResult(-1));
            flyout.ShowAt(DrawioFlyoutAnchor);
            return choice.Task;
        }

        /// <summary>The page's layout hint of diagram <paramref name="index"/> (window.getDiagramLayoutAt); null without one.</summary>
        private async Task<DrawioLayoutHint?> GetDiagramLayoutAtAsync(int index)
        {
            try
            {
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null || index < 0) return null;
                var json = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(
                    $"(function(){{ try {{ var r = window.getDiagramLayoutAt ? window.getDiagramLayoutAt({index}) : null; return r ? JSON.stringify(r) : ''; }} catch (e) {{ return ''; }} }})()");
                var text = JsonSerializer.Deserialize<string>(json);
                if (string.IsNullOrEmpty(text) || text.Length > DrawioLayoutHint.MaxJsonChars) return null;
                return DrawioLayoutHint.TryParse(text, out var hint) ? hint : null;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"draw.io layout hint not captured: {ex.Message}");
                return null;
            }
        }

        private static (int Shapes, int Connectors) CountDrawioCells(string content)
        {
            var read = DrawioXmlReader.Read(content);
            var page = read.Document?.Pages.FirstOrDefault();
            if (page == null) return (0, 0);
            return (page.Vertices.Count(v => !page.IsStructural(v)), page.Cells.Count(c => c.IsEdge));
        }

        #endregion

        #region Import

        /// <summary>File > Import > &lt;importer&gt;: a file picker for its extensions, then the import flow.</summary>
        private async Task ImportWithImporterAsync(RegisteredImporter importer)
        {
            try
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                WinRT_InterOp.InitializeWithWindow(picker, this);
                // Pickers filter by the last extension (".drawio.svg" → ".svg"); the content is sniffed anyway
                foreach (var extension in importer.Contribution.Extensions
                             .Select(x => "." + x.TrimStart('.').Split('.').Last())
                             .Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    picker.FileTypeFilter.Add(extension);
                }
                if (picker.FileTypeFilter.Count == 0) picker.FileTypeFilter.Add("*");
                var file = await picker.PickSingleFileAsync();
                if (file == null) return;

                if (importer.PluginId == DrawioPluginId)
                {
                    await ImportDrawioFileAsync(file.Path);
                }
                else
                {
                    await ImportFileWithPluginAsync(importer.Key, file.Path);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Import failed: {ex.Message}", ex);
                ShowToast("The import failed. See the log for details.");
            }
        }

        /// <summary>
        /// Imports a draw.io file (.drawio, .drawio.svg, .drawio.xml, sniffed .xml/.svg) into a NEW untitled tab:
        /// multi-page files ask which page (or all pages into one Markdown document). The first page goes through
        /// the bundled plugin's importer; other pages / all pages and the no-runtime case use the host service.
        /// The source file is never written.
        /// </summary>
        private async Task ImportDrawioFileAsync(string path)
        {
            var fileName = Path.GetFileName(path);
            try
            {
                if (fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    ShowDrawioStatus(InfoBarSeverity.Warning, "Can't import this file", DrawioXmlReader.PngNotSupportedMessage + ".");
                    return;
                }
                var length = await Task.Run(() => new FileInfo(path).Length);
                if (length > DrawioMaxImportBytes)
                {
                    ShowDrawioStatus(InfoBarSeverity.Error, "Can't import this file", DrawioInteropService.TooLargeMessage + ".");
                    return;
                }
                var text = await Task.Run(() => File.ReadAllText(path));

                var read = await Task.Run(() => DrawioXmlReader.Read(text));
                if (!read.Success)
                {
                    ShowDrawioStatus(InfoBarSeverity.Error, $"Can't import {fileName}", (read.Error ?? DrawioXmlReader.NotDrawioMessage) + ".");
                    return;
                }

                var pageIndex = 0;
                var allPages = false;
                if (read.PageCount > 1)
                {
                    var names = read.Document!.Pages.Select((p, i) => string.IsNullOrWhiteSpace(p.Name) ? $"Page-{i + 1}" : p.Name).ToList();
                    var choice = await ChooseDrawioPageAsync(fileName, names);
                    if (choice == null) return;
                    (pageIndex, allPages) = choice.Value;
                }

                string? mermaid = null;
                var warnings = new List<string>();
                var usedRoundTrip = false;
                if (pageIndex == 0 && !allPages && IsDrawioPluginActive)
                {
                    var completion = await InvokePluginAsync(DrawioPluginId, PluginCallKind.Import, "drawio", new Dictionary<string, object?>
                    {
                        ["fileName"] = fileName,
                        ["extension"] = DrawioExtensionOf(fileName),
                        ["text"] = text
                    });
                    if (completion != null)
                    {
                        if (!completion.Ok || completion.Import == null)
                        {
                            ShowDrawioStatus(InfoBarSeverity.Error, $"Can't import {fileName}", completion.ErrorMessage ?? DrawioXmlReader.DamagedMessage);
                            return;
                        }
                        mermaid = completion.Import.Mermaid;
                        warnings.AddRange(completion.Warnings);
                        warnings.AddRange(completion.Import.Warnings);
                    }
                }
                if (mermaid == null)
                {
                    var result = await Task.Run(() => _drawioInterop.Import(text, fileName, new DrawioImportOptions { PageIndex = pageIndex, AllPages = allPages }));
                    if (!result.Success)
                    {
                        ShowDrawioStatus(InfoBarSeverity.Error, $"Can't import {fileName}", (result.Error ?? DrawioXmlReader.DamagedMessage) + ".");
                        return;
                    }
                    mermaid = result.Mermaid;
                    usedRoundTrip = result.UsedRoundTripSource;
                    warnings.AddRange(result.Warnings.Select(w => w.Message));
                }

                var suggested = DrawioInteropService.SuggestImportName(fileName, allPages);
                var source = mermaid.EndsWith("\n", StringComparison.Ordinal) ? mermaid : mermaid + "\n";
                await OpenDrawioResultInNewTabAsync(source, allPages ? ContentType.MarkdownWithMermaid : ContentType.Mermaid, suggested);

                var message = string.Format(System.Globalization.CultureInfo.InvariantCulture, DrawioImportedFormat, fileName)
                    + (usedRoundTrip ? " The original Mermaid source was restored." : string.Empty);
                ShowDrawioStatus(warnings.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success, "Imported from draw.io", message, details: warnings);
                _logger.LogInformation($"draw.io import: page {(allPages ? "all" : (pageIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture))} of {read.PageCount}, {warnings.Count} warnings");
            }
            catch (Exception ex)
            {
                _logger.LogError($"draw.io import failed: {ex.Message}", ex);
                ShowDrawioStatus(InfoBarSeverity.Error, $"Can't import {fileName}", "The file couldn't be read. See the log for details.");
            }
        }

        private static string DrawioExtensionOf(string fileName)
        {
            foreach (var suffix in CommandLineFileArguments.DrawioSuffixes.OrderByDescending(s => s.Length))
            {
                if (fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return suffix;
            }
            return Path.GetExtension(fileName).ToLowerInvariant();
        }

        /// <summary>"This file has N pages: [Page ▾] Import page / Import all". Null when dismissed.</summary>
        private Task<(int PageIndex, bool AllPages)?> ChooseDrawioPageAsync(string fileName, IReadOnlyList<string> pageNames)
        {
            _drawioPageChoice?.TrySetResult(null);
            var choice = new TaskCompletionSource<(int PageIndex, bool AllPages)?>();
            _drawioPageChoice = choice;

            DrawioImportPageTitleText.Text = $"{fileName} has {pageNames.Count} pages";
            DrawioImportPageComboBox.ItemsSource = pageNames.ToList();
            DrawioImportPageComboBox.SelectedIndex = 0;
            DrawioImportPageFlyout.ShowAt(DrawioFlyoutAnchor);
            return choice.Task;
        }

        private void DrawioImportPageButton_Click(object sender, RoutedEventArgs e) =>
            CompleteDrawioPageChoice((System.Math.Max(0, DrawioImportPageComboBox.SelectedIndex), false));

        private void DrawioImportAllPagesButton_Click(object sender, RoutedEventArgs e) => CompleteDrawioPageChoice((0, true));

        private void CompleteDrawioPageChoice((int PageIndex, bool AllPages) value)
        {
            _pluginSettings.SaveDrawioImportAllPages(value.AllPages);
            _drawioPageChoice?.TrySetResult(value);
            DrawioImportPageFlyout.Hide();
        }

        private void DrawioImportPageFlyout_Closed(object sender, object e) => _drawioPageChoice?.TrySetResult(null);

        /// <summary>A new untitled, dirty tab with the imported source; Save As suggests <paramref name="suggestedName"/>.</summary>
        private async Task OpenDrawioResultInNewTabAsync(string source, ContentType contentType, string suggestedName)
        {
            await OpenSourceInNewTabAsync(source, contentType);
            var tab = _tabService.ActiveTab;
            if (tab != null && string.IsNullOrEmpty(tab.FilePath))
            {
                _suggestedSaveNames[tab.Id] = suggestedName;
            }
        }

        /// <summary>The Save As name suggested for an imported untitled tab (without extension).</summary>
        private bool TryGetSuggestedSaveName(TabState? tab, out string name)
        {
            name = string.Empty;
            if (tab == null || !string.IsNullOrEmpty(tab.FilePath) || !_suggestedSaveNames.TryGetValue(tab.Id, out var suggested)) return false;
            name = Path.GetFileNameWithoutExtension(suggested);
            return name.Length > 0;
        }

        #endregion

        #region Drag and drop onto the editor

        private void CodeEditor_FileDragOver(object sender, DragEventArgs e)
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            if (e.DragUIOverride != null) e.DragUIOverride.Caption = "Open / import";
            e.Handled = true;
        }

        /// <summary>draw.io files dropped on the editor are imported into new tabs; other supported files open.</summary>
        private async void CodeEditor_FileDrop(object sender, DragEventArgs e)
        {
            try
            {
                if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
                e.Handled = true;
                var items = await e.DataView.GetStorageItemsAsync();
                foreach (var file in items.OfType<StorageFile>().Take(10))
                {
                    if (CommandLineFileArguments.IsDrawioFile(file.Path) || DrawioInteropService.NeedsSniff(file.Name) && await LooksLikeDrawioAsync(file.Path))
                    {
                        await ImportDrawioFileAsync(file.Path);
                    }
                    else if (CommandLineFileArguments.IsSupportedFile(file.Path))
                    {
                        await OpenFileInTabAsync(file.Path);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Drop failed: {ex.Message}", ex);
            }
        }

        private async Task<bool> LooksLikeDrawioAsync(string path)
        {
            try
            {
                return await Task.Run(() =>
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.Length > DrawioMaxImportBytes) return false;
                    return DrawioXmlReader.Sniff(File.ReadAllText(path)) != DrawioSourceKind.None;
                });
            }
            catch (Exception)
            {
                return false;
            }
        }

        #endregion

        #region Shared helpers

        private int GetEditorCaretLine() => System.Math.Max(0, CodeEditor.CurrentLineIndex) + 1;

        /// <summary>The active tab as the draw.io host sees it (live editor text); null without a tab.</summary>
        private DrawioHostDocument? GetActiveDrawioDocument()
        {
            var tab = _tabService.ActiveTab;
            if (tab == null) return null;
            return new DrawioHostDocument(tab.Id.ToString(), CodeEditor.Text ?? string.Empty, IsMarkdownContent(_currentContentType),
                string.IsNullOrEmpty(tab.FilePath) ? null : tab.FileName);
        }

        private bool CopyTextToClipboard(string text)
        {
            try
            {
                var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
                package.SetText(text ?? string.Empty);
                Clipboard.SetContent(package);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Clipboard write failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>DrawioStatusInfoBar: a result or an error, optionally with a Details list and the not-found choices.</summary>
        private void ShowDrawioStatus(InfoBarSeverity severity, string title, string message, IReadOnlyList<string>? details = null, bool showNotFoundActions = false)
        {
            DrawioStatusInfoBar.Severity = severity;
            DrawioStatusInfoBar.Title = title;
            DrawioStatusInfoBar.Message = message;
            DrawioNotFoundActionsPanel.Visibility = showNotFoundActions ? Visibility.Visible : Visibility.Collapsed;
            var lines = details?.Where(d => !string.IsNullOrWhiteSpace(d)).Take(50).ToList() ?? new List<string>();
            DrawioStatusDetailsText.Text = string.Join("\n", lines.Select(l => "• " + l));
            DrawioStatusDetailsExpander.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            DrawioStatusDetailsExpander.IsExpanded = false;
            DrawioStatusInfoBar.IsOpen = true;
        }

        #endregion

        #region IDrawioHostEnvironment

        /// <summary>The window side of <see cref="DrawioHostService"/> (spec §5.7). All calls arrive on the UI thread.</summary>
        private sealed class DrawioHostEnvironment : IDrawioHostEnvironment
        {
            private readonly MainWindow _owner;

            public DrawioHostEnvironment(MainWindow owner) => _owner = owner;

            public string TempFolder => AppStoragePaths.Current.TempFolder;

            public DrawioHostDocument? GetActiveDocument() => _owner.GetActiveDrawioDocument();

            public DrawioHostDocument? GetDocument(string tabId)
            {
                var active = _owner._tabService.ActiveTab;
                if (active != null && active.Id.ToString() == tabId) return _owner.GetActiveDrawioDocument();
                var tab = _owner._tabService.Tabs.FirstOrDefault(t => t.Id.ToString() == tabId);
                if (tab == null) return null;
                return new DrawioHostDocument(tabId, tab.EditorContent ?? string.Empty, IsMarkdownContent(tab.ContentType),
                    string.IsNullOrEmpty(tab.FilePath) ? null : tab.FileName);
            }

            public bool TryWriteFile(string path, string content, out string? error)
            {
                error = null;
                try
                {
                    var folder = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(folder)) AppStoragePaths.Current.EnsureFolder(folder);
                    File.WriteAllText(path, content ?? string.Empty, new UTF8Encoding(false));
                    return true;
                }
                catch (Exception ex)
                {
                    _owner._logger.LogWarning($"draw.io bridge file couldn't be written: {ex.Message}");
                    error = "The draw.io file couldn't be written.";
                    return false;
                }
            }

            public string? TryReadFile(string path)
            {
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.Length > DrawioMaxImportBytes) return null;
                    return File.ReadAllText(path);
                }
                catch (Exception ex)
                {
                    _owner._logger.LogWarning($"draw.io bridge file couldn't be read: {ex.Message}");
                    return null;
                }
            }

            public void DeleteFile(string path)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                catch (Exception ex)
                {
                    _owner._logger.LogDebug($"draw.io bridge file not deleted: {ex.Message}");
                }
            }

            /// <summary>draw.io Desktop from the known locations / setting; otherwise the Windows app picker (async).</summary>
            public DrawioLaunchResult LaunchDesktop(string path)
            {
                var result = _owner._drawioLauncher.Launch(path, _owner._pluginSettings.LoadDrawioDesktopPath());
                switch (result.Outcome)
                {
                    case DrawioLaunchOutcome.NotFound:
                        _ = _owner.LaunchDrawioWithPickerAsync(path);
                        return result with { Message = "draw.io Desktop wasn't found. Choose an app to open the diagram." };
                    case DrawioLaunchOutcome.Failed:
                        _owner.ShowDrawioStatus(InfoBarSeverity.Error, "Couldn't open draw.io", result.Message);
                        break;
                    default:
                        _owner._logger.LogInformation("draw.io Desktop started for the bridge file");
                        break;
                }
                return result;
            }

            /// <summary>https app.diagrams.net only (DrawioWebLink.IsAllowed), through the https-only launcher.</summary>
            public bool LaunchWeb(Uri uri)
            {
                if (!DrawioWebLink.IsAllowed(uri)) return false;
                _ = _owner.LaunchUrlAsync(uri.AbsoluteUri);
                return true;
            }

            public bool CopyText(string text) => _owner.CopyTextToClipboard(text);

            /// <summary>
            /// Re-import into the bridge's tab as ONE undoable edit: the tab must be the active one, the block is
            /// re-enumerated, and the edit is applied only when its lines still equal the captured block
            /// (MatchesExpected, then TryApplySourceEdit).
            /// </summary>
            public bool TryReplaceBlock(string tabId, int diagramIndex, string expectedBlockText, string newBlockText, out string? message)
            {
                message = null;
                var active = _owner._tabService.ActiveTab;
                if (active == null || active.Id.ToString() != tabId)
                {
                    var name = _owner._tabService.Tabs.FirstOrDefault(t => t.Id.ToString() == tabId)?.FileName ?? "original";
                    message = $"Switch to the '{name}' tab, then Re-import.";
                    return false;
                }

                var lines = _owner.CodeEditor.Lines.ToList();
                var text = string.Join("\n", lines);
                var blocks = MermaidElementLocator.EnumerateBlocks(text, IsMarkdownContent(_owner._currentContentType));
                if (diagramIndex < 0 || diagramIndex >= blocks.Count)
                {
                    message = DrawioBridgeSession.BlockChangedMessage;
                    return false;
                }
                var block = blocks[diagramIndex];
                var removeCount = System.Math.Max(0, block.ContentEndLine - block.ContentStartLine + 1);
                var edit = new SourceEdit(block.ContentStartLine, removeCount, SplitLines(newBlockText), SplitLines(expectedBlockText));
                if (!MermaidSourceEditService.MatchesExpected(lines, edit))
                {
                    message = DrawioBridgeSession.BlockChangedMessage;
                    return false;
                }
                if (!_owner.TryApplySourceEdit(edit, out var error))
                {
                    message = error ?? DrawioBridgeSession.BlockChangedMessage;
                    return false;
                }
                _owner._logger.LogInformation($"draw.io re-import applied to diagram {diagramIndex} ({edit.NewLines.Count} lines)");
                return true;
            }

            public void OpenNewTab(string fileName, string text, string infoMessage)
            {
                var contentType = fileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? ContentType.MarkdownWithMermaid : ContentType.Mermaid;
                _ = OpenAsync();

                async Task OpenAsync()
                {
                    try
                    {
                        await _owner.OpenDrawioResultInNewTabAsync(text, contentType, fileName);
                        _owner.ShowDrawioStatus(InfoBarSeverity.Success, "Imported from draw.io", infoMessage);
                    }
                    catch (Exception ex)
                    {
                        _owner._logger.LogError($"draw.io result couldn't open in a new tab: {ex.Message}", ex);
                    }
                }
            }

            public void StartWatching(string path) => _owner.StartDrawioBridgeWatch(path);

            public void StopWatching() => _owner.StopDrawioBridgeWatch();

            private static IReadOnlyList<string> SplitLines(string? text) =>
                (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        }

        #endregion

        #endregion
    }
}
