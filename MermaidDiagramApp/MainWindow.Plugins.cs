// v1.9 Two-Tier Plugin SDK host and Plugin Manager (spec §3, §4, §8).
// Startup: InitializePlugins() discovers bundled + user plugins off the UI thread (no plugin code runs),
// resolves consent from plugins-state.json and fills the PluginRegistry that menus and the Command
// Palette read (MainWindow.CommandPalette.cs / MainWindow.Drawio.cs rebuild through the
// OnPluginContributionsChanged hook). Tier 1 web plugins run in the preview page's sandboxed
// iframe + worker runtime (UnifiedRenderer.html, window.mddPlugins.*); every host request they make
// is re-validated here with PluginHostRequestValidator and document writes are one undoable
// SourceEdit applied through TryApplySourceEdit. Tier 2 native sidecars run through the
// SidecarHostFactory host, gated by DistributionPolicy (never in the Store edition), with
// SidecarPermissionMediator in front of the ISidecarHostServices implementation below.
// The Plugin Manager (PluginManagerDialog) lists, filters, enables/disables, reviews permissions,
// installs from a folder or .zip (review panel inside the dialog), uninstalls, resets data,
// reloads (also hot reload in Developer Mode through PluginFolderWatcher) and edits sidecar secrets.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Storage.Pickers;
using Windows.System;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Types

        /// <summary>Outcome of one plugin contribution call as seen by callers that need more than the completion.</summary>
        internal sealed record PluginInvokeOutcome(bool Ok, string? ErrorCode, string? Message, PluginCallCompletion? Completion)
        {
            public PluginImportResult? Import => Completion?.Import;
            public PluginExportResult? Export => Completion?.Export;
        }

        /// <summary>A plugin linter diagnostic mapped to a document line (1-based) for the F7 results.</summary>
        internal sealed record PluginLintFinding(string PluginName, int Line, int? Column, PluginLintSeverity Severity, string Message, string? Code);

        /// <summary>Host-side result of one plugin host request (shared by Tier 1 replies and Tier 2 JSON-RPC replies).</summary>
        private sealed record PluginHostOutcome(bool Ok, string? ResultJson, string? ErrorCode, string? Message)
        {
            public static PluginHostOutcome Success(string? resultJson = null) => new(true, resultJson ?? "null", null, null);
            public static PluginHostOutcome Fail(string code, string message) => new(false, null, code, message);
        }

        /// <summary>A web plugin loaded (or being loaded) into the renderer's runtime.</summary>
        private sealed class WebPluginInstance
        {
            public WebPluginInstance(string pluginId, string? contentHash, IReadOnlyList<string> granted)
            {
                PluginId = pluginId;
                ContentHash = contentHash;
                Granted = granted;
            }

            public string PluginId { get; }
            public string? ContentHash { get; }
            public IReadOnlyList<string> Granted { get; }
            public bool IsActive { get; set; }
            public TaskCompletionSource<bool> Activation { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private enum PluginReviewMode { None, Install, Consent }

        #endregion

        #region Fields

        private const string PluginManagerSdkDocsUrl = "https://github.com/leonwooster/MermaidDiagram/blob/main/docs/PLUGIN_SDK.md";
        private const int PluginMaxImportFileBytes = 16 * 1024 * 1024;
        private static readonly TimeSpan PluginWatchdogInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan PluginSidecarIdleCheck = TimeSpan.FromMinutes(1);

        private readonly PluginRegistry _pluginRegistry = ResolveAppService<PluginRegistry>() ?? new PluginRegistry();
        private PluginSettingsService _pluginSettings = new();
        private PluginStateStore? _pluginStateStore;
        private IPluginSecretStore? _pluginSecretStore;
        private PluginStorageService? _pluginStorage;
        private PluginRuntimeCoordinator _pluginCoordinator = new();
        private PluginLogFilter? _pluginLogFilter;
        private readonly PluginDiscoveryService _pluginDiscovery = new();
        private PluginTierPolicy _pluginTierPolicy = PluginTierPolicy.Standalone;
        private PluginInstallService? _pluginInstaller;
        private PluginUninstallService? _pluginUninstaller;
        private ISidecarHost? _sidecarHost;
        private SidecarPermissionMediator? _sidecarMediator;
        private SidecarHttpFetcher? _sidecarHttpFetcher;
        private PluginFolderWatcher? _pluginFolderWatcher;
        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _pluginWatchdogTimer;
        private DateTimeOffset _pluginLastIdleCheck = DateTimeOffset.UtcNow;

        private IReadOnlyList<PluginDescriptor> _pluginDescriptors = Array.Empty<PluginDescriptor>();
        private readonly Dictionary<string, PluginState> _pluginRuntimeStates = new(StringComparer.Ordinal);
        private readonly Dictionary<string, WebPluginInstance> _webPlugins = new(StringComparer.Ordinal);
        private readonly Dictionary<string, TaskCompletionSource<PluginCallCompletion>> _pluginCallWaiters = new(StringComparer.Ordinal);
        private readonly HashSet<string> _pluginThemeOwners = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, ThemePreset>> _pluginDynamicThemes = new(StringComparer.Ordinal);
        private readonly HashSet<string> _pluginIconPackIds = new(StringComparer.Ordinal);
        private bool _pluginsInitialized;
        private bool _pluginRuntimeReady;
        private bool _pluginsClosed;
        private int _pluginDiscoveryGeneration;

        /// <summary>Raw JSON of the web message being dispatched (set by CoreWebView2_WebMessageReceived; structured readers need it).</summary>
        private string? _lastWebMessageJson;

        // Plugin Manager dialog state
        private readonly ObservableCollection<PluginListItem> _pluginListItems = new();
        private readonly ObservableCollection<PluginSecretItem> _pluginSecretItems = new();
        private bool _isPluginManagerOpen;
        private bool _suppressPluginToggle;
        private string _pluginFilter = PluginSettingsService.DefaultManagerFilter;
        private PluginDescriptor? _selectedPluginDescriptor;
        private PluginSecretItem? _editingPluginSecret;
        private PluginReviewMode _pluginReviewMode = PluginReviewMode.None;
        private PluginInstallPreparation? _pendingPluginInstall;
        private PluginDescriptor? _pendingPluginConsent;
        private bool _pluginInstallBusy;

        // Consent InfoBar (sidecar workspace writes / secrets): one request at a time
        private readonly SemaphoreSlim _pluginConsentGate = new(1, 1);
        private TaskCompletionSource<bool>? _pluginConsentTcs;

        #endregion

        #region Hooks implemented by MainWindow.Drawio.cs / MainWindow.CommandPalette.cs (U2)

        /// <summary>Rebuild Import/Export/Plugin Commands/draw.io menus and the palette's plugin commands (UI thread).</summary>
        partial void OnPluginContributionsChanged();

        /// <summary><c>host.invoke('drawio', …)</c> after validation; leave <paramref name="response"/> null → <c>unknown-service</c>.</summary>
        partial void InvokeDrawioHostService(string method, JsonElement parameters, ref DrawioHostResponse? response);

        /// <summary><c>host.invoke('plantuml', …)</c> after validation (v2.0 C4, MainWindow.PlantUml.cs); null → <c>unknown-service</c>.</summary>
        partial void InvokePlantUmlHostService(string method, JsonElement parameters, ref PluginHostServiceResponse? response);

        /// <summary>True when a draw.io bridge file is open for the active tab (<c>when: "bridgeActive"</c>).</summary>
        partial void QueryDrawioBridgeActive(ref bool active);

        #endregion

        #region Lifecycle

        /// <summary>
        /// Called once from MainWindow_Loaded after the v1.8 initialisers. Creates the plugin services,
        /// the (edition-gated) sidecar host, and starts discovery off the UI thread. No plugin code runs
        /// here: web plugins load when the page posts <c>pluginRuntimeReady</c>, sidecars on first use.
        /// </summary>
        private void InitializePlugins()
        {
            if (_pluginsInitialized) return;
            _pluginsInitialized = true;
            try
            {
                var paths = AppStoragePaths.Current;
                var distribution = DistributionPolicy.Current;
                _pluginTierPolicy = PluginTierPolicy.FromDistribution(distribution);
                _pluginSettings = ResolveAppService<PluginSettingsService>() ?? new PluginSettingsService();
                _pluginStateStore = ResolveAppService<PluginStateStore>() ?? new PluginStateStore(paths.PluginStateFile);
                _pluginSecretStore = ResolveAppService<IPluginSecretStore>() ?? PluginSecretStoreFactory.CreateDefault(paths.PluginSecretsFile);
                _pluginStorage = ResolveAppService<PluginStorageService>() ?? new PluginStorageService(paths.PluginDataFolder);
                _pluginCoordinator = ResolveAppService<PluginRuntimeCoordinator>() ?? new PluginRuntimeCoordinator();
                var secrets = _pluginSecretStore;
                _pluginLogFilter = new PluginLogFilter(knownSecrets: id => secrets.GetSecretValuesForRedaction(id));
                _pluginInstaller = new PluginInstallService(paths.PluginsFolder, paths.BundledPluginsFolder, _pluginStateStore, _pluginTierPolicy, PluginAppVersion);
                _pluginUninstaller = new PluginUninstallService(paths.PluginsFolder, _pluginStateStore, _pluginStorage, _pluginSecretStore);
                _pluginFilter = _pluginSettings.LoadManagerFilter();

                // Tier 2: the mediator checks every sidecar → host request before the adapter below runs it.
                _sidecarHttpFetcher = new SidecarHttpFetcher();
                _sidecarMediator = new SidecarPermissionMediator(ResolveSidecarContext, new SidecarHostServicesAdapter(this));
                var mediator = _sidecarMediator;
                _sidecarHost = SidecarHostFactory.Create(
                    DistributionPolicy.Current,
                    new SidecarHostOptions
                    {
                        PluginDataRoot = paths.PluginDataFolder,
                        AppVersion = PluginAppVersion.ToString(),
                        Locale = System.Globalization.CultureInfo.CurrentUICulture.Name,
                        IsDark = _isDarkTheme
                    },
                    handler: mediator,
                    log: line => _logger.LogInformation($"[sidecar] {line}"),
                    knownSecrets: () => mediator.KnownSecrets);
                _sidecarHost.Faulted += SidecarHost_Faulted;

                _pluginRegistry.Changed += PluginRegistry_Changed;

                _pluginWatchdogTimer = DispatcherQueue.CreateTimer();
                _pluginWatchdogTimer.Interval = PluginWatchdogInterval;
                _pluginWatchdogTimer.Tick += PluginWatchdogTimer_Tick;
                _pluginWatchdogTimer.Start();

                _logger.LogInformation($"Plugins: {distribution.EditionLabel}; sidecars {(_sidecarHost.IsEnabled ? "available" : "disabled")}");

                // Housekeeping (.staging older than 1 h, .trash) and discovery run on the thread pool
                var installer = _pluginInstaller;
                _ = Task.Run(() =>
                {
                    try
                    {
                        var result = installer.Housekeeping();
                        if (result.StagingRemoved + result.TrashRemoved + result.Failed > 0)
                        {
                            _logger.LogInformation($"Plugin housekeeping: {result.StagingRemoved} staging, {result.TrashRemoved} trash, {result.Failed} left");
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning($"Plugin housekeeping failed: {ex.Message}");
                    }
                });
                _ = RefreshPluginsAsync();

                if (_pluginSettings.LoadDeveloperMode()) StartPluginFolderWatcher();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Plugin initialization failed: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Called from CleanupOnClose after StopCoEditOnClose(): kills every sidecar (Job Object + synchronous kill),
        /// unloads the web runtime's plugins, stops the developer watcher and fails pending calls.
        /// </summary>
        private void CleanupPlugins()
        {
            if (_pluginsClosed) return;
            _pluginsClosed = true;
            try
            {
                _pluginWatchdogTimer?.Stop();
                if (_pluginWatchdogTimer != null) _pluginWatchdogTimer.Tick -= PluginWatchdogTimer_Tick;
                StopPluginFolderWatcher();
                _pluginRegistry.Changed -= PluginRegistry_Changed;

                foreach (var id in _webPlugins.Keys.ToList()) UnloadWebPlugin(id, "app closing");
                _webPlugins.Clear();
                foreach (var waiter in _pluginCallWaiters.Values.ToList())
                {
                    waiter.TrySetCanceled();
                }
                _pluginCallWaiters.Clear();

                if (_sidecarHost != null)
                {
                    _sidecarHost.Faulted -= SidecarHost_Faulted;
                    _sidecarHost.KillAll();
                    _sidecarHost.Dispose();
                    _sidecarHost = null;
                }
                _sidecarHttpFetcher?.Dispose();
                _sidecarHttpFetcher = null;
                _pluginConsentTcs?.TrySetResult(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Plugin cleanup: {ex.Message}");
            }
        }

        /// <summary>App version for manifest compatibility checks (assembly version, fallback constant).</summary>
        private static SemVersion PluginAppVersion =>
            SemVersion.TryParse(AppUpdateService.GetInstalledVersion(), out var version) ? version
            : SemVersion.TryParse(AppUpdateService.FallbackCurrentVersion, out var fallback) ? fallback
            : default!;

        private void PluginWatchdogTimer_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
        {
            try
            {
                foreach (var completion in _pluginCoordinator.Expire())
                {
                    CompletePluginCall(completion);
                    var id = completion.Call.PluginId;
                    if (completion.ErrorCode == PluginHostErrorCodes.Timeout && _webPlugins.ContainsKey(id))
                    {
                        UnloadWebPlugin(id, "call timeout");
                        RecordPluginFault(id, "timeout");
                    }
                }
                foreach (var expired in _pluginCoordinator.ExpireHostRequests())
                {
                    _logger.LogDebug($"Plugin host request {expired.Method} of {expired.PluginId} expired");
                }

                var now = DateTimeOffset.UtcNow;
                if (now - _pluginLastIdleCheck >= PluginSidecarIdleCheck && _sidecarHost != null)
                {
                    _pluginLastIdleCheck = now;
                    var host = _sidecarHost;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var stopped = await host.StopIdleAsync();
                            if (stopped > 0) _logger.LogInformation($"Stopped {stopped} idle sidecar plugin(s)");
                        }
                        catch (Exception ex)
                        {
                            _logger.LogDebug($"Sidecar idle stop failed: {ex.Message}");
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Plugin watchdog: {ex.Message}");
            }
        }

        #endregion

        #region Discovery and registry

        /// <summary>Full rediscovery (startup, Reload All, install, uninstall). Applies on the UI thread.</summary>
        private async Task RefreshPluginsAsync(string? selectKey = null)
        {
            if (_pluginStateStore == null) return;
            var generation = ++_pluginDiscoveryGeneration;
            try
            {
                var paths = AppStoragePaths.Current;
                var store = _pluginStateStore;
                var policy = _pluginTierPolicy;
                var discovery = _pluginDiscovery;
                var descriptors = await Task.Run(() =>
                {
                    var roots = new PluginDiscoveryRoots(paths.BundledPluginsFolder, paths.PluginsFolder);
                    var found = discovery.Discover(roots, store.Snapshot(), policy, PluginAppVersion);
                    foreach (var skip in discovery.LastSkipped)
                    {
                        _logger.LogDebug($"Plugin folder skipped ({skip.Source}): {PluginPaths.GetName(skip.FolderPath)} - {skip.Reason}");
                    }
                    return found;
                });
                if (_pluginsClosed || generation != _pluginDiscoveryGeneration) return;

                // Files changed but no permission was added: keep the consent, update the stored hash silently
                foreach (var (id, hash) in PluginDiscoveryService.SilentHashUpdates(descriptors, store.Snapshot()))
                {
                    if (store.UpdateHash(id, hash, out var error)) _logger.LogInformation($"Plugin {id}: files changed, permissions unchanged (hash updated)");
                    else if (error != null) _logger.LogWarning($"Plugin {id}: hash not updated: {error}");
                }
                if (!store.IsReadOnly) store.Reconcile(descriptors.Where(d => d.Manifest != null).Select(d => d.Manifest!.Id));
                if (store.LastLoadWarning is { } warning) _logger.LogWarning($"Plugins: {warning}");

                ApplyPluginDescriptors(descriptors);
                if (_isPluginManagerOpen) RefreshPluginList(selectKey);
                _logger.LogInformation($"Plugins discovered: {descriptors.Count} ({descriptors.Count(d => d.IsEnabledState)} enabled)");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Plugin discovery failed: {ex.Message}", ex);
            }
        }

        /// <summary>Rediscovers one plugin folder (toggle, reload, hot reload) and updates the registry.</summary>
        private PluginDescriptor? RefreshPluginFolder(PluginDescriptor descriptor)
        {
            if (_pluginStateStore == null) return null;
            try
            {
                var updated = _pluginDiscovery.DiscoverFolder(descriptor.FolderPath, descriptor.Source, _pluginStateStore.Snapshot(), _pluginTierPolicy, PluginAppVersion);
                var id = updated.Manifest?.Id;
                if (id != null && updated.State == PluginState.Enabled && updated.ContentHash != null
                    && _pluginStateStore.Get(id) is { } record && record.GrantedHash != null && record.GrantedHash != updated.ContentHash)
                {
                    _pluginStateStore.UpdateHash(id, updated.ContentHash, out _);
                }
                // A duplicate id stays a Conflict even after a folder-only rediscovery
                if (descriptor.State == PluginState.Conflict) updated = updated with { State = PluginState.Conflict, StateReason = descriptor.StateReason };
                var list = _pluginDescriptors.Select(d => PluginPaths.AreSame(d.FolderPath, descriptor.FolderPath) ? updated : d).ToList();
                ApplyPluginDescriptors(list);
                return _pluginDescriptors.FirstOrDefault(d => PluginPaths.AreSame(d.FolderPath, descriptor.FolderPath));
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Plugin rediscovery failed ({PluginPaths.GetName(descriptor.FolderPath)}): {ex.Message}");
                return null;
            }
        }

        /// <summary>Overlays runtime states (Faulted/Suspended), updates the registry, badge and startup activations.</summary>
        private void ApplyPluginDescriptors(IReadOnlyList<PluginDescriptor> descriptors)
        {
            var applied = descriptors.Select(ApplyPluginRuntimeState).ToList();
            var previous = _pluginDescriptors;
            _pluginDescriptors = applied;

            // Plugins that stopped being runnable (disabled, invalid, removed, changed) are unloaded / killed
            foreach (var old in previous)
            {
                var id = old.Manifest?.Id;
                if (id == null) continue;
                var now = applied.FirstOrDefault(d => d.Manifest?.Id == id && PluginPaths.AreSame(d.FolderPath, old.FolderPath));
                var stillRuns = now != null && now.IsEnabledState && now.State != PluginState.Suspended;
                if (!stillRuns || (now != null && now.ContentHash != old.ContentHash && old.ContentHash != null))
                {
                    if (_webPlugins.ContainsKey(id)) UnloadWebPlugin(id, stillRuns ? "files changed" : "disabled");
                    if (old.Manifest?.Tier == PluginTier.Sidecar)
                    {
                        _sidecarHost?.Kill(id);
                        _sidecarMediator?.ResetSession(id);
                    }
                }
            }

            _pluginRegistry.Update(applied);
            UpdatePluginProblemsBadge();
            _ = ActivateStartupPluginsAsync();
        }

        private PluginDescriptor ApplyPluginRuntimeState(PluginDescriptor descriptor)
        {
            var id = descriptor.Manifest?.Id;
            if (id == null || !descriptor.IsEnabledState) return descriptor;
            if (_pluginCoordinator.IsSuspended(id)) return descriptor with { State = PluginState.Suspended, StateReason = PluginRuntimeCoordinator.SuspendedMessage };
            if (_pluginRuntimeStates.TryGetValue(id, out var state) && state == PluginState.Faulted)
            {
                return descriptor with { State = PluginState.Faulted };
            }
            return descriptor;
        }

        private void PluginRegistry_Changed(object? sender, PluginRegistryChangedEventArgs e)
        {
            try
            {
                if (!e.IsEmpty) _logger.LogInformation($"Plugin contributions: +{e.Added.Count} -{e.Removed.Count}");
                ApplyPluginThemes();
                _ = ApplyPluginIconPacksAsync();
                OnPluginContributionsChanged();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Plugin contribution update failed: {ex.Message}");
            }
        }

        /// <summary>Declarative + registered themes → read-only presets <c>plugin:&lt;id&gt;:&lt;theme&gt;</c>.</summary>
        private void ApplyPluginThemes()
        {
            var byPlugin = new Dictionary<string, List<ThemePreset>>(StringComparer.Ordinal);
            foreach (var theme in _pluginRegistry.Themes)
            {
                try
                {
                    var info = new FileInfo(theme.FilePath);
                    if (!info.Exists || info.Length > ThemePresetJson.MaxPluginThemeBytes) continue;
                    var json = File.ReadAllText(theme.FilePath);
                    if (ThemePresetJson.TryReadPluginTheme(json, theme.PresetId, $"{theme.Contribution.Label} ({theme.PluginName})", out var preset, out var error))
                    {
                        (byPlugin.TryGetValue(theme.PluginId, out var list) ? list : byPlugin[theme.PluginId] = new List<ThemePreset>()).Add(preset);
                    }
                    else
                    {
                        _logger.LogWarning($"Plugin theme {theme.PresetId} ignored: {error}");
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning($"Plugin theme {theme.PresetId} unreadable: {ex.Message}");
                }
            }
            foreach (var (pluginId, dynamicThemes) in _pluginDynamicThemes)
            {
                if (_pluginRegistry.Find(pluginId) is not { IsEnabledState: true }) continue;
                (byPlugin.TryGetValue(pluginId, out var list) ? list : byPlugin[pluginId] = new List<ThemePreset>()).AddRange(dynamicThemes.Values);
            }

            foreach (var stale in _pluginThemeOwners.Where(id => !byPlugin.ContainsKey(id)).ToList())
            {
                ThemePresets.RemovePluginPresets(stale);
                _pluginThemeOwners.Remove(stale);
            }
            foreach (var (pluginId, presets) in byPlugin)
            {
                ThemePresets.AddPluginPresets(pluginId, presets);
                _pluginThemeOwners.Add(pluginId);
            }
        }

        /// <summary>Declarative icon packs → read-only packs <c>plg-xxxxxxxx</c> through the local pack loader (C20).</summary>
        private async Task ApplyPluginIconPacksAsync()
        {
            try
            {
                var wanted = _pluginRegistry.IconPacks.ToList();
                var catalog = IconCatalog;
                var loader = IconPackLoader;
                var stale = _pluginIconPackIds.Where(id => wanted.All(p => p.PackId != id) && !id.StartsWith("dyn:", StringComparison.Ordinal)).ToList();
                foreach (var packId in stale)
                {
                    catalog.RemoveLocalPack(packId);
                    _pluginIconPackIds.Remove(packId);
                }
                var missing = wanted.Where(p => !_pluginIconPackIds.Contains(p.PackId)).ToList();
                if (missing.Count == 0) return;
                var loaded = await Task.Run(() => missing.Select(p => (p, loader.LoadFolder(p.FolderPath))).ToList());
                foreach (var (registered, result) in loaded)
                {
                    if (!result.Success || result.Pack == null)
                    {
                        _logger.LogWarning($"Plugin icon pack {registered.PackId} not loaded: {result.Error}");
                        continue;
                    }
                    if (catalog.AddOrReplacePluginPack(RetagIconPack(result.Pack, registered.PackId, registered.DisplayName)))
                    {
                        _pluginIconPackIds.Add(registered.PackId);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Plugin icon packs: {ex.Message}");
            }
        }

        private static IconPack RetagIconPack(IconPack pack, string packId, string displayName) => pack with
        {
            Id = packId,
            DisplayName = displayName,
            Icons = pack.Icons.Select(i => i with { PackId = packId }).ToList(),
            Macros = pack.Macros.Select(m => m with { PackId = packId }).ToList()
        };

        private void UpdatePluginProblemsBadge()
        {
            try
            {
                var problems = _pluginDescriptors.Any(d => d.State is PluginState.Faulted or PluginState.Suspended);
                PluginProblemsBadge.Visibility = problems ? Visibility.Visible : Visibility.Collapsed;
                var tip = problems ? "Plugins (Ctrl+Shift+X) - a plugin has problems" : "Plugins (Ctrl+Shift+X)";
                ToolTipService.SetToolTip(PluginManagerButton, tip);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Plugin badge: {ex.Message}");
            }
        }

        private PluginDescriptor? FindPluginDescriptor(string? pluginId) =>
            pluginId == null ? null : _pluginDescriptors.FirstOrDefault(d => d.Manifest?.Id == pluginId && d.State != PluginState.Conflict);

        private static string PluginDisplayName(PluginDescriptor? descriptor) =>
            descriptor?.Manifest?.Name ?? (descriptor != null ? descriptor.FolderName : "Plugin");

        /// <summary>Permissions in force: bundled plugins ship pre-granted; user plugins get granted ∩ requested.</summary>
        private IReadOnlyList<string> GrantedPluginPermissions(PluginDescriptor descriptor)
        {
            var manifest = descriptor.Manifest;
            if (manifest == null) return Array.Empty<string>();
            if (descriptor.Source == PluginSource.Bundled) return manifest.Permissions;
            var record = _pluginStateStore?.Get(manifest.Id);
            if (record == null) return Array.Empty<string>();
            return manifest.Permissions.Where(p => record.GrantedPermissions.Contains(p, StringComparer.Ordinal)).ToList();
        }

        private static bool IsRunnablePlugin(PluginDescriptor? descriptor) =>
            descriptor?.Manifest != null && descriptor.State is PluginState.Enabled or PluginState.Faulted;

        /// <summary>Counts a fault (3 in 10 minutes → Suspended), persists it (code + time only) and refreshes the UI.</summary>
        private void RecordPluginFault(string pluginId, string code)
        {
            try
            {
                var suspended = _pluginCoordinator.RecordFault(pluginId, code);
                _pluginStateStore?.RecordFault(pluginId, code, out _);
                _pluginRuntimeStates[pluginId] = PluginState.Faulted;
                _logger.LogWarning($"Plugin {pluginId} fault: {code}{(suspended ? " (suspended)" : string.Empty)}");
                if (suspended)
                {
                    if (_webPlugins.ContainsKey(pluginId)) UnloadWebPlugin(pluginId, "suspended");
                    _sidecarHost?.Kill(pluginId);
                    var name = PluginDisplayName(FindPluginDescriptor(pluginId));
                    ShowToast($"{name} stopped after 3 errors. Reload it in Plugins to try again.");
                }
                ApplyPluginDescriptors(_pluginDescriptors.ToList());
                if (_isPluginManagerOpen) RefreshPluginList(_selectedPluginDescriptor?.Key);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Plugin fault bookkeeping: {ex.Message}");
            }
        }

        private void ClearPluginFaults(string pluginId)
        {
            _pluginCoordinator.ResetFaults(pluginId);
            _pluginRuntimeStates.Remove(pluginId);
            _pluginStateStore?.ClearFaults(pluginId, out _);
            _sidecarHost?.ResetFaults(pluginId);
            _pluginLogFilter?.Reset(pluginId);
        }

        #endregion

        #region Tier 1 web runtime (UnifiedRenderer.html window.mddPlugins)

        /// <summary>Dispatches the eight page → host plugin messages (spec §9.3). Never throws.</summary>
        private void HandlePluginWebMessage(WebMessage message, string? json)
        {
            json ??= _lastWebMessageJson;
            _lastWebMessageJson = null;
            try
            {
                switch (message.Type)
                {
                    case WebMessageTypes.PluginRuntimeReady:
                        OnPluginRuntimeReady(PluginWebMessages.ReadRuntimeReady(message));
                        break;
                    case WebMessageTypes.PluginActivated:
                        OnPluginActivated(PluginWebMessages.ReadActivated(json));
                        break;
                    case WebMessageTypes.PluginActivationFailed:
                        OnPluginActivationFailed(PluginWebMessages.ReadActivationFailed(message));
                        break;
                    case WebMessageTypes.PluginResult:
                        OnPluginResult(PluginWebMessages.ReadResult(json));
                        break;
                    case WebMessageTypes.PluginHostRequest:
                        _ = OnPluginHostRequestAsync(PluginWebMessages.ReadHostRequest(json));
                        break;
                    case WebMessageTypes.PluginFault:
                        OnPluginFault(PluginWebMessages.ReadFault(message));
                        break;
                    case WebMessageTypes.PluginLog:
                        OnPluginLog(PluginWebMessages.ReadLog(message));
                        break;
                    case WebMessageTypes.PluginOverlayState:
                        if (PluginWebMessages.ReadOverlayState(message) is { } overlay && _webPlugins.ContainsKey(overlay.PluginId))
                        {
                            _logger.LogDebug($"Plugin {overlay.PluginId} overlay {overlay.OverlayId}: {overlay.Count} decoration(s) on diagram {overlay.DiagramIndex}");
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Plugin message '{message.Type}' failed: {ex.Message}");
            }
        }

        /// <summary>The page (re)started its runtime: every previous instance is gone, startup plugins load again.</summary>
        private void OnPluginRuntimeReady(int? protocol)
        {
            if (protocol != PluginWebMessages.SupportedProtocol)
            {
                _logger.LogWarning("Plugin runtime reported an unsupported protocol; web plugins stay off");
                return;
            }
            foreach (var id in _webPlugins.Keys.ToList()) DropWebPluginInstance(id);
            _pluginRuntimeReady = true;
            _logger.LogInformation("Plugin runtime ready");
            _ = ActivateStartupPluginsAsync();
        }

        private void OnPluginActivated(PluginActivatedMessage? activated)
        {
            if (activated == null || !_webPlugins.TryGetValue(activated.PluginId, out var instance)) return;
            var descriptor = FindPluginDescriptor(activated.PluginId);
            var declared = descriptor?.Manifest?.Contributes;
            // Declared == registered: the renderer checks too, the host re-checks (T7)
            var undeclared = declared == null
                ? activated.Registrations.ToList()
                : activated.Registrations.Where(r => !declared.IdsOf(r.Kind).Contains(r.Id, StringComparer.Ordinal)).ToList();
            if (undeclared.Count > 0)
            {
                _logger.LogWarning($"Plugin {activated.PluginId} registered undeclared contributions; unloading");
                UnloadWebPlugin(activated.PluginId, "undeclared contribution");
                RecordPluginFault(activated.PluginId, "protocol");
                return;
            }
            instance.IsActive = true;
            instance.Activation.TrySetResult(true);
            _logger.LogInformation($"Plugin {activated.PluginId} activated in {activated.Ms} ms ({activated.Registrations.Count} registrations)");
            if (_pluginRuntimeStates.Remove(activated.PluginId))
            {
                ApplyPluginDescriptors(_pluginDescriptors.ToList());
                if (_isPluginManagerOpen) RefreshPluginList(_selectedPluginDescriptor?.Key);
            }
        }

        private void OnPluginActivationFailed(PluginActivationFailedMessage? failed)
        {
            if (failed == null || !_webPlugins.TryGetValue(failed.PluginId, out var instance)) return;
            _webPlugins.Remove(failed.PluginId);
            instance.Activation.TrySetResult(false);
            _logger.LogWarning($"Plugin {failed.PluginId} failed to activate ({failed.Code}): {PluginLogFilter.Clean(failed.Message)}");
            RecordPluginFault(failed.PluginId, failed.Code == "undeclared" ? "protocol" : failed.Code);
        }

        private void OnPluginResult(PluginResultMessage? result)
        {
            if (result == null || !_webPlugins.ContainsKey(result.PluginId)) return;
            var completion = _pluginCoordinator.Complete(result);
            if (completion == null)
            {
                _logger.LogDebug($"Ignoring a result for an unknown call of {result.PluginId}");
                return;
            }
            CompletePluginCall(completion);
            // A page-side timeout removed the iframe: forget the instance and count one fault (a following
            // pluginFault for the same plugin then finds no instance). Plugin errors are answers, not faults.
            if (!completion.Ok && completion.ErrorCode == PluginHostErrorCodes.Timeout && _webPlugins.ContainsKey(result.PluginId))
            {
                DropWebPluginInstance(result.PluginId);
                RecordPluginFault(result.PluginId, "timeout");
            }
        }

        private void OnPluginFault(PluginFaultMessage? fault)
        {
            if (fault == null || !_webPlugins.ContainsKey(fault.PluginId)) return;
            _logger.LogWarning($"Plugin {fault.PluginId} fault ({fault.Code}): {PluginLogFilter.Clean(fault.Message)}");
            // The page already removed the iframe; forget the instance and fail its calls
            DropWebPluginInstance(fault.PluginId);
            RecordPluginFault(fault.PluginId, fault.Code);
        }

        private void OnPluginLog(PluginLogMessage? log)
        {
            if (log == null || !_webPlugins.ContainsKey(log.PluginId) || _pluginLogFilter == null) return;
            var decision = _pluginLogFilter.Filter(log.PluginId, log.Level, log.Message);
            if (!decision.Accepted || decision.Text == null) return;
            var line = $"[plugin {log.PluginId}] {decision.Text}";
            switch (log.Level)
            {
                case PluginLogLevel.Error: _logger.LogWarning(line); break;
                case PluginLogLevel.Warning: _logger.LogInformation(line); break;
                default: _logger.LogDebug(line); break;
            }
        }

        /// <summary>Optional: called by the FrameNavigationStarting guard after it cancelled a plugin frame navigation.</summary>
        private void OnPluginFrameNavigationBlocked(string uri)
        {
            _logger.LogWarning($"Blocked a frame navigation from the preview ({LogSanitizer.Sanitize(uri.Length > 120 ? uri.Substring(0, 120) : uri)})");
        }

        private void CompletePluginCall(PluginCallCompletion completion)
        {
            if (_pluginCallWaiters.Remove(completion.Call.CallId, out var waiter)) waiter.TrySetResult(completion);
            if (completion.Call.InvocationId != null && completion.Call.Kind != PluginCallKind.Command)
            {
                _pluginCoordinator.EndInvocation(completion.Call.InvocationId);
            }
        }

        /// <summary>Loads every enabled web plugin with <c>activation: "startup"</c> that isn't loaded yet.</summary>
        private async Task ActivateStartupPluginsAsync()
        {
            try
            {
                if (!_pluginRuntimeReady) return;
                foreach (var descriptor in _pluginDescriptors.Where(d => IsRunnablePlugin(d)
                             && d.Manifest!.Tier == PluginTier.Web
                             && d.Manifest.Activation == PluginActivation.Startup
                             && !_webPlugins.ContainsKey(d.Manifest.Id)).ToList())
                {
                    await EnsureWebPluginActiveAsync(descriptor);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Startup plugin activation failed: {ex.Message}");
            }
        }

        /// <summary>Loads the plugin into the page (reading its validated entry file) and waits for activation.</summary>
        private async Task<bool> EnsureWebPluginActiveAsync(PluginDescriptor descriptor)
        {
            var manifest = descriptor.Manifest;
            if (manifest == null || manifest.Tier != PluginTier.Web || !IsRunnablePlugin(descriptor)) return false;
            if (!_pluginRuntimeReady || !_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return false;
            if (!_pluginTierPolicy.CanRun(manifest.Tier, descriptor.Source)) return false;

            if (_webPlugins.TryGetValue(manifest.Id, out var existing))
            {
                if (existing.IsActive && existing.ContentHash == descriptor.ContentHash) return true;
                if (!existing.IsActive) return await WaitForPluginActivationAsync(existing);
                UnloadWebPlugin(manifest.Id, "files changed");
            }

            var code = await ReadPluginEntryAsync(descriptor);
            if (code == null)
            {
                RecordPluginFault(manifest.Id, "load");
                return false;
            }
            var granted = GrantedPluginPermissions(descriptor);
            var payload = PluginRuntimeCoordinator.BuildLoadPayload(descriptor, code, granted);
            if (payload == null)
            {
                _logger.LogWarning($"Plugin {manifest.Id}: load payload could not be built");
                return false;
            }

            var instance = new WebPluginInstance(manifest.Id, descriptor.ContentHash, granted);
            _webPlugins[manifest.Id] = instance;
            if (!await ExecutePluginScriptAsync($"window.mddPlugins && window.mddPlugins.load({payload})"))
            {
                _webPlugins.Remove(manifest.Id);
                return false;
            }
            return await WaitForPluginActivationAsync(instance);
        }

        private async Task<bool> WaitForPluginActivationAsync(WebPluginInstance instance)
        {
            var timeout = Task.Delay(PluginRuntimeCoordinator.ActivationTimeoutMs + PluginRuntimeCoordinator.HostGraceMs);
            var done = await Task.WhenAny(instance.Activation.Task, timeout);
            if (done == instance.Activation.Task) return instance.Activation.Task.Result;
            if (_webPlugins.TryGetValue(instance.PluginId, out var current) && current == instance && !instance.IsActive)
            {
                _logger.LogWarning($"Plugin {instance.PluginId} didn't activate in time");
                UnloadWebPlugin(instance.PluginId, "activation timeout");
                RecordPluginFault(instance.PluginId, "timeout");
            }
            return false;
        }

        /// <summary>Reads the web entry (validated path inside the plugin folder, ≤ 2 MB, UTF-8) off the UI thread.</summary>
        private async Task<string?> ReadPluginEntryAsync(PluginDescriptor descriptor)
        {
            var entry = descriptor.Manifest?.Entry;
            if (string.IsNullOrEmpty(entry) || !PluginIdRules.TryNormalizeRelativePath(entry, out var segments)) return null;
            try
            {
                var path = PluginPaths.Combine(descriptor.FolderPath, segments);
                if (!PluginPaths.IsInside(descriptor.FolderPath, path)) return null;
                return await Task.Run(() =>
                {
                    var files = PhysicalPluginFileSystem.Instance;
                    if (!files.FileExists(path) || files.IsReparsePoint(path)) return null;
                    var length = files.GetLength(path);
                    if (length < 0 || length > PluginManifestParser.MaxWebEntryBytes) return null;
                    return File.ReadAllText(path, System.Text.Encoding.UTF8);
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Plugin entry unreadable ({descriptor.Manifest?.Id}): {ex.Message}");
                return null;
            }
        }

        /// <summary>Removes the plugin's iframe/worker from the page and fails its pending calls.</summary>
        private void UnloadWebPlugin(string pluginId, string reason)
        {
            DropWebPluginInstance(pluginId);
            _logger.LogInformation($"Plugin {pluginId} unloaded ({reason})");
            _ = ExecutePluginScriptAsync($"window.mddPlugins && window.mddPlugins.unload({JsonSerializer.Serialize(pluginId)})");
        }

        private void DropWebPluginInstance(string pluginId)
        {
            if (_webPlugins.Remove(pluginId, out var instance)) instance.Activation.TrySetResult(false);
            foreach (var completion in _pluginCoordinator.CancelAll(pluginId)) CompletePluginCall(completion);
        }

        private async Task<bool> ExecutePluginScriptAsync(string script)
        {
            try
            {
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return false;
                await PreviewBrowser.ExecuteScriptAsync(script);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Plugin script call failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>Calls a page function returning JSON (<c>getDiagramSvgAt</c>, <c>getDiagramLayoutAt</c>); null when unavailable.</summary>
        private async Task<JsonNode?> EvaluatePageJsonAsync(string expression)
        {
            try
            {
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return null;
                var raw = await PreviewBrowser.ExecuteScriptAsync(expression);
                if (string.IsNullOrEmpty(raw) || raw == "null" || raw.Length > PluginRuntimeCoordinator.MaxIoBytes) return null;
                return JsonNode.Parse(raw);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Page evaluation failed: {ex.Message}");
                return null;
            }
        }

        #endregion

        #region Contribution calls (web + sidecar)

        /// <summary>
        /// Runs one contribution and awaits the validated completion (web: <c>mddPlugins.invoke</c>, activating first;
        /// sidecar: JSON-RPC). Null when the plugin can't run right now (unknown, disabled, suspended, runtime not ready).
        /// </summary>
        internal async Task<PluginCallCompletion?> InvokePluginAsync(string pluginId, PluginCallKind kind, string contributionId, object? context)
        {
            try
            {
                var descriptor = FindPluginDescriptor(pluginId);
                var manifest = descriptor?.Manifest;
                if (descriptor == null || manifest == null || !IsRunnablePlugin(descriptor)) return null;
                if (!IsDeclaredContribution(manifest, kind, contributionId)) return null;
                if (_pluginCoordinator.IsSuspended(pluginId)) return null;

                var contextNode = context switch
                {
                    null => new JsonObject(),
                    JsonObject obj => obj,
                    _ => JsonSerializer.SerializeToNode(context) as JsonObject ?? new JsonObject()
                };
                var granted = GrantedPluginPermissions(descriptor);
                CompletePluginContext(kind, contextNode, granted);

                return manifest.Tier == PluginTier.Sidecar
                    ? await InvokeSidecarContributionAsync(descriptor, kind, contributionId, contextNode, granted)
                    : await InvokeWebContributionAsync(descriptor, kind, contributionId, contextNode);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Plugin call {pluginId}/{contributionId} failed: {ex.Message}");
                return null;
            }
        }

        private static bool IsDeclaredContribution(PluginManifest manifest, PluginCallKind kind, string contributionId)
        {
            var contributionKind = kind switch
            {
                PluginCallKind.Import => PluginContributionKind.Importer,
                PluginCallKind.Export => PluginContributionKind.Exporter,
                PluginCallKind.Lint => PluginContributionKind.Linter,
                PluginCallKind.Command => PluginContributionKind.Command,
                _ => PluginContributionKind.Overlay
            };
            return manifest.Contributes.IdsOf(contributionKind).Contains(contributionId, StringComparer.Ordinal);
        }

        /// <summary>Fills the host-owned parts of a call context: diagram info (only with document.read), theme, docId.</summary>
        private void CompletePluginContext(PluginCallKind kind, JsonObject context, IReadOnlyList<string> granted)
        {
            var canRead = granted.Contains(PluginPermissionCatalog.DocumentRead, StringComparer.Ordinal);
            switch (kind)
            {
                case PluginCallKind.Export:
                case PluginCallKind.Lint:
                case PluginCallKind.Overlay:
                    if (context["diagram"] is not JsonObject)
                    {
                        var index = context["diagramIndex"] is JsonValue v && v.TryGetValue<int>(out var i) ? i : PluginActiveDiagramIndex();
                        context["diagramIndex"] = index;
                        context["diagram"] = BuildPluginDiagramInfo(index, canRead);
                    }
                    if (kind == PluginCallKind.Export) context["isDark"] = _isDarkTheme;
                    break;
                case PluginCallKind.Command:
                    context["docId"] = ActivePluginDocId();
                    var active = PluginActiveDiagramIndex();
                    context["activeDiagram"] = ActiveDocumentHasDiagram() ? BuildPluginDiagramInfo(active, canRead) : null;
                    break;
            }
        }

        private async Task<PluginCallCompletion?> InvokeWebContributionAsync(PluginDescriptor descriptor, PluginCallKind kind, string contributionId, JsonObject context)
        {
            var pluginId = descriptor.Manifest!.Id;
            if (!await EnsureWebPluginActiveAsync(descriptor)) return null;

            var start = _pluginCoordinator.BeginCall(pluginId, kind, contributionId, context.ToJsonString());
            if (!start.Started || start.Call == null)
            {
                _logger.LogDebug($"Plugin call refused ({start.Refusal}): {start.Message}");
                return null;
            }
            var call = start.Call;
            var payload = PluginRuntimeCoordinator.BuildInvokePayload(call, context.ToJsonString());
            if (payload == null)
            {
                AbandonPluginCall(call);
                return null;
            }

            var waiter = new TaskCompletionSource<PluginCallCompletion>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pluginCallWaiters[call.CallId] = waiter;
            if (!await ExecutePluginScriptAsync($"window.mddPlugins && window.mddPlugins.invoke({payload})"))
            {
                _pluginCallWaiters.Remove(call.CallId);
                AbandonPluginCall(call);
                return null;
            }
            try
            {
                // The watchdog expires the call at its deadline (page timeout + grace), so this always ends
                return await waiter.Task;
            }
            catch (TaskCanceledException)
            {
                return new PluginCallCompletion(call, false, PluginHostErrorCodes.Cancelled, "The plugin was stopped.", Array.Empty<string>());
            }
        }

        /// <summary>Removes one outstanding call (the page never received it) without affecting other calls.</summary>
        private void AbandonPluginCall(PluginCall call) =>
            _pluginCoordinator.Complete(new PluginResultMessage(call.CallId, call.PluginId, false, null,
                new PluginError(PluginHostErrorCodes.Cancelled, "The call couldn't be sent.")));

        private async Task<PluginCallCompletion?> InvokeSidecarContributionAsync(PluginDescriptor descriptor, PluginCallKind kind, string contributionId,
            JsonObject context, IReadOnlyList<string> granted)
        {
            var host = _sidecarHost;
            var pluginId = descriptor.Manifest!.Id;
            if (host == null || !host.IsEnabled || !_pluginTierPolicy.CanRun(PluginTier.Sidecar, descriptor.Source)) return null;

            if (_pluginCoordinator.IsSuspended(pluginId)) return null;
            // Sidecars enforce their own request timeouts (manifest requestTimeoutMs), so the call is registered with
            // the coordinator only when the answer is in (result validation); the clipboard token is issued up front.
            var invocationId = kind == PluginCallKind.Command ? _pluginCoordinator.BeginInvocation(pluginId) : null;

            var parameters = new JsonObject { ["id"] = contributionId };
            string method;
            switch (kind)
            {
                case PluginCallKind.Import:
                    method = "importer/import";
                    foreach (var key in new[] { "fileName", "extension", "text", "bytesBase64" })
                    {
                        if (context[key] != null) parameters[key] = context[key]!.DeepClone();
                    }
                    break;
                case PluginCallKind.Export:
                    method = "exporter/export";
                    var index = context["diagramIndex"]?.GetValue<int>() ?? 0;
                    parameters["diagram"] = context["diagram"]?.DeepClone();
                    var svg = await EvaluatePageJsonAsync($"window.getDiagramSvgAt ? window.getDiagramSvgAt({index}) : null");
                    parameters["svg"] = svg is JsonValue s && s.TryGetValue<string>(out var svgText) ? svgText : string.Empty;
                    parameters["layout"] = await EvaluatePageJsonAsync($"window.getDiagramLayoutAt ? window.getDiagramLayoutAt({index}) : null");
                    break;
                case PluginCallKind.Lint:
                    method = "linter/lint";
                    parameters["diagram"] = context["diagram"]?.DeepClone();
                    break;
                case PluginCallKind.Command:
                    method = "command/run";
                    parameters["invocationId"] = invocationId;
                    parameters["docId"] = context["docId"]?.DeepClone();
                    parameters["activeDiagram"] = context["activeDiagram"]?.DeepClone();
                    break;
                default:
                    return null;
            }

            var result = await host.InvokeAsync(descriptor, method, parameters, granted);
            var start = _pluginCoordinator.BeginCall(pluginId, kind, contributionId);
            if (!start.Started || start.Call == null) return null;
            var call = start.Call;
            if (call.InvocationId != null) _pluginCoordinator.EndInvocation(call.InvocationId); // the up-front token stays valid
            var message = result.IsSuccess
                ? new PluginResultMessage(call.CallId, pluginId, true, result.Result, null)
                : new PluginResultMessage(call.CallId, pluginId, false, null, new PluginError(result.Error!.Code, result.Error.Message));
            return _pluginCoordinator.Complete(message)
                   ?? new PluginCallCompletion(call, false, PluginHostErrorCodes.HostError, "The plugin's answer couldn't be read.", Array.Empty<string>());
        }

        private void SidecarHost_Faulted(object? sender, SidecarFaultEventArgs e)
        {
            // Raised on a thread-pool thread
            DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    _logger.LogWarning($"Sidecar {e.PluginId} fault: {e.Code}");
                    RecordPluginFault(e.PluginId, e.Code);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug($"Sidecar fault handling: {ex.Message}");
                }
            });
        }

        #endregion

        #region Host requests (Tier 1 pluginHostRequest and Tier 2 host/* share the executor)

        private async Task OnPluginHostRequestAsync(PluginHostRequestMessage? request)
        {
            if (request == null) return;
            try
            {
                // Top-level plugin code may already call the host while the plugin is still activating
                if (!_webPlugins.TryGetValue(request.PluginId, out var instance)) return;
                var descriptor = FindPluginDescriptor(request.PluginId);
                if (descriptor == null) return;
                if (!_pluginCoordinator.BeginHostRequest(request.PluginId, request.RequestId, request.Method))
                {
                    _logger.LogDebug($"Duplicate or malformed host request from {request.PluginId}");
                    return;
                }

                PluginHostOutcome outcome;
                try
                {
                    outcome = await ExecutePluginHostRequestAsync(descriptor, instance.Granted, request.Method, request.Params, request.InvocationId);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning($"Plugin host request {request.Method} failed: {ex.Message}");
                    outcome = PluginHostOutcome.Fail(PluginHostErrorCodes.HostError, "The app couldn't complete the request.");
                }

                if (!_pluginCoordinator.EndHostRequest(request.PluginId, request.RequestId)) return; // expired or unloaded meanwhile
                var reply = PluginRuntimeCoordinator.BuildReplyPayload(request.RequestId, request.PluginId, outcome.Ok,
                    outcome.Ok ? outcome.ResultJson : null, outcome.ErrorCode, outcome.Message);
                await ExecutePluginScriptAsync($"window.mddPlugins && window.mddPlugins.reply({reply})");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Plugin host request handling failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Validates (<see cref="PluginHostRequestValidator"/>, permissions re-checked here, never trusting the renderer)
        /// and runs one host request on the UI thread.
        /// </summary>
        private async Task<PluginHostOutcome> ExecutePluginHostRequestAsync(PluginDescriptor descriptor, IReadOnlyList<string> granted,
            string method, JsonElement parameters, string? invocationId)
        {
            var manifest = descriptor.Manifest!;
            var context = _pluginCoordinator.CreateRequestContext(manifest.Id, granted, ActivePluginDocId(), invocationId,
                GetPluginDiagramSource, PluginHostRequestValidator.DefaultServices);
            var validation = PluginHostRequestValidator.Validate(method, parameters, context);
            if (!validation.IsValid || validation.Request == null)
            {
                return PluginHostOutcome.Fail(validation.ErrorCode ?? PluginHostErrorCodes.InvalidParams, validation.ErrorMessage ?? "Invalid request.");
            }

            var name = PluginDisplayName(descriptor);
            switch (validation.Request)
            {
                case PluginNotifyRequest notify:
                    ShowToast($"{name}: {notify.Message}");
                    return PluginHostOutcome.Success();

                case PluginGetActiveDocumentRequest:
                    return BuildActiveDocumentOutcome();

                case PluginReplaceDiagramRequest replace:
                    return ApplyPluginReplaceDiagram(name, replace);

                case PluginInsertDiagramRequest insert:
                    return ApplyPluginInsertDiagram(name, insert);

                case PluginOpenNewDocumentRequest open:
                    await OpenSourceInNewTabAsync(open.Source, ContentType.Mermaid, $"Opened by {name} ({open.FileName}). Save to keep it.");
                    return PluginHostOutcome.Success();

                case PluginClipboardWriteRequest clip:
                    if (!_pluginCoordinator.IsLiveInvocation(manifest.Id, clip.InvocationId))
                    {
                        return PluginHostOutcome.Fail(PluginHostErrorCodes.NotAllowed, "Copying is only allowed while one of the plugin's commands runs.");
                    }
                    return await _clipboardService.CopyTextToClipboardAsync(clip.Text)
                        ? PluginHostOutcome.Success()
                        : PluginHostOutcome.Fail(PluginHostErrorCodes.HostError, "The clipboard is busy. Try again.");

                case PluginStorageGetRequest get:
                    return StorageOutcome(_pluginStorage?.Get(manifest.Id, get.Key));
                case PluginStorageSetRequest set:
                    return StorageOutcome(_pluginStorage?.Set(manifest.Id, set.Key, set.ValueJson));
                case PluginStorageDeleteRequest delete:
                    return StorageOutcome(_pluginStorage?.Delete(manifest.Id, delete.Key));

                case PluginHostInvokeRequest invoke:
                    return InvokePluginHostService(invoke);

                case PluginThemeRegisterRequest theme:
                    return RegisterPluginTheme(descriptor, theme);

                case PluginIconPackRegisterRequest pack:
                    return await RegisterPluginIconPackAsync(descriptor, pack);

                default:
                    return PluginHostOutcome.Fail(PluginHostErrorCodes.UnknownMethod, "Unknown method.");
            }
        }

        private static PluginHostOutcome StorageOutcome(PluginStorageResult? result)
        {
            if (result == null) return PluginHostOutcome.Fail(PluginHostErrorCodes.HostError, "Plugin storage isn't available.");
            return result.Ok
                ? PluginHostOutcome.Success(result.ValueJson)
                : PluginHostOutcome.Fail(result.ErrorCode ?? PluginHostErrorCodes.HostError, result.ErrorMessage ?? "Storage failed.");
        }

        private PluginHostOutcome InvokePluginHostService(PluginHostInvokeRequest invoke)
        {
            var isPlantUml = string.Equals(invoke.Service, PlantUmlHostService.ServiceName, StringComparison.Ordinal);
            if (!isPlantUml && !string.Equals(invoke.Service, DrawioHostService.ServiceName, StringComparison.Ordinal))
            {
                return PluginHostOutcome.Fail(PluginHostErrorCodes.UnknownService, $"Unknown service '{invoke.Service}'.");
            }
            JsonElement parameters;
            try
            {
                using var document = JsonDocument.Parse(string.IsNullOrEmpty(invoke.ParamsJson) ? "{}" : invoke.ParamsJson);
                parameters = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                return PluginHostOutcome.Fail(PluginHostErrorCodes.InvalidParams, "The service parameters aren't valid JSON.");
            }

            if (isPlantUml)
            {
                // v2.0 C4: the plantuml branch (MainWindow.PlantUml.cs); the drawio branch below is unchanged
                PluginHostServiceResponse? plantUml = null;
                InvokePlantUmlHostService(invoke.ServiceMethod, parameters, ref plantUml);
                if (plantUml == null) return PluginHostOutcome.Fail(PluginHostErrorCodes.UnknownService, "The PlantUML service isn't available.");
                return plantUml.Ok
                    ? PluginHostOutcome.Success(plantUml.Result?.ToJsonString() ?? "null")
                    : PluginHostOutcome.Fail(plantUml.ErrorCode ?? PluginHostErrorCodes.HostError, plantUml.Message ?? "The PlantUML service failed.");
            }

            DrawioHostResponse? response = null;
            InvokeDrawioHostService(invoke.ServiceMethod, parameters, ref response);
            if (response == null) return PluginHostOutcome.Fail(PluginHostErrorCodes.UnknownService, "The draw.io service isn't available.");
            return response.Ok
                ? PluginHostOutcome.Success(response.Result?.ToJsonString() ?? "null")
                : PluginHostOutcome.Fail(response.ErrorCode ?? PluginHostErrorCodes.HostError, response.Message ?? "The draw.io service failed.");
        }

        private PluginHostOutcome RegisterPluginTheme(PluginDescriptor descriptor, PluginThemeRegisterRequest theme)
        {
            var pluginId = descriptor.Manifest!.Id;
            var presetId = PluginIdRules.ThemePresetId(pluginId, theme.ThemeId);
            if (!ThemePresetJson.TryReadPluginTheme(theme.ThemeJson, presetId, $"{theme.ThemeId} ({PluginDisplayName(descriptor)})", out var preset, out var error))
            {
                return PluginHostOutcome.Fail(PluginHostErrorCodes.InvalidParams, error);
            }
            if (!_pluginDynamicThemes.TryGetValue(pluginId, out var themes)) _pluginDynamicThemes[pluginId] = themes = new Dictionary<string, ThemePreset>(StringComparer.Ordinal);
            themes[presetId] = preset;
            ApplyPluginThemes();
            return PluginHostOutcome.Success();
        }

        /// <summary>Icons from code go through the same loader as folder packs (sanitized per icon), from the plugin's temp folder.</summary>
        private async Task<PluginHostOutcome> RegisterPluginIconPackAsync(PluginDescriptor descriptor, PluginIconPackRegisterRequest pack)
        {
            var pluginId = descriptor.Manifest!.Id;
            var temp = _pluginStorage?.GetTempFolder(pluginId);
            var packSlug = LocalIconPackLoaderService.Slugify(pack.PackId, 32);
            if (temp == null || packSlug == null) return PluginHostOutcome.Fail(PluginHostErrorCodes.InvalidParams, "Invalid icon pack id.");
            var folder = Path.Combine(temp, "icon-packs", packSlug);
            var packId = PluginIdRules.IconPackId(pluginId, pack.PackId);
            var displayName = $"{pack.Label} ({PluginDisplayName(descriptor)})";
            try
            {
                var result = await Task.Run(() =>
                {
                    if (Directory.Exists(folder)) Directory.Delete(folder, true);
                    Directory.CreateDirectory(folder);
                    foreach (var icon in pack.Icons)
                    {
                        var iconName = LocalIconPackLoaderService.Slugify(icon.Name);
                        if (iconName == null) continue;
                        File.WriteAllText(Path.Combine(folder, iconName + ".svg"), icon.Svg);
                    }
                    return IconPackLoader.LoadFolder(folder);
                });
                if (!result.Success || result.Pack == null) return PluginHostOutcome.Fail(PluginHostErrorCodes.InvalidParams, result.Error ?? "No usable icons.");
                if (!IconCatalog.AddOrReplacePluginPack(RetagIconPack(result.Pack, packId, displayName)))
                {
                    return PluginHostOutcome.Fail(PluginHostErrorCodes.HostError, "The icon pack couldn't be added.");
                }
                _pluginIconPackIds.Add(packId);
                return PluginHostOutcome.Success($"{{\"packId\":{JsonSerializer.Serialize(packId)},\"icons\":{result.Pack.Icons.Count}}}");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Plugin icon pack from {pluginId} failed: {ex.Message}");
                return PluginHostOutcome.Fail(PluginHostErrorCodes.HostError, "The icon pack couldn't be added.");
            }
        }

        #endregion

        #region Document access for plugins (active tab only, one undoable SourceEdit per write)

        /// <summary>The docId plugins see: the active tab's id.</summary>
        private string? ActivePluginDocId() => _tabService.ActiveTab?.Id.ToString("D");

        private string PluginActiveEditorText() => string.Join("\n", CodeEditor.Lines);

        private int PluginActiveDiagramIndex()
        {
            try
            {
                var text = PluginActiveEditorText();
                var blocks = MermaidElementLocator.EnumerateBlocks(text, IsActiveDocumentMarkdown());
                if (blocks.Count == 0) return 0;
                var caretLine = System.Math.Max(0, CodeEditor.CurrentLineIndex) + 1;
                var containing = blocks.LastOrDefault(b => (b.IsMarkdownFence ? b.FenceLine : b.ContentStartLine) <= caretLine);
                return containing?.Index ?? 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <summary>True when the active tab has at least one Mermaid diagram (<c>when: "diagram"</c>).</summary>
        internal bool ActiveDocumentHasDiagram()
        {
            try
            {
                return _tabService.ActiveTab != null && MermaidElementLocator.EnumerateBlocks(PluginActiveEditorText(), IsActiveDocumentMarkdown()).Count > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Validator seam: the current source of diagram <paramref name="index"/> of <paramref name="docId"/> (active tab only).</summary>
        private string? GetPluginDiagramSource(string docId, int index)
        {
            if (!string.Equals(docId, ActivePluginDocId(), StringComparison.Ordinal)) return null;
            var lines = CodeEditor.Lines.ToList();
            var blocks = MermaidElementLocator.EnumerateBlocks(string.Join("\n", lines), IsActiveDocumentMarkdown());
            return index >= 0 && index < blocks.Count ? GetBlockSource(lines, blocks[index]) : null;
        }

        private JsonObject? BuildPluginDiagramInfo(int index, bool includeSource)
        {
            var lines = CodeEditor.Lines.ToList();
            var blocks = MermaidElementLocator.EnumerateBlocks(string.Join("\n", lines), IsActiveDocumentMarkdown());
            if (index < 0 || index >= blocks.Count) return null;
            var block = blocks[index];
            return new JsonObject
            {
                ["index"] = block.Index,
                ["type"] = block.Type,
                ["source"] = includeSource ? GetBlockSource(lines, block) : string.Empty
            };
        }

        private PluginHostOutcome BuildActiveDocumentOutcome()
        {
            var tab = _tabService.ActiveTab;
            if (tab == null) return PluginHostOutcome.Fail(PluginHostErrorCodes.NotAllowed, "No document is open.");
            var lines = CodeEditor.Lines.ToList();
            var text = string.Join("\n", lines);
            if (text.Length > PluginHostRequestValidator.MaxTextLength) return PluginHostOutcome.Fail(PluginHostErrorCodes.TooLarge, "The document is larger than 2 MB.");
            var isMarkdown = IsActiveDocumentMarkdown();
            var diagrams = new JsonArray();
            foreach (var block in MermaidElementLocator.EnumerateBlocks(text, isMarkdown))
            {
                diagrams.Add(new JsonObject { ["index"] = block.Index, ["type"] = block.Type, ["source"] = GetBlockSource(lines, block) });
            }
            var document = new JsonObject
            {
                ["docId"] = tab.Id.ToString("D"),
                ["fileName"] = tab.FileName,
                ["isMarkdown"] = isMarkdown,
                ["text"] = text,
                ["diagrams"] = diagrams
            };
            return PluginHostOutcome.Success(document.ToJsonString());
        }

        private static string PluginEditResultJson(bool applied, string message) =>
            new JsonObject { ["applied"] = applied, ["message"] = message }.ToJsonString();

        /// <summary><c>document.replaceDiagram</c>: active tab, source must still equal <c>expectedSource</c>, one undo step.</summary>
        private PluginHostOutcome ApplyPluginReplaceDiagram(string pluginName, PluginReplaceDiagramRequest request)
        {
            if (!string.Equals(request.DocId, ActivePluginDocId(), StringComparison.Ordinal))
            {
                return PluginHostOutcome.Fail(PluginHostErrorCodes.Stale, "The document isn't active anymore.");
            }
            var lines = CodeEditor.Lines.ToList();
            var blocks = MermaidElementLocator.EnumerateBlocks(string.Join("\n", lines), IsActiveDocumentMarkdown());
            if (request.DiagramIndex < 0 || request.DiagramIndex >= blocks.Count)
            {
                return PluginHostOutcome.Fail(PluginHostErrorCodes.Stale, "The diagram changed. Try again.");
            }
            var block = blocks[request.DiagramIndex];
            var expected = NormalizePluginNewlines(request.ExpectedSource);
            if (!string.Equals(GetBlockSource(lines, block), expected, StringComparison.Ordinal))
            {
                return PluginHostOutcome.Fail(PluginHostErrorCodes.Stale, "The diagram changed. Try again.");
            }
            var start = block.ContentStartLine;
            var count = block.ContentEndLine >= block.ContentStartLine ? block.ContentEndLine - block.ContentStartLine + 1 : 0;
            var edit = new SourceEdit(start, count, NormalizePluginNewlines(request.NewSource).Split('\n'), lines.Skip(start - 1).Take(count).ToList());
            if (!MermaidSourceEditService.MatchesExpected(lines, edit) || !TryApplySourceEdit(edit, out var error))
            {
                return PluginHostOutcome.Fail(PluginHostErrorCodes.Stale, "The diagram changed. Try again.");
            }
            var message = $"Updated by {pluginName} — Ctrl+Z to undo";
            ShowStatusNote(message, TimeSpan.FromSeconds(6));
            _logger.LogInformation($"Plugin edit applied to diagram {request.DiagramIndex}");
            return PluginHostOutcome.Success(PluginEditResultJson(true, message));
        }

        /// <summary><c>document.insertDiagram</c>: MermaidInsertionPlanner at the caret or the end, one undo step.</summary>
        private PluginHostOutcome ApplyPluginInsertDiagram(string pluginName, PluginInsertDiagramRequest request)
        {
            if (!string.Equals(request.DocId, ActivePluginDocId(), StringComparison.Ordinal))
            {
                return PluginHostOutcome.Fail(PluginHostErrorCodes.Stale, "The document isn't active anymore.");
            }
            var lines = CodeEditor.Lines.ToList();
            var text = string.Join("\n", lines);
            int caretLine, caretColumn;
            if (request.At == PluginInsertPosition.End)
            {
                caretLine = System.Math.Max(1, lines.Count);
                caretColumn = (lines.Count == 0 ? 0 : lines[^1].Length) + 1;
            }
            else
            {
                caretLine = (CodeEditor.CursorPosition?.LineNumber ?? System.Math.Max(0, CodeEditor.CurrentLineIndex)) + 1;
                caretColumn = (CodeEditor.CursorPosition?.CharacterPosition ?? 0) + 1;
            }
            var plan = MermaidInsertionPlanner.PlanInsert(text, IsActiveDocumentMarkdown(), caretLine, caretColumn, NormalizePluginNewlines(request.Source), true);
            if (!plan.Success || plan.Edit == null)
            {
                return PluginHostOutcome.Success(PluginEditResultJson(false, plan.Error ?? "The diagram couldn't be inserted here."));
            }
            if (!MermaidSourceEditService.MatchesExpected(lines, plan.Edit) || !TryApplySourceEdit(plan.Edit, out var error))
            {
                return PluginHostOutcome.Fail(PluginHostErrorCodes.Stale, "The document changed. Try again.");
            }
            var message = $"Inserted by {pluginName} — Ctrl+Z to undo";
            RevealSourceLine(plan.CaretLineAfter);
            ShowStatusNote(message, TimeSpan.FromSeconds(6));
            return PluginHostOutcome.Success(PluginEditResultJson(true, message));
        }

        private static string NormalizePluginNewlines(string? text) => (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');

        #endregion

        #region Tier 2 sidecar services (ISidecarHostServices behind SidecarPermissionMediator)

        private SidecarPluginContext? ResolveSidecarContext(string pluginId)
        {
            var descriptor = FindPluginDescriptor(pluginId);
            if (descriptor?.Manifest == null || descriptor.Manifest.Tier != PluginTier.Sidecar) return null;
            return new SidecarPluginContext(descriptor, GrantedPluginPermissions(descriptor));
        }

        /// <summary>Runs <paramref name="work"/> on the UI thread (sidecar requests arrive on the thread pool).</summary>
        private Task<T> RunOnPluginUiThreadAsync<T>(Func<Task<T>> work)
        {
            if (DispatcherQueue.HasThreadAccess) return work();
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var queued = DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    tcs.TrySetResult(await work());
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            if (!queued) tcs.TrySetException(new InvalidOperationException("The window is closing."));
            return tcs.Task;
        }

        private static int SidecarErrorCode(string? code) => code switch
        {
            PluginHostErrorCodes.PermissionDenied => -32001,
            PluginHostErrorCodes.TooLarge => -32002,
            PluginHostErrorCodes.Stale => -32003,
            PluginHostErrorCodes.NotAllowed => -32004,
            PluginHostErrorCodes.RateLimited => -32005,
            PluginHostErrorCodes.InvalidParams => -32602,
            PluginHostErrorCodes.UnknownMethod => -32601,
            _ => -32603
        };

        /// <summary>Shows the consent InfoBar and waits for Allow / Deny (closing = deny). One request at a time.</summary>
        private async Task<bool> RequestPluginConsentAsync(string title, string message, string allowText, CancellationToken cancellationToken)
        {
            var acquired = false;
            try
            {
                await _pluginConsentGate.WaitAsync(cancellationToken);
                acquired = true;
                return await RunOnPluginUiThreadAsync(async () =>
                {
                    var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _pluginConsentTcs = tcs;
                    using var registration = cancellationToken.Register(() => tcs.TrySetResult(false));
                    PluginConsentInfoBar.Title = title;
                    PluginConsentInfoBar.Message = message;
                    PluginConsentAllowButton.Content = allowText;
                    PluginConsentInfoBar.IsOpen = true;
                    var allowed = await tcs.Task;
                    _pluginConsentTcs = null;
                    PluginConsentInfoBar.IsOpen = false;
                    _logger.LogInformation($"Plugin consent '{title}': {(allowed ? "allowed" : "denied")}");
                    return allowed;
                });
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Plugin consent request failed: {ex.Message}");
                return false;
            }
            finally
            {
                if (acquired) _pluginConsentGate.Release();
            }
        }

        private void PluginConsentAllow_Click(object sender, RoutedEventArgs e) => _pluginConsentTcs?.TrySetResult(true);

        private void PluginConsentDeny_Click(object sender, RoutedEventArgs e) => _pluginConsentTcs?.TrySetResult(false);

        private void PluginConsentInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args) => _pluginConsentTcs?.TrySetResult(false);

        /// <summary>What the app provides to sidecars after SidecarPermissionMediator's checks (spec §3.7.2).</summary>
        private sealed class SidecarHostServicesAdapter : ISidecarHostServices
        {
            private readonly MainWindow _window;

            public SidecarHostServicesAdapter(MainWindow window) => _window = window;

            public string? WorkspaceFolder => _window._workspaceRoot;

            public bool IsOpenWithUnsavedChanges(string fullPath)
            {
                try
                {
                    return _window._tabService.Tabs.Any(t => t.IsDirty && !string.IsNullOrEmpty(t.FilePath) && PluginPaths.AreSame(t.FilePath, fullPath));
                }
                catch (Exception)
                {
                    return true; // unknown → refuse the overwrite
                }
            }

            public Task<bool> ConfirmWorkspaceWriteAsync(string pluginName, string displayPath, long sizeBytes, CancellationToken cancellationToken)
            {
                var size = sizeBytes < 1024 ? $"{sizeBytes} bytes" : $"{System.Math.Max(1, sizeBytes / 1024)} KB";
                return _window.RequestPluginConsentAsync("Plugin file write", $"{pluginName} wants to write {displayPath} ({size}).", "Allow", cancellationToken);
            }

            public Task<SidecarHostReply> HandleDocumentRequestAsync(string pluginId, string method, JsonElement? parameters, CancellationToken cancellationToken)
            {
                return _window.RunOnPluginUiThreadAsync(async () =>
                {
                    var descriptor = _window.FindPluginDescriptor(pluginId);
                    if (descriptor?.Manifest == null) return SidecarHostReply.Fail(-32004, "The plugin isn't running.");
                    var mapped = method switch
                    {
                        "host/getActiveDocument" => PluginHostMethods.DocumentGetActive,
                        "host/replaceDiagram" => PluginHostMethods.DocumentReplaceDiagram,
                        "host/insertDiagram" => PluginHostMethods.DocumentInsertDiagram,
                        "host/openNewDocument" => PluginHostMethods.DocumentOpenNew,
                        _ => null
                    };
                    if (mapped == null) return SidecarHostReply.Fail(-32601, "Method not found.");
                    JsonElement args;
                    if (parameters is { } given) args = given;
                    else
                    {
                        using var empty = JsonDocument.Parse("{}");
                        args = empty.RootElement.Clone();
                    }
                    var outcome = await _window.ExecutePluginHostRequestAsync(descriptor, _window.GrantedPluginPermissions(descriptor), mapped, args, null);
                    if (!outcome.Ok) return SidecarHostReply.Fail(SidecarErrorCode(outcome.ErrorCode), outcome.Message ?? "The request failed.");
                    using var document = JsonDocument.Parse(outcome.ResultJson ?? "null");
                    return new SidecarHostReply(document.RootElement.Clone(), null);
                });
            }

            public bool IsLiveInvocation(string pluginId, string invocationId) => _window._pluginCoordinator.IsLiveInvocation(pluginId, invocationId);

            public Task<bool> CopyTextAsync(string text, CancellationToken cancellationToken) =>
                _window.RunOnPluginUiThreadAsync(() => _window._clipboardService.CopyTextToClipboardAsync(text));

            public void Notify(string pluginId, string pluginName, string level, string message)
            {
                _window.DispatcherQueue.TryEnqueue(() =>
                {
                    try
                    {
                        _window.ShowToast($"{pluginName}: {message}");
                    }
                    catch (Exception ex)
                    {
                        _window._logger.LogDebug($"Sidecar notify failed: {ex.Message}");
                    }
                });
            }

            public void Log(string pluginId, string level, string message) =>
                _window._logger.LogInformation($"[sidecar {pluginId}] {level}: {message}");

            public Task<bool> ApproveSecretAsync(string pluginId, string pluginName, string secretLabel, CancellationToken cancellationToken) =>
                _window.RequestPluginConsentAsync("Plugin secret", $"Allow {pluginName} to use '{secretLabel}'?", "Allow for this session", cancellationToken);

            public string? GetSecret(string pluginId, string secretName) => _window._pluginSecretStore?.GetSecret(pluginId, secretName);

            public Task<SidecarHttpResponse> FetchAsync(SidecarHttpRequest request, CancellationToken cancellationToken)
            {
                var fetcher = _window._sidecarHttpFetcher ?? throw new SidecarHttpException(-32603, "The app is closing.");
                return fetcher.FetchAsync(request, cancellationToken);
            }
        }

        #endregion

        #region API for menus, Command Palette and draw.io flows (MainWindow.CommandPalette.cs / MainWindow.Drawio.cs)

        /// <summary>The registry (Enabled + Faulted plugins); null until InitializePlugins() ran.</summary>
        internal PluginRegistry? PluginRegistryOrNull => _pluginsInitialized ? _pluginRegistry : null;

        /// <summary>Runs a plugin command by key <c>pluginId/commandId</c> (invocation token; errors as toast).</summary>
        internal async Task RunPluginCommandAsync(string commandKey)
        {
            try
            {
                var command = _pluginRegistry.FindCommand(commandKey);
                if (command == null)
                {
                    ShowToast("That plugin command isn't available.");
                    return;
                }
                var bridgeActive = false;
                QueryDrawioBridgeActive(ref bridgeActive);
                if (!PluginRegistry.IsAvailable(command.Contribution.When, ActiveDocumentHasDiagram(), bridgeActive))
                {
                    ShowToast(command.Contribution.When == PluginCommandWhen.BridgeActive
                        ? "Open the diagram in draw.io first."
                        : "Open a document with a diagram first.");
                    return;
                }
                var completion = await InvokePluginAsync(command.PluginId, PluginCallKind.Command, command.Contribution.Id, new JsonObject());
                if (completion == null)
                {
                    ShowToast($"{command.PluginName} isn't available right now. Check Plugins (Ctrl+Shift+X).");
                }
                else if (!completion.Ok && completion.ErrorCode != PluginHostErrorCodes.Cancelled)
                {
                    ShowToast($"{command.PluginName}: {(string.IsNullOrWhiteSpace(completion.ErrorMessage) ? "The command failed." : completion.ErrorMessage)}");
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Plugin command failed: {ex.Message}");
            }
        }

        /// <summary>Reads a file, runs importer <paramref name="importerKey"/> and opens the result in a new untitled tab.</summary>
        internal async Task<bool> ImportFileWithPluginAsync(string importerKey, string filePath)
        {
            try
            {
                var importer = _pluginRegistry.FindImporter(importerKey);
                if (importer == null)
                {
                    ShowToast("That importer isn't available. Check Plugins (Ctrl+Shift+X).");
                    return false;
                }
                var info = new FileInfo(filePath);
                if (!info.Exists || info.Length > PluginMaxImportFileBytes)
                {
                    ShowToast(info.Exists ? "The file is larger than 16 MB." : "The file doesn't exist.");
                    return false;
                }
                var fileName = info.Name;
                var extension = PluginRegistry.CandidateExtensions(fileName).FirstOrDefault() ?? info.Extension.ToLowerInvariant();
                var binary = importer.Contribution.Binary;
                var content = await Task.Run(async () => binary
                    ? Convert.ToBase64String(await File.ReadAllBytesAsync(filePath))
                    : await File.ReadAllTextAsync(filePath));
                var context = new JsonObject { ["fileName"] = fileName, ["extension"] = extension };
                context[binary ? "bytesBase64" : "text"] = content;

                var completion = await InvokePluginAsync(importer.PluginId, PluginCallKind.Import, importer.Contribution.Id, context);
                if (completion?.Import == null || !completion.Ok)
                {
                    ShowToast($"{importer.PluginName}: {completion?.ErrorMessage ?? "The file couldn't be imported."}");
                    return false;
                }
                var warnings = completion.Warnings.Concat(completion.Import.Warnings).Distinct().ToList();
                var note = $"Imported from {fileName} by {importer.PluginName}. Save to keep it."
                           + (warnings.Count > 0 ? $" {warnings.Count} warning(s): {warnings[0]}" : string.Empty);
                await OpenSourceInNewTabAsync(completion.Import.Mermaid, ContentType.Mermaid, note);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Plugin import failed: {ex.Message}");
                ShowToast("The file couldn't be imported.");
                return false;
            }
        }

        /// <summary>F7: runs every enabled linter on each diagram; diagnostics mapped to document lines. Never throws.</summary>
        internal async Task<IReadOnlyList<PluginLintFinding>> RunPluginLintersAsync(string text, bool isMarkdown)
        {
            var findings = new List<PluginLintFinding>();
            try
            {
                var lines = MarkdownFenceScanner.SplitLines(text);
                foreach (var block in MermaidElementLocator.EnumerateBlocks(text, isMarkdown))
                {
                    var source = GetBlockSource(lines, block);
                    foreach (var linter in _pluginRegistry.GetLintersFor(block.Type))
                    {
                        var diagram = new JsonObject { ["index"] = block.Index, ["type"] = block.Type, ["source"] = source };
                        var completion = await InvokePluginAsync(linter.PluginId, PluginCallKind.Lint, linter.Contribution.Id,
                            new JsonObject { ["diagramIndex"] = block.Index, ["diagram"] = diagram });
                        if (completion?.Diagnostics == null || !completion.Ok) continue;
                        foreach (var d in completion.Diagnostics)
                        {
                            var line = block.ContentStartLine + System.Math.Max(1, d.Line) - 1;
                            findings.Add(new PluginLintFinding(linter.PluginName, line, d.Column, d.Severity, d.Message, d.Code));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Plugin linters failed: {ex.Message}");
            }
            return findings;
        }

        #endregion

        #region Plugin Manager dialog: open, list, filter, details

        private void PluginManagerButton_Click(object sender, RoutedEventArgs e) => _ = OpenPluginManagerAsync();

        private void PluginManagerMenuItem_Click(object sender, RoutedEventArgs e) => _ = OpenPluginManagerAsync();

        /// <summary>Opens the Plugin Manager (no-op when another ContentDialog is open).</summary>
        internal async Task OpenPluginManagerAsync() => await ShowPluginManagerCoreAsync(null);

        /// <summary>Opens the Plugin Manager on <paramref name="tab"/> (v2.0 §7.3: <c>Plugins.Marketplace</c> → Marketplace).</summary>
        internal async Task OpenPluginManagerAsync(PluginManagerTab tab)
        {
            if (_isPluginManagerOpen)
            {
                ApplyPluginManagerTab(tab);
                return;
            }
            _pluginManagerRequestedTab = tab;
            await ShowPluginManagerCoreAsync(null);
        }

        /// <summary>Opens the Plugin Manager and starts an install (folder or .zip picker) inside it.</summary>
        internal async Task OpenPluginManagerAndInstallAsync(bool fromZip) => await ShowPluginManagerCoreAsync(fromZip);

        /// <summary>Rediscovers every plugin; loaded web plugins reload when their files changed.</summary>
        internal async Task ReloadAllPluginsAsync()
        {
            if (!_pluginsInitialized) return;
            foreach (var id in _pluginDescriptors.Where(d => d.Manifest != null).Select(d => d.Manifest!.Id).ToList())
            {
                if (_pluginCoordinator.IsSuspended(id) || _pluginRuntimeStates.ContainsKey(id)) ClearPluginFaults(id);
            }
            foreach (var id in _webPlugins.Keys.ToList()) UnloadWebPlugin(id, "reload all");
            await RefreshPluginsAsync(_selectedPluginDescriptor?.Key);
            var count = _pluginDescriptors.Count;
            SetPluginManagerStatus($"Reloaded {count} plugin{(count == 1 ? string.Empty : "s")}");
            if (!_isPluginManagerOpen) ShowToast("Plugins reloaded");
        }

        private async Task ShowPluginManagerCoreAsync(bool? installFromZip)
        {
            try
            {
                if (_isPluginManagerOpen)
                {
                    if (installFromZip is bool zip) await StartPluginInstallAsync(zip);
                    return;
                }
                if (IsContentDialogOpen()) return;
                if (!_pluginsInitialized) InitializePlugins();

                _isPluginManagerOpen = true;
                PluginListView.ItemsSource = _pluginListItems;
                PluginSecretsList.ItemsSource = _pluginSecretItems;
                _pluginFilter = _pluginSettings.LoadManagerFilter();
                SelectPluginFilterRadio(_pluginFilter);
                _suppressPluginToggle = true;
                PluginDeveloperModeToggle.IsOn = _pluginSettings.LoadDeveloperMode();
                _suppressPluginToggle = false;
                PluginSearchBox.Text = string.Empty;
                PluginManagerInfoBar.IsOpen = false;
                HidePluginReview(discard: true);
                PluginStoreEditionInfoBar.IsOpen = _pluginTierPolicy.IsPackaged && _pluginDescriptors.Any(d => d.Manifest?.Tier == PluginTier.Sidecar);
                if (_pluginStateStore?.IsReadOnly == true)
                {
                    ShowPluginManagerInfo(InfoBarSeverity.Warning, PluginStateStore.NewerVersionWarning);
                }
                SetPluginManagerStatus(string.Empty);
                RefreshPluginList(_pluginSettings.LoadManagerLastSelected());
                // v2.0 §7.3: Installed unless OpenPluginManagerAsync(PluginManagerTab) asked for another tab
                ApplyPluginManagerTab(_pluginManagerRequestedTab);
                _pluginManagerRequestedTab = PluginManagerTab.Installed;

                if (installFromZip is bool fromZip)
                {
                    // Start the picker once the dialog is up (pickers aren't ContentDialogs)
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _ = StartPluginInstallAsync(fromZip));
                }
                await PrepareDialog(PluginManagerDialog).ShowAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Plugin Manager failed: {ex.Message}", ex);
            }
            finally
            {
                _isPluginManagerOpen = false;
            }
        }

        private void PluginManagerDialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
        {
            try
            {
                HidePluginReview(discard: true);
                HidePluginSecretEditor();
                _pluginSettings.SaveManagerLastSelected(_selectedPluginDescriptor?.Manifest?.Id);
                CancelMarketplaceWork();
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Plugin Manager closing: {ex.Message}");
            }
        }

        /// <summary>Rebuilds the list for the current filter + search and reselects <paramref name="selectKey"/> (id or key).</summary>
        private void RefreshPluginList(string? selectKey = null)
        {
            if (!_isPluginManagerOpen) return;
            var query = PluginSearchBox.Text;
            var previous = selectKey ?? _selectedPluginDescriptor?.Key;
            var visible = _pluginDescriptors
                .Where(d => V190Display.MatchesFilter(d, _pluginFilter) && V190Display.MatchesSearch(d, query))
                .Select(d => PluginListItem.From(d, _pluginTierPolicy.IsPackaged))
                .ToList();

            _suppressPluginToggle = true;
            try
            {
                _pluginListItems.Clear();
                foreach (var item in visible) _pluginListItems.Add(item);
            }
            finally
            {
                _suppressPluginToggle = false;
            }

            var empty = visible.Count == 0;
            PluginEmptyStatePanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            PluginListView.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            PluginEmptyStateText.Text = V190Display.EmptyStateText(_pluginFilter);
            PluginEmptyStateDocsLink.Visibility = _pluginFilter == "installed" ? Visibility.Visible : Visibility.Collapsed;

            var select = visible.FirstOrDefault(i => previous != null && (i.Key == previous || i.Id == previous)) ?? visible.FirstOrDefault();
            PluginListView.SelectedItem = select;
            ShowPluginDetails(select?.Descriptor);
        }

        private void SelectPluginFilterRadio(string filter)
        {
            var radio = filter switch
            {
                "enabled" => PluginFilterEnabledRadio,
                "builtin" => PluginFilterBuiltInRadio,
                "installed" => PluginFilterInstalledRadio,
                "problems" => PluginFilterProblemsRadio,
                _ => PluginFilterAllRadio
            };
            radio.IsChecked = true;
        }

        private void PluginFilter_Checked(object sender, RoutedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (sender is not RadioButton { Tag: string filter }) return;
            if (filter == _pluginFilter) return;
            _pluginFilter = filter;
            _pluginSettings.SaveManagerFilter(filter);
            RefreshPluginList();
        }

        private void PluginSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (!_isWindowInitialized) return;
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) RefreshPluginList();
        }

        private void PluginListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (PluginListView.SelectedItem is PluginListItem item)
            {
                HidePluginReview(discard: _pluginReviewMode == PluginReviewMode.Consent);
                ShowPluginDetails(item.Descriptor);
            }
        }

        /// <summary>Fills the details pane (text only: manifest strings never become markup).</summary>
        private void ShowPluginDetails(PluginDescriptor? descriptor)
        {
            _selectedPluginDescriptor = descriptor;
            HidePluginSecretEditor();
            var hasSelection = descriptor != null;
            PluginDetailsPlaceholderText.Visibility = hasSelection ? Visibility.Collapsed : Visibility.Visible;
            PluginDetailsContent.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
            if (descriptor == null) return;

            var manifest = descriptor.Manifest;
            var name = PluginDisplayName(descriptor);
            var isBundled = descriptor.Source == PluginSource.Bundled;
            var isSidecar = manifest?.Tier == PluginTier.Sidecar;

            PluginDetailsMonogramText.Text = descriptor.IsValid ? V190Display.Monogram(name) : "!";
            PluginDetailsNameText.Text = name;
            PluginDetailsIdText.Text = manifest == null
                ? descriptor.FolderName
                : string.Join(" · ", new[] { manifest.Id, manifest.Version.ToString(), manifest.License }.Where(s => !string.IsNullOrWhiteSpace(s)));
            PluginDetailsSourceText.Text = V190Display.SourceLabel(descriptor.Source);
            PluginDetailsWebBadge.Visibility = manifest?.Tier == PluginTier.Web ? Visibility.Visible : Visibility.Collapsed;
            PluginDetailsNativeBadge.Visibility = isSidecar ? Visibility.Visible : Visibility.Collapsed;
            PluginDetailsStateText.Text = V190Display.PluginStateLabel(descriptor.State);
            PluginDetailsDescriptionText.Text = manifest?.Description ?? string.Empty;
            PluginDetailsDescriptionText.Visibility = string.IsNullOrWhiteSpace(manifest?.Description) ? Visibility.Collapsed : Visibility.Visible;
            PluginDetailsStateReasonText.Text = descriptor.StateReason ?? string.Empty;
            PluginDetailsStateReasonText.Visibility = string.IsNullOrWhiteSpace(descriptor.StateReason) ? Visibility.Collapsed : Visibility.Visible;
            PluginDetailsHomepageText.Text = manifest?.Homepage ?? string.Empty;
            PluginDetailsHomepagePanel.Visibility = string.IsNullOrEmpty(manifest?.Homepage) ? Visibility.Collapsed : Visibility.Visible;

            _suppressPluginToggle = true;
            PluginDetailsToggle.IsOn = V190Display.IsOnState(descriptor.State);
            PluginDetailsToggle.IsEnabled = V190Display.CanToggle(descriptor.State) && _pluginStateStore?.IsReadOnly != true;
            AutomationPropertiesHelper.SetName(PluginDetailsToggle, "Enable " + name);
            _suppressPluginToggle = false;

            var added = _pluginStateStore != null && descriptor.State == PluginState.NeedsReview
                ? PluginDiscoveryService.AddedPermissions(descriptor, _pluginStateStore.Snapshot())
                : Array.Empty<string>();
            var permissions = PluginPermissionItem.FromPermissions(manifest?.Permissions, added);
            PluginPermissionsList.ItemsSource = permissions;
            PluginNoPermissionsText.Visibility = manifest != null && permissions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            PluginNativeWarningBar.IsOpen = isSidecar;

            var contributions = PluginContributionItem.FromContributions(manifest?.Contributes);
            PluginContributionsList.ItemsSource = contributions;
            PluginContributionsHeader.Visibility = contributions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            _pluginSecretItems.Clear();
            if (isSidecar && manifest?.Sidecar != null && _pluginSecretStore != null)
            {
                foreach (var secret in manifest.Sidecar.Secrets)
                {
                    _pluginSecretItems.Add(new PluginSecretItem(manifest.Id, secret.Name, secret.Label, _pluginSecretStore.HasSecret(manifest.Id, secret.Name)));
                }
            }
            PluginSecretsSection.Visibility = _pluginSecretItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            var diagnostics = PluginDiagnosticItem.FromDiagnostics(descriptor.Diagnostics);
            PluginDiagnosticsList.ItemsSource = diagnostics;
            var faults = manifest == null ? null : _pluginStateStore?.Get(manifest.Id)?.Faults;
            var faultText = V190Display.FaultSummary(descriptor.State, faults);
            PluginFaultText.Text = faultText;
            PluginFaultText.Visibility = string.IsNullOrEmpty(faultText) ? Visibility.Collapsed : Visibility.Visible;
            PluginProblemsSection.Visibility = diagnostics.Count > 0 || !string.IsNullOrEmpty(faultText) ? Visibility.Visible : Visibility.Collapsed;

            PluginDetailsLocationText.Text = V190Display.LocationText(descriptor.Source, descriptor.FolderPath);
            PluginOpenFolderButton.Visibility = isBundled ? Visibility.Collapsed : Visibility.Visible;
            PluginReloadButton.IsEnabled = manifest != null || !isBundled;
            PluginResetDataButton.Visibility = manifest != null ? Visibility.Visible : Visibility.Collapsed;
            PluginUninstallButton.Visibility = isBundled ? Visibility.Collapsed : Visibility.Visible;
            PluginUninstallPromptText.Text = $"Uninstall {name}?";
            PluginUninstallDeleteDataCheckBox.IsChecked = false;
        }

        private void SetPluginManagerStatus(string message)
        {
            try
            {
                PluginManagerStatusText.Text = message;
                if (!string.IsNullOrEmpty(message)) _logger.LogInformation($"Plugin Manager: {message}");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Plugin status: {ex.Message}");
            }
        }

        private void ShowPluginManagerInfo(InfoBarSeverity severity, string message, string? details = null, string? title = null)
        {
            PluginManagerInfoBar.Severity = severity;
            PluginManagerInfoBar.Title = title ?? (severity == InfoBarSeverity.Error ? "Couldn't complete that" : string.Empty);
            PluginManagerInfoBar.Message = message;
            PluginManagerInfoDetailsText.Text = details ?? string.Empty;
            PluginManagerInfoDetailsExpander.Visibility = string.IsNullOrWhiteSpace(details) ? Visibility.Collapsed : Visibility.Visible;
            PluginManagerInfoDetailsExpander.IsExpanded = false;
            PluginManagerInfoBar.IsOpen = true;
        }

        private async void PluginSdkDocsLink_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await LaunchUrlAsync(PluginManagerSdkDocsUrl);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Plugin SDK docs link failed: {ex.Message}");
            }
        }

        private async void PluginHomepage_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var homepage = _selectedPluginDescriptor?.Manifest?.Homepage;
                if (PluginManifestParser.IsValidHomepage(homepage)) await LaunchUrlAsync(homepage!);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Plugin homepage link failed: {ex.Message}");
            }
        }

        private async void PluginOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var descriptor = _selectedPluginDescriptor;
                if (descriptor == null || descriptor.Source == PluginSource.Bundled || !Directory.Exists(descriptor.FolderPath)) return;
                await Launcher.LaunchFolderPathAsync(descriptor.FolderPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Could not open the plugin folder: {ex.Message}");
            }
        }

        #endregion

        #region Plugin Manager: enable / disable / consent review

        private void PluginEnabledToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_suppressPluginToggle || sender is not ToggleSwitch { DataContext: PluginListItem item } toggle) return;
            _ = SetPluginEnabledFromUiAsync(item.Descriptor, toggle.IsOn);
        }

        private void PluginDetailsToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_suppressPluginToggle || _selectedPluginDescriptor == null) return;
            _ = SetPluginEnabledFromUiAsync(_selectedPluginDescriptor, PluginDetailsToggle.IsOn);
        }

        /// <summary>Enable → consent review when needed (NeedsReview); disable → unload / kill now.</summary>
        private async Task SetPluginEnabledFromUiAsync(PluginDescriptor descriptor, bool enable)
        {
            try
            {
                var manifest = descriptor.Manifest;
                if (manifest == null || _pluginStateStore == null || !V190Display.CanToggle(descriptor.State))
                {
                    RefreshPluginList(descriptor.Key);
                    return;
                }
                if (V190Display.IsOnState(descriptor.State) == enable) return;

                if (enable && descriptor.State == PluginState.NeedsReview)
                {
                    ShowPluginConsentReview(descriptor);
                    RefreshPluginListKeepReview(descriptor.Key);
                    return;
                }

                if (!_pluginStateStore.SetEnabled(manifest.Id, descriptor.Source, enable, out var error))
                {
                    ShowPluginManagerInfo(InfoBarSeverity.Error, error ?? PluginStateStore.SaveFailedError);
                    RefreshPluginList(descriptor.Key);
                    return;
                }
                if (!enable)
                {
                    if (_webPlugins.ContainsKey(manifest.Id)) UnloadWebPlugin(manifest.Id, "disabled");
                    if (manifest.Tier == PluginTier.Sidecar)
                    {
                        _sidecarHost?.Kill(manifest.Id);
                        _sidecarMediator?.ResetSession(manifest.Id);
                    }
                }
                else
                {
                    ClearPluginFaults(manifest.Id);
                }
                var updated = RefreshPluginFolder(descriptor);
                SetPluginManagerStatus(updated?.State == PluginState.NeedsReview
                    ? $"{manifest.Name} needs a permission review"
                    : $"{manifest.Name} {(enable ? "enabled" : "disabled")}");
                RefreshPluginList(descriptor.Key);
                await Task.CompletedTask;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Plugin toggle failed: {ex.Message}", ex);
            }
        }

        /// <summary>Rebuilds the list (reverting a toggle) while keeping the review panel open.</summary>
        private void RefreshPluginListKeepReview(string key)
        {
            var mode = _pluginReviewMode;
            var pending = _pendingPluginConsent;
            RefreshPluginList(key);
            if (mode == PluginReviewMode.Consent && pending != null) ShowPluginConsentReview(pending);
        }

        /// <summary>The review panel in consent mode: "Approve and enable" grants the requested permissions + current hash.</summary>
        private void ShowPluginConsentReview(PluginDescriptor descriptor)
        {
            var manifest = descriptor.Manifest!;
            _pluginReviewMode = PluginReviewMode.Consent;
            _pendingPluginConsent = descriptor;
            var added = _pluginStateStore == null ? Array.Empty<string>() : PluginDiscoveryService.AddedPermissions(descriptor, _pluginStateStore.Snapshot());
            var fresh = _pluginStateStore?.Get(manifest.Id) is not { GrantedPermissions.Count: > 0 };
            PluginReviewTitleText.Text = $"Enable {manifest.Name} {manifest.Version} by {manifest.Publisher}?";
            PluginReviewSourceText.Text = fresh
                ? "Review what this plugin can do before enabling it."
                : "This plugin now asks for more permissions than you approved.";
            FillPluginReview(manifest, descriptor.Diagnostics, fresh ? Array.Empty<string>() : added);
            PluginReviewUpgradeText.Visibility = !fresh && added.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            PluginReviewUpgradeText.Text = added.Count > 0 ? "New: " + string.Join(", ", added) : string.Empty;
            PluginReviewInstallEnableButton.Content = "Approve and enable";
            AutomationPropertiesHelper.SetName(PluginReviewInstallEnableButton, "Approve the permissions and enable the plugin");
            PluginReviewInstallEnableButton.IsEnabled = descriptor.IsValid;
            PluginReviewInstallDisabledButton.Visibility = Visibility.Collapsed;
            ShowPluginReviewPanel();
        }

        private void FillPluginReview(PluginManifest manifest, IReadOnlyList<PluginDiagnostic> diagnostics, IReadOnlyList<string> added)
        {
            var isSidecar = manifest.Tier == PluginTier.Sidecar;
            PluginReviewWebBadge.Visibility = isSidecar ? Visibility.Collapsed : Visibility.Visible;
            PluginReviewNativeBadge.Visibility = isSidecar ? Visibility.Visible : Visibility.Collapsed;
            PluginReviewDescriptionText.Text = manifest.Description ?? string.Empty;
            PluginReviewDescriptionText.Visibility = string.IsNullOrWhiteSpace(manifest.Description) ? Visibility.Collapsed : Visibility.Visible;
            var permissions = PluginPermissionItem.FromPermissions(manifest.Permissions, added, highRiskFirst: true);
            PluginReviewPermissionsList.ItemsSource = permissions;
            PluginReviewNoPermissionsText.Visibility = permissions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            PluginReviewNativeWarningBar.IsOpen = isSidecar;
            var summary = V190Display.ContributionSummary(manifest.Contributes);
            var lines = V190Display.ContributionLines(manifest.Contributes);
            PluginReviewContributionsText.Text = lines.Count == 0 ? summary : string.Join("\n", lines.Select(l => $"{V190Display.ContributionKindLabel(l.Kind)}: {l.Items}"));
            var problems = diagnostics.OrderBy(d => d.IsError ? 0 : 1).Select(d => $"{(d.IsError ? "Error" : "Warning")} {d.Code} {d.JsonPath}: {d.Message}").ToList();
            PluginReviewProblemsText.Text = string.Join("\n", problems);
            PluginReviewProblemsSection.Visibility = problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowPluginReviewPanel()
        {
            PluginDetailsPanel.Visibility = Visibility.Collapsed;
            PluginInstallReviewPanel.Visibility = Visibility.Visible;
            PluginReviewInstallEnableButton.Focus(FocusState.Programmatic);
        }

        /// <summary>Hides the review panel; an unfinished install's staging folder is deleted.</summary>
        private void HidePluginReview(bool discard)
        {
            if (discard && _pendingPluginInstall != null && !_pluginInstallBusy)
            {
                try
                {
                    _pluginInstaller?.Discard(_pendingPluginInstall);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug($"Plugin staging discard: {ex.Message}");
                }
                _pendingPluginInstall = null;
            }
            _pluginReviewMode = PluginReviewMode.None;
            _pendingPluginConsent = null;
            PluginInstallReviewPanel.Visibility = Visibility.Collapsed;
            PluginDetailsPanel.Visibility = Visibility.Visible;
        }

        private void PluginReviewCancel_Click(object sender, RoutedEventArgs e)
        {
            var wasInstall = _pluginReviewMode == PluginReviewMode.Install;
            HidePluginReview(discard: true);
            SetPluginManagerStatus(wasInstall ? "Installation cancelled" : string.Empty);
            RefreshPluginList(_selectedPluginDescriptor?.Key);
        }

        private void PluginReviewInstallEnable_Click(object sender, RoutedEventArgs e)
        {
            if (_pluginReviewMode == PluginReviewMode.Consent) ApprovePendingPluginConsent();
            else _ = CommitPendingPluginInstallAsync(enable: true);
        }

        private void PluginReviewInstallDisabled_Click(object sender, RoutedEventArgs e) => _ = CommitPendingPluginInstallAsync(enable: false);

        private void ApprovePendingPluginConsent()
        {
            try
            {
                var descriptor = _pendingPluginConsent;
                var manifest = descriptor?.Manifest;
                if (descriptor == null || manifest == null || _pluginStateStore == null) return;
                if (!_pluginStateStore.Approve(manifest.Id, descriptor.Source, manifest.Permissions, descriptor.ContentHash, out var error))
                {
                    ShowPluginManagerInfo(InfoBarSeverity.Error, error ?? PluginStateStore.SaveFailedError);
                    return;
                }
                ClearPluginFaults(manifest.Id);
                HidePluginReview(discard: false);
                var updated = RefreshPluginFolder(descriptor);
                SetPluginManagerStatus($"{manifest.Name} enabled");
                RefreshPluginList(updated?.Key ?? descriptor.Key);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Plugin approval failed: {ex.Message}", ex);
            }
        }

        #endregion

        #region Plugin Manager: install / uninstall / reload / reset

        private void PluginInstallFromFolder_Click(object sender, RoutedEventArgs e) => _ = StartPluginInstallAsync(fromZip: false);

        private void PluginInstallFromZip_Click(object sender, RoutedEventArgs e) => _ = StartPluginInstallAsync(fromZip: true);

        /// <summary>Picker (the dialog stays open) → staging + validation → review panel. Errors go to PluginManagerInfoBar.</summary>
        private async Task StartPluginInstallAsync(bool fromZip)
        {
            if (_pluginInstaller == null || _pluginInstallBusy) return;
            try
            {
                string? path;
                if (fromZip)
                {
                    var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads, SettingsIdentifier = "PluginInstallZip" };
                    WinRT_InterOp.InitializeWithWindow(picker, this);
                    picker.FileTypeFilter.Add(".zip");
                    path = (await picker.PickSingleFileAsync())?.Path;
                }
                else
                {
                    var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SettingsIdentifier = "PluginInstallFolder" };
                    WinRT_InterOp.InitializeWithWindow(picker, this);
                    picker.FileTypeFilter.Add("*");
                    path = (await picker.PickSingleFolderAsync())?.Path;
                }
                if (string.IsNullOrEmpty(path)) return;

                HidePluginReview(discard: true);
                _pluginInstallBusy = true;
                SetPluginManagerStatus($"Checking {Path.GetFileName(path.TrimEnd('\\', '/'))}…");
                var installer = _pluginInstaller;
                var preparation = fromZip
                    ? await installer.PrepareFromZipAsync(path)
                    : await installer.PrepareFromFolderAsync(path);
                _pluginInstallBusy = false;
                if (!_isPluginManagerOpen)
                {
                    installer.Discard(preparation);
                    return;
                }

                var manifest = preparation.Candidate?.Manifest;
                if (!preparation.Success || manifest == null)
                {
                    installer.Discard(preparation);
                    var first = preparation.Diagnostics.FirstOrDefault(d => d.IsError);
                    var message = preparation.Error ?? first?.Message ?? "This isn't a valid plugin.";
                    var details = string.Join("\n", preparation.Diagnostics.Select(d => $"{d.Code} {d.JsonPath}: {d.Message}"));
                    ShowPluginManagerInfo(InfoBarSeverity.Error, message, details);
                    SetPluginManagerStatus("Installation failed");
                    return;
                }

                _pendingPluginInstall = preparation;
                _pluginReviewMode = PluginReviewMode.Install;
                PluginReviewTitleText.Text = $"Install {manifest.Name} {manifest.Version} by {manifest.Publisher}?";
                PluginReviewSourceText.Text = $"From {preparation.SourceName ?? Path.GetFileName(path.TrimEnd('\\', '/'))}";
                FillPluginReview(manifest, preparation.Diagnostics, preparation.IsUpgrade ? preparation.AddedPermissions : Array.Empty<string>());
                if (preparation.IsUpgrade && preparation.Existing?.Manifest is { } existing)
                {
                    var newPermissions = preparation.AddedPermissions.Count > 0 ? $" (new permissions: {string.Join(", ", preparation.AddedPermissions)})" : string.Empty;
                    PluginReviewUpgradeText.Text = preparation.IsDowngrade
                        ? $"Replaces version {existing.Version}. Older than the installed version{newPermissions}."
                        : $"Replaces version {existing.Version}{newPermissions}.";
                    PluginReviewUpgradeText.Visibility = Visibility.Visible;
                }
                else
                {
                    PluginReviewUpgradeText.Visibility = Visibility.Collapsed;
                }
                PluginReviewInstallEnableButton.Content = "Install and enable";
                AutomationPropertiesHelper.SetName(PluginReviewInstallEnableButton, "Install and enable the plugin");
                PluginReviewInstallEnableButton.IsEnabled = true;
                PluginReviewInstallDisabledButton.Visibility = Visibility.Visible;
                ShowPluginReviewPanel();
                SetPluginManagerStatus($"Review {manifest.Name} before installing");
            }
            catch (Exception ex)
            {
                _pluginInstallBusy = false;
                _logger.LogError($"Plugin install failed: {ex.Message}", ex);
                ShowPluginManagerInfo(InfoBarSeverity.Error, "The plugin couldn't be read.");
            }
        }

        private async Task CommitPendingPluginInstallAsync(bool enable)
        {
            var preparation = _pendingPluginInstall;
            if (preparation == null || _pluginInstaller == null || _pluginInstallBusy) return;
            _pluginInstallBusy = true;
            PluginReviewInstallEnableButton.IsEnabled = false;
            PluginReviewInstallDisabledButton.IsEnabled = false;
            try
            {
                var result = await _pluginInstaller.CommitAsync(preparation, enable, UnloadPluginForChangeAsync);
                _pendingPluginInstall = null;
                _pluginInstallBusy = false;
                HidePluginReview(discard: false);
                var manifest = preparation.Candidate?.Manifest;
                if (!result.Success)
                {
                    _pluginInstaller.Discard(preparation);
                    ShowPluginManagerInfo(InfoBarSeverity.Error, result.Error ?? "The plugin couldn't be installed.", string.Join("\n", result.Warnings));
                    SetPluginManagerStatus("Installation failed");
                    return;
                }
                if (result.PluginId != null) ClearPluginFaults(result.PluginId);
                await RefreshPluginsAsync(result.PluginId);
                var message = $"Installed {manifest?.Name ?? result.PluginId} {manifest?.Version}{(result.Enabled ? string.Empty : " (disabled)")}";
                ShowPluginManagerInfo(result.Warnings.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success, message,
                    result.Warnings.Count > 0 ? string.Join("\n", result.Warnings) : null, title: "Installed");
                SetPluginManagerStatus(message);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Plugin commit failed: {ex.Message}", ex);
                ShowPluginManagerInfo(InfoBarSeverity.Error, "The plugin couldn't be installed.");
            }
            finally
            {
                _pluginInstallBusy = false;
                PluginReviewInstallEnableButton.IsEnabled = true;
                PluginReviewInstallDisabledButton.IsEnabled = true;
            }
        }

        /// <summary>Install/uninstall seam: stop the running instance (web unload, sidecar kill) before files move.</summary>
        private Task UnloadPluginForChangeAsync(string pluginId) => RunOnPluginUiThreadAsync(() =>
        {
            if (_webPlugins.ContainsKey(pluginId)) UnloadWebPlugin(pluginId, "files replaced");
            _sidecarHost?.Kill(pluginId);
            _sidecarMediator?.ResetSession(pluginId);
            return Task.FromResult(true);
        });

        private void PluginUninstallConfirm_Click(object sender, RoutedEventArgs e)
        {
            PluginUninstallFlyout.Hide();
            _ = UninstallSelectedPluginAsync(PluginUninstallDeleteDataCheckBox.IsChecked == true);
        }

        private async Task UninstallSelectedPluginAsync(bool deleteData)
        {
            var descriptor = _selectedPluginDescriptor;
            if (descriptor == null || descriptor.Source == PluginSource.Bundled || _pluginUninstaller == null) return;
            try
            {
                var name = PluginDisplayName(descriptor);
                var result = await _pluginUninstaller.UninstallAsync(descriptor, deleteData, UnloadPluginForChangeAsync);
                if (!result.Success)
                {
                    ShowPluginManagerInfo(InfoBarSeverity.Error, result.Error ?? "The plugin couldn't be uninstalled.", string.Join("\n", result.Warnings));
                    return;
                }
                if (result.PluginId != null)
                {
                    ClearPluginFaults(result.PluginId);
                    _pluginDynamicThemes.Remove(result.PluginId);
                }
                _selectedPluginDescriptor = null;
                await RefreshPluginsAsync();
                var message = $"Uninstalled {name}{(result.DataDeleted ? " and deleted its data" : string.Empty)}";
                ShowPluginManagerInfo(InfoBarSeverity.Success, message, result.Warnings.Count > 0 ? string.Join("\n", result.Warnings) : null, title: "Uninstalled");
                SetPluginManagerStatus(message);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Plugin uninstall failed: {ex.Message}", ex);
                ShowPluginManagerInfo(InfoBarSeverity.Error, "The plugin couldn't be uninstalled.");
            }
        }

        private void PluginResetDataConfirm_Click(object sender, RoutedEventArgs e)
        {
            PluginResetDataFlyout.Hide();
            var descriptor = _selectedPluginDescriptor;
            var id = descriptor?.Manifest?.Id;
            if (id == null || _pluginUninstaller == null) return;
            try
            {
                _sidecarHost?.Kill(id);
                _sidecarMediator?.ResetSession(id);
                var result = _pluginUninstaller.ResetData(id);
                if (!result.Success)
                {
                    ShowPluginManagerInfo(InfoBarSeverity.Error, result.Error ?? "The plugin's data couldn't be deleted.");
                    return;
                }
                SetPluginManagerStatus($"Deleted the stored data of {PluginDisplayName(descriptor)}");
                ShowPluginDetails(descriptor);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Plugin data reset failed: {ex.Message}", ex);
            }
        }

        private void PluginReloadButton_Click(object sender, RoutedEventArgs e) => _ = ReloadSelectedPluginAsync();

        private void PluginReloadAllButton_Click(object sender, RoutedEventArgs e) => _ = ReloadAllPluginsAsync();

        private async Task ReloadSelectedPluginAsync()
        {
            var descriptor = _selectedPluginDescriptor;
            if (descriptor == null) return;
            var updated = await ReloadPluginAsync(descriptor);
            SetPluginManagerStatus($"Reloaded {PluginDisplayName(updated ?? descriptor)}");
            RefreshPluginList((updated ?? descriptor).Key);
        }

        /// <summary>Hot reload of one plugin: stop it, clear faults, rediscover, re-activate if it was running.</summary>
        private async Task<PluginDescriptor?> ReloadPluginAsync(PluginDescriptor descriptor)
        {
            var id = descriptor.Manifest?.Id;
            var wasActive = id != null && _webPlugins.TryGetValue(id, out var instance) && instance.IsActive;
            if (id != null)
            {
                if (_webPlugins.ContainsKey(id)) UnloadWebPlugin(id, "reload");
                _sidecarHost?.Kill(id);
                _sidecarMediator?.ResetSession(id);
                ClearPluginFaults(id);
            }
            var updated = RefreshPluginFolder(descriptor);
            if (wasActive && updated != null && IsRunnablePlugin(updated) && updated.Manifest?.Tier == PluginTier.Web)
            {
                await EnsureWebPluginActiveAsync(updated);
            }
            return updated;
        }

        #endregion

        #region Plugin Manager: secrets (PasswordBox value goes straight to the DPAPI store, then is cleared)

        private void PluginSecretSet_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: PluginSecretItem item }) return;
            _editingPluginSecret = item;
            PluginSecretPasswordBox.Password = string.Empty;
            PluginSecretPasswordBox.Header = item.Label;
            PluginSecretEditPanel.Visibility = Visibility.Visible;
            PluginSecretPasswordBox.Focus(FocusState.Programmatic);
        }

        private void PluginSecretSave_Click(object sender, RoutedEventArgs e)
        {
            var item = _editingPluginSecret;
            try
            {
                if (item == null || _pluginSecretStore == null) return;
                var secret = PluginSecretPasswordBox.Password;
                if (string.IsNullOrEmpty(secret))
                {
                    SetPluginManagerStatus("Enter a value first");
                    return;
                }
                if (_pluginSecretStore.TrySetSecret(item.PluginId, item.Name, secret, out var error))
                {
                    item.IsSet = true;
                    _sidecarMediator?.ResetSession(item.PluginId);
                    SetPluginManagerStatus($"Saved {item.Label}");
                    HidePluginSecretEditor();
                }
                else
                {
                    ShowPluginManagerInfo(InfoBarSeverity.Error, error ?? ProtectedFilePluginSecretStore.SaveFailedMessage);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Plugin credential could not be stored: {ex.GetType().Name}");
            }
            finally
            {
                PluginSecretPasswordBox.Password = string.Empty;
            }
        }

        private void PluginSecretCancel_Click(object sender, RoutedEventArgs e) => HidePluginSecretEditor();

        private void PluginSecretClear_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: PluginSecretItem item } || _pluginSecretStore == null) return;
            try
            {
                _pluginSecretStore.RemoveSecret(item.PluginId, item.Name);
                item.IsSet = false;
                _sidecarMediator?.ResetSession(item.PluginId);
                SetPluginManagerStatus($"Cleared {item.Label}");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Plugin credential could not be removed: {ex.GetType().Name}");
            }
        }

        private void HidePluginSecretEditor()
        {
            _editingPluginSecret = null;
            PluginSecretPasswordBox.Password = string.Empty;
            PluginSecretEditPanel.Visibility = Visibility.Collapsed;
        }

        #endregion

        #region Plugin Manager: developer mode (hot reload) and keyboard

        private void PluginDeveloperModeToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_suppressPluginToggle) return;
            var on = PluginDeveloperModeToggle.IsOn;
            _pluginSettings.SaveDeveloperMode(on);
            if (on) StartPluginFolderWatcher();
            else StopPluginFolderWatcher();
            SetPluginManagerStatus(on ? "Developer mode on: installed plugins reload when their files change" : "Developer mode off");
        }

        /// <summary>Watches user plugin folders only (the FileSystemWatcher lives in PluginFolderWatcher, C22).</summary>
        private void StartPluginFolderWatcher()
        {
            try
            {
                if (_pluginFolderWatcher != null) return;
                var folder = AppStoragePaths.Current.PluginsFolder;
                _pluginFolderWatcher = new PluginFolderWatcher(folder);
                _pluginFolderWatcher.FolderChanged += PluginFolderWatcher_FolderChanged;
                if (!_pluginFolderWatcher.Start()) _logger.LogInformation("Plugin developer watcher: no plugins folder yet");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Plugin developer watcher failed: {ex.Message}");
            }
        }

        private void StopPluginFolderWatcher()
        {
            if (_pluginFolderWatcher == null) return;
            _pluginFolderWatcher.FolderChanged -= PluginFolderWatcher_FolderChanged;
            _pluginFolderWatcher.Dispose();
            _pluginFolderWatcher = null;
        }

        private void PluginFolderWatcher_FolderChanged(object? sender, PluginFolderChangedEventArgs e)
        {
            // Debounced on a thread-pool thread
            DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    var descriptor = _pluginDescriptors.FirstOrDefault(d => d.Source == PluginSource.User && PluginPaths.AreSame(d.FolderPath, e.PluginFolder));
                    if (descriptor == null)
                    {
                        await RefreshPluginsAsync(_selectedPluginDescriptor?.Key); // a new or removed folder
                        return;
                    }
                    var updated = await ReloadPluginAsync(descriptor);
                    var name = PluginDisplayName(updated ?? descriptor);
                    ShowToast(updated?.State == PluginState.NeedsReview ? $"Reloaded {name} (needs a permission review)" : $"Reloaded {name}");
                    if (_isPluginManagerOpen) RefreshPluginList(_selectedPluginDescriptor?.Key);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning($"Plugin hot reload failed: {ex.Message}");
                }
            });
        }

        private void PluginListView_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (PluginListView.SelectedItem is not PluginListItem item) return;
            if (e.Key == VirtualKey.Space && item.CanToggle)
            {
                e.Handled = true;
                _ = SetPluginEnabledFromUiAsync(item.Descriptor, !V190Display.IsOnState(item.State));
            }
            else if (e.Key == VirtualKey.Delete && !item.IsBuiltIn)
            {
                e.Handled = true;
                PluginUninstallFlyout.ShowAt(PluginUninstallButton);
            }
        }

        private void PluginManagerDialog_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.R) return;
            var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (!ctrl || shift) return;
            e.Handled = true;
            _ = ReloadSelectedPluginAsync();
        }

        #endregion

        /// <summary>AutomationProperties.Name from code (dynamic labels).</summary>
        private static class AutomationPropertiesHelper
        {
            public static void SetName(DependencyObject element, string name) =>
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);
        }
    }
}
