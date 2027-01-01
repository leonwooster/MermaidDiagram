using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>Result of an uninstall or data reset.</summary>
    public sealed record PluginUninstallResult(bool Success, string? PluginId, string? Error, bool DataDeleted, int SecretsRemoved, IReadOnlyList<string> Warnings);

    /// <summary>
    /// Uninstall and "Reset data…" (spec §4.3 steps 7–8): bundled plugins are refused (read-only by contract, C29); a user
    /// plugin is unloaded (host callback), its folder (a direct child of the plugins folder, never a link target) is moved to
    /// <c>.trash</c> and deleted (a locked folder stays in <c>.trash</c> for the next start's housekeeping), its
    /// <c>plugins-state.json</c> record is removed, and optionally its <c>plugin-data\&lt;id&gt;</c> folder and secrets are deleted.
    /// The host then rediscovers so the registry diff removes menus, palette entries, themes and icon packs. Never throws.
    /// </summary>
    public sealed class PluginUninstallService
    {
        public const string BundledRefusedMessage = "Built-in plugins can't be uninstalled. You can disable them instead.";

        private readonly string _pluginsFolder;
        private readonly PluginStateStore _stateStore;
        private readonly PluginStorageService _storage;
        private readonly IPluginSecretStore _secrets;
        private readonly IPluginDirectoryOperations _directories;
        private readonly Func<DateTimeOffset> _clock;

        public PluginUninstallService(string pluginsFolder, PluginStateStore stateStore, PluginStorageService storage, IPluginSecretStore secrets,
            IPluginDirectoryOperations? directories = null, Func<DateTimeOffset>? clock = null)
        {
            if (string.IsNullOrWhiteSpace(pluginsFolder)) throw new ArgumentException("A plugins folder is required.", nameof(pluginsFolder));
            _pluginsFolder = PluginPathSafety.TrimSeparators(Path.GetFullPath(pluginsFolder));
            _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
            _directories = directories ?? PhysicalPluginDirectoryOperations.Instance;
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
        }

        public string TrashRoot => Path.Combine(_pluginsFolder, PluginInstallService.TrashFolderName);

        /// <summary>
        /// Uninstalls <paramref name="descriptor"/>. <paramref name="deleteData"/> ("Also delete its data") removes
        /// <c>plugin-data\&lt;id&gt;</c> and the plugin's secrets. An invalid plugin (no manifest) can be uninstalled too: its
        /// folder goes, there is no record/data to remove.
        /// </summary>
        public async Task<PluginUninstallResult> UninstallAsync(PluginDescriptor? descriptor, bool deleteData,
            Func<string, Task>? unloadRunning = null, CancellationToken cancellationToken = default)
        {
            var warnings = new List<string>();
            var id = descriptor?.Manifest?.Id;
            if (descriptor == null)
            {
                return new PluginUninstallResult(false, null, "No plugin was selected.", false, 0, warnings);
            }
            if (descriptor.Source == PluginSource.Bundled)
            {
                return new PluginUninstallResult(false, id, BundledRefusedMessage, false, 0, warnings);
            }

            string folder;
            try
            {
                folder = PluginPathSafety.TrimSeparators(Path.GetFullPath(descriptor.FolderPath));
            }
            catch (Exception)
            {
                return new PluginUninstallResult(false, id, "The plugin folder isn't valid.", false, 0, warnings);
            }

            var parent = Path.GetDirectoryName(folder);
            if (parent == null || !string.Equals(PluginPathSafety.TrimSeparators(parent), _pluginsFolder, PluginPathSafety.PathComparison)
                || Path.GetFileName(folder).StartsWith(".", StringComparison.Ordinal))
            {
                return new PluginUninstallResult(false, id, "Only plugins installed in the app's plugin folder can be uninstalled.", false, 0, warnings);
            }

            if (id != null && _stateStore.IsReadOnly)
            {
                return new PluginUninstallResult(false, id, PluginStateStore.ReadOnlyError, false, 0, warnings);
            }

            try
            {
                if (unloadRunning != null && id != null)
                {
                    try
                    {
                        await unloadRunning(id).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"The running plugin couldn't be stopped cleanly ({ex.GetType().Name}).");
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();

                if (_directories.DirectoryExists(folder))
                {
                    var trash = Path.Combine(TrashRoot, Path.GetFileName(folder) + "-" + _clock().UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    try
                    {
                        _directories.MoveDirectory(folder, trash);
                    }
                    catch (Exception ex)
                    {
                        return new PluginUninstallResult(false, id, $"The plugin folder couldn't be removed; it may be in use ({ex.GetType().Name}).", false, 0, warnings);
                    }

                    try
                    {
                        _directories.DeleteDirectory(trash);
                    }
                    catch (Exception)
                    {
                        warnings.Add("Some plugin files are still in use; they will be removed on the next start.");
                    }
                }

                if (id != null && !_stateStore.Remove(id, out var stateError))
                {
                    warnings.Add(stateError ?? PluginStateStore.SaveFailedError);
                }

                var dataDeleted = false;
                var secretsRemoved = 0;
                if (deleteData && id != null)
                {
                    dataDeleted = _storage.DeleteData(id);
                    if (!dataDeleted) warnings.Add("The plugin's stored data couldn't be deleted.");
                    secretsRemoved = _secrets.RemoveAllForPlugin(id);
                }

                return new PluginUninstallResult(true, id, null, dataDeleted, secretsRemoved, warnings);
            }
            catch (OperationCanceledException)
            {
                return new PluginUninstallResult(false, id, "The uninstall was cancelled.", false, 0, warnings);
            }
            catch (Exception ex)
            {
                return new PluginUninstallResult(false, id, $"The plugin couldn't be uninstalled ({ex.GetType().Name}).", false, 0, warnings);
            }
        }

        /// <summary>"Reset data…": deletes <c>plugin-data\&lt;id&gt;</c> (storage, temp) and the plugin's secrets; keeps the plugin. Works for bundled plugins.</summary>
        public PluginUninstallResult ResetData(string? pluginId)
        {
            var warnings = new List<string>();
            if (!PluginSecretKeys.IsValidPluginId(pluginId))
            {
                return new PluginUninstallResult(false, pluginId, "Unknown plugin.", false, 0, warnings);
            }
            var dataDeleted = _storage.DeleteData(pluginId);
            if (!dataDeleted) warnings.Add("The plugin's stored data couldn't be deleted.");
            var secrets = _secrets.RemoveAllForPlugin(pluginId!);
            return new PluginUninstallResult(dataDeleted, pluginId, dataDeleted ? null : "The plugin's stored data couldn't be deleted.", dataDeleted, secrets, warnings);
        }
    }
}
