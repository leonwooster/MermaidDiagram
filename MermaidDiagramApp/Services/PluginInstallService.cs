using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>Folder moves/deletes used by install, uninstall and housekeeping (seam: tests inject failures for rollback).</summary>
    public interface IPluginDirectoryOperations
    {
        bool DirectoryExists(string path);

        void MoveDirectory(string source, string destination);

        void DeleteDirectory(string path);

        IReadOnlyList<string> EnumerateDirectories(string path);

        DateTimeOffset GetLastWriteTimeUtc(string path);
    }

    /// <summary>The real file system. Deleting a link removes the link only.</summary>
    public sealed class PhysicalPluginDirectoryOperations : IPluginDirectoryOperations
    {
        public static PhysicalPluginDirectoryOperations Instance { get; } = new();

        public bool DirectoryExists(string path) => Directory.Exists(path);

        public void MoveDirectory(string source, string destination)
        {
            var parent = Path.GetDirectoryName(Path.GetFullPath(destination));
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            Directory.Move(source, destination);
        }

        public void DeleteDirectory(string path)
        {
            var info = new DirectoryInfo(path);
            if (!info.Exists) return;
            if (PluginPathSafety.IsReparsePoint(info)) info.Delete();
            else info.Delete(recursive: true);
        }

        public IReadOnlyList<string> EnumerateDirectories(string path) =>
            Directory.Exists(path) ? Directory.EnumerateDirectories(path).ToList() : Array.Empty<string>();

        public DateTimeOffset GetLastWriteTimeUtc(string path) => new(Directory.GetLastWriteTimeUtc(path), TimeSpan.Zero);
    }

    /// <summary>
    /// Result of <see cref="PluginInstallService.PrepareFromZipAsync"/> / <see cref="PluginInstallService.PrepareFromFolderAsync"/>:
    /// what the install review panel shows. <see cref="Candidate"/> is the staged plugin (its folder is the staging folder);
    /// <see cref="Existing"/> the installed user plugin it replaces; <see cref="AddedPermissions"/> the permissions not
    /// granted before (all requested for a new install). Errors block the install; warnings are shown.
    /// </summary>
    public sealed record PluginInstallPreparation(
        bool Success,
        string? StagingFolder,
        PluginDescriptor? Candidate,
        PluginDescriptor? Existing,
        IReadOnlyList<string> AddedPermissions,
        IReadOnlyList<PluginDiagnostic> Diagnostics,
        string? Error)
    {
        /// <summary>The zip / folder name the user picked (no folder path), for "Install X from Y".</summary>
        public string? SourceName { get; init; }

        public bool IsUpgrade => Existing != null;

        /// <summary>The candidate version is lower than the installed one (allowed, with a warning).</summary>
        public bool IsDowngrade { get; init; }

        public string? PluginId => Candidate?.Manifest?.Id;
    }

    /// <summary>Result of <see cref="PluginInstallService.CommitAsync"/>.</summary>
    public sealed record PluginInstallCommitResult(bool Success, string? PluginId, string? InstalledFolder, bool Enabled, string? Error, IReadOnlyList<string> Warnings);

    /// <summary>What startup housekeeping removed.</summary>
    public sealed record PluginHousekeepingResult(int StagingRemoved, int TrashRemoved, int Failed);

    /// <summary>
    /// The install pipeline (spec §4.3, T1–T3, T23): stage (zip via <see cref="PluginZipInstaller"/> or folder via
    /// <see cref="PluginFolderInstaller"/>) into <c>&lt;PluginsFolder&gt;\.staging\&lt;guid&gt;</c> (same volume, so commit is a
    /// rename) → validate with <see cref="PluginManifestParser"/> through <see cref="PluginDiscoveryService.DiscoverFolder"/>
    /// (compatibility, reserved ids, content hash) → <see cref="PluginTierPolicy.EvaluateInstall"/> (packaged + sidecar is
    /// refused: no executable is ever written outside staging) → compare with the installed version. Commit unloads the
    /// running instance, moves the old folder to <c>.trash</c>, renames staging to <c>&lt;PluginsFolder&gt;\&lt;id&gt;</c>, rolls
    /// back on failure, writes <c>plugins-state.json</c> (grants only when enabled) and cleans the trash. Never throws.
    /// </summary>
    public sealed class PluginInstallService
    {
        public const string StagingFolderName = ".staging";
        public const string TrashFolderName = ".trash";
        public static readonly TimeSpan StagingMaxAge = TimeSpan.FromHours(1);

        public const string IncompatibleCode = "E-INCOMPATIBLE";

        private readonly string _pluginsFolder;
        private readonly string? _bundledPluginsFolder;
        private readonly PluginStateStore _stateStore;
        private readonly PluginTierPolicy _tierPolicy;
        private readonly SemVersion _appVersion;
        private readonly PluginDiscoveryService _discovery;
        private readonly PluginZipInstaller _zipInstaller;
        private readonly PluginFolderInstaller _folderInstaller;
        private readonly IPluginDirectoryOperations _directories;
        private readonly Func<DateTimeOffset> _clock;

        public PluginInstallService(
            string pluginsFolder,
            string? bundledPluginsFolder,
            PluginStateStore stateStore,
            PluginTierPolicy tierPolicy,
            SemVersion appVersion,
            IPluginFileSystem? files = null,
            PluginZipInstaller? zipInstaller = null,
            PluginFolderInstaller? folderInstaller = null,
            IPluginDirectoryOperations? directories = null,
            Func<DateTimeOffset>? clock = null)
        {
            if (string.IsNullOrWhiteSpace(pluginsFolder)) throw new ArgumentException("A plugins folder is required.", nameof(pluginsFolder));
            _pluginsFolder = PluginPathSafety.TrimSeparators(Path.GetFullPath(pluginsFolder));
            _bundledPluginsFolder = string.IsNullOrWhiteSpace(bundledPluginsFolder) ? null : Path.GetFullPath(bundledPluginsFolder);
            _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
            _tierPolicy = tierPolicy ?? throw new ArgumentNullException(nameof(tierPolicy));
            _appVersion = appVersion;
            _discovery = new PluginDiscoveryService(files ?? PhysicalPluginFileSystem.Instance);
            _zipInstaller = zipInstaller ?? new PluginZipInstaller();
            _folderInstaller = folderInstaller ?? new PluginFolderInstaller();
            _directories = directories ?? PhysicalPluginDirectoryOperations.Instance;
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
        }

        public string PluginsFolder => _pluginsFolder;

        public string StagingRoot => Path.Combine(_pluginsFolder, StagingFolderName);

        public string TrashRoot => Path.Combine(_pluginsFolder, TrashFolderName);

        #region Prepare

        /// <summary>Stages and validates a plugin <c>.zip</c> (runs on a worker thread).</summary>
        public Task<PluginInstallPreparation> PrepareFromZipAsync(string zipPath, CancellationToken cancellationToken = default) =>
            Task.Run(() => Prepare(GetName(zipPath), staging =>
            {
                var result = _zipInstaller.Extract(zipPath, staging, cancellationToken);
                return (result.Success, result.Issues);
            }, cancellationToken), CancellationToken.None);

        /// <summary>Stages (copies) and validates a plugin folder (runs on a worker thread).</summary>
        public Task<PluginInstallPreparation> PrepareFromFolderAsync(string folder, CancellationToken cancellationToken = default) =>
            Task.Run(() => Prepare(GetName(folder), staging =>
            {
                var result = _folderInstaller.Copy(folder, staging, _pluginsFolder, _bundledPluginsFolder, cancellationToken);
                return (result.Success, result.Issues);
            }, cancellationToken), CancellationToken.None);

        private PluginInstallPreparation Prepare(string? sourceName, Func<string, (bool Success, IReadOnlyList<PluginInstallIssue> Issues)> stage,
            CancellationToken cancellationToken)
        {
            string? staging = null;
            try
            {
                staging = Path.Combine(StagingRoot, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(staging);

                var (staged, issues) = stage(staging);
                var diagnostics = issues.Select(ToDiagnostic).ToList();
                if (!staged)
                {
                    DeleteQuietly(staging);
                    return Fail(diagnostics, sourceName);
                }
                cancellationToken.ThrowIfCancellationRequested();

                var snapshot = _stateStore.Snapshot();
                var candidate = _discovery.DiscoverFolder(staging, PluginSource.User, snapshot, _tierPolicy, _appVersion, computeHash: true);
                // The staging folder is named by a GUID; the installer names the final folder after the id.
                diagnostics.AddRange(candidate.Diagnostics.Where(d => d.Code != PluginDiscoveryService.FolderNameWarningCode));
                candidate = candidate with { Diagnostics = candidate.Diagnostics.Where(d => d.Code != PluginDiscoveryService.FolderNameWarningCode).ToList() };

                var manifest = candidate.Manifest;
                if (manifest == null || diagnostics.Any(d => d.IsError))
                {
                    DeleteQuietly(staging);
                    if (!diagnostics.Any(d => d.IsError))
                    {
                        diagnostics.Add(Error(PluginInstallCodes.Invalid, "plugin.json couldn't be read."));
                    }
                    return Fail(diagnostics, sourceName, candidate);
                }

                if (candidate.State == PluginState.Incompatible)
                {
                    DeleteQuietly(staging);
                    diagnostics.Add(Error(IncompatibleCode, candidate.StateReason ?? "This plugin isn't compatible with this version of MermaidDiagram."));
                    return Fail(diagnostics, sourceName, candidate);
                }

                var policy = _tierPolicy.EvaluateInstall(manifest.Tier);
                if (!policy.Allowed)
                {
                    DeleteQuietly(staging);
                    diagnostics.Add(Error(PluginInstallCodes.StorePolicy, policy.Reason ?? PluginTierPolicy.SidecarInstallRefused));
                    return Fail(diagnostics, sourceName, candidate);
                }

                if (PluginIdRules.IsReservedForBundled(manifest.Id) || IsBundledId(manifest.Id, snapshot))
                {
                    DeleteQuietly(staging);
                    diagnostics.Add(Error(PluginInstallCodes.Bundled, "A built-in plugin already uses this id. Built-in plugins can't be replaced."));
                    return Fail(diagnostics, sourceName, candidate);
                }

                if (candidate.ContentHash == null)
                {
                    var hash = PluginContentHasher.Compute(PhysicalPluginFileSystem.Instance, staging);
                    if (hash == null)
                    {
                        DeleteQuietly(staging);
                        diagnostics.Add(Error(PluginInstallCodes.TooLarge, "The plugin files couldn't be read (too large or unreadable)."));
                        return Fail(diagnostics, sourceName, candidate);
                    }
                    candidate = candidate with { ContentHash = hash };
                }

                var existing = FindExisting(manifest.Id, snapshot);
                var record = snapshot.Get(manifest.Id);
                var granted = existing != null && record != null ? record.GrantedPermissions : Array.Empty<string>();
                var added = PluginPermissionCatalog.Added(granted, manifest.Permissions);

                var downgrade = false;
                if (existing?.Manifest != null && manifest.Version.CompareTo(existing.Manifest.Version) < 0)
                {
                    downgrade = true;
                    diagnostics.Add(new PluginDiagnostic(PluginInstallCodes.DowngradeWarning, PluginDiagnosticSeverity.Warning, "$.version",
                        $"Older than the installed version ({existing.Manifest.Version})."));
                }

                return new PluginInstallPreparation(true, staging, candidate, existing, added, diagnostics, null)
                {
                    SourceName = sourceName,
                    IsDowngrade = downgrade,
                };
            }
            catch (OperationCanceledException)
            {
                if (staging != null) DeleteQuietly(staging);
                return Fail(new List<PluginDiagnostic> { Error(PluginInstallCodes.Cancelled, "The install was cancelled.") }, sourceName);
            }
            catch (Exception ex)
            {
                if (staging != null) DeleteQuietly(staging);
                return Fail(new List<PluginDiagnostic> { Error(PluginInstallCodes.Io, $"The plugin couldn't be prepared ({ex.GetType().Name}).") }, sourceName);
            }
        }

        private PluginDescriptor? FindExisting(string id, PluginStateSnapshot snapshot)
        {
            var folder = Path.Combine(_pluginsFolder, id);
            if (!_directories.DirectoryExists(folder)) return null;
            return _discovery.DiscoverFolder(folder, PluginSource.User, snapshot, _tierPolicy, _appVersion, computeHash: false);
        }

        private bool IsBundledId(string id, PluginStateSnapshot snapshot)
        {
            if (_bundledPluginsFolder == null || !_directories.DirectoryExists(_bundledPluginsFolder)) return false;
            try
            {
                var bundled = _discovery.Discover(new PluginDiscoveryRoots(_bundledPluginsFolder, null), snapshot, _tierPolicy, _appVersion);
                return bundled.Any(d => d.Source == PluginSource.Bundled && string.Equals(d.Manifest?.Id, id, StringComparison.Ordinal));
            }
            catch (Exception)
            {
                return false;
            }
        }

        #endregion

        #region Commit / discard

        /// <summary>
        /// Installs a successful preparation. <paramref name="unloadRunning"/> (if any) is awaited with the plugin id before
        /// the old version is moved away (host: <c>mddPlugins.unload</c> / kill the sidecar). <paramref name="enable"/>:
        /// "Install and enable" grants the requested permissions; "Install disabled" grants nothing (NeedsReview on enable).
        /// </summary>
        public async Task<PluginInstallCommitResult> CommitAsync(PluginInstallPreparation preparation, bool enable,
            Func<string, Task>? unloadRunning = null, CancellationToken cancellationToken = default)
        {
            var warnings = new List<string>();
            var manifest = preparation?.Candidate?.Manifest;
            if (preparation == null || !preparation.Success || manifest == null || string.IsNullOrEmpty(preparation.StagingFolder))
            {
                return new PluginInstallCommitResult(false, manifest?.Id, null, false, "Nothing to install.", warnings);
            }

            var staging = Path.GetFullPath(preparation.StagingFolder);
            if (!PluginPathSafety.IsStrictlyInside(StagingRoot, staging) || !_directories.DirectoryExists(staging))
            {
                return new PluginInstallCommitResult(false, manifest.Id, null, false, "The staged plugin is gone. Start the install again.", warnings);
            }
            // Defense in depth: the policy may have changed between prepare and commit.
            var policy = _tierPolicy.EvaluateInstall(manifest.Tier);
            if (!policy.Allowed)
            {
                DeleteQuietly(staging);
                return new PluginInstallCommitResult(false, manifest.Id, null, false, policy.Reason, warnings);
            }
            if (_stateStore.IsReadOnly)
            {
                DeleteQuietly(staging);
                return new PluginInstallCommitResult(false, manifest.Id, null, false, PluginStateStore.ReadOnlyError, warnings);
            }

            var target = PluginPathSafety.ResolveInside(_pluginsFolder, new[] { manifest.Id });
            if (target == null)
            {
                DeleteQuietly(staging);
                return new PluginInstallCommitResult(false, manifest.Id, null, false, "The plugin id can't be used as a folder name.", warnings);
            }

            try
            {
                if (unloadRunning != null)
                {
                    try
                    {
                        await unloadRunning(manifest.Id).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"The running plugin couldn't be stopped cleanly ({ex.GetType().Name}).");
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();

                string? trash = null;
                if (_directories.DirectoryExists(target))
                {
                    trash = Path.Combine(TrashRoot, manifest.Id + "-" + _clock().UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    try
                    {
                        _directories.MoveDirectory(target, trash);
                    }
                    catch (Exception ex)
                    {
                        DeleteQuietly(staging);
                        return new PluginInstallCommitResult(false, manifest.Id, null, false,
                            $"The installed version couldn't be replaced; it may be in use ({ex.GetType().Name}).", warnings);
                    }
                }

                try
                {
                    _directories.MoveDirectory(staging, target);
                }
                catch (Exception ex)
                {
                    var message = $"The plugin couldn't be installed ({ex.GetType().Name}).";
                    if (trash != null)
                    {
                        try
                        {
                            _directories.MoveDirectory(trash, target);
                            message += " The previous version was restored.";
                        }
                        catch (Exception restoreEx)
                        {
                            message += $" The previous version couldn't be restored ({restoreEx.GetType().Name}); it is in the .trash folder.";
                        }
                    }
                    DeleteQuietly(staging);
                    return new PluginInstallCommitResult(false, manifest.Id, null, false, message, warnings);
                }

                if (!_stateStore.RecordInstall(manifest.Id, manifest.Permissions, preparation.Candidate!.ContentHash, enable, out var stateError))
                {
                    warnings.Add(stateError ?? PluginStateStore.SaveFailedError);
                }

                if (trash != null && !TryDelete(trash))
                {
                    warnings.Add("The previous version couldn't be removed yet; it will be cleaned up on the next start.");
                }

                return new PluginInstallCommitResult(true, manifest.Id, target, enable, null, warnings);
            }
            catch (OperationCanceledException)
            {
                DeleteQuietly(staging);
                return new PluginInstallCommitResult(false, manifest.Id, null, false, "The install was cancelled.", warnings);
            }
            catch (Exception ex)
            {
                DeleteQuietly(staging);
                return new PluginInstallCommitResult(false, manifest.Id, null, false, $"The plugin couldn't be installed ({ex.GetType().Name}).", warnings);
            }
        }

        /// <summary>Cancel in the review panel: deletes the staging folder. Never throws.</summary>
        public void Discard(PluginInstallPreparation? preparation)
        {
            if (preparation?.StagingFolder == null) return;
            try
            {
                var staging = Path.GetFullPath(preparation.StagingFolder);
                if (PluginPathSafety.IsStrictlyInside(StagingRoot, staging)) DeleteQuietly(staging);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Plugin staging discard failed ({ex.GetType().Name}).");
            }
        }

        #endregion

        #region Housekeeping

        /// <summary>Startup: deletes <c>.staging\*</c> older than 1 hour and every <c>.trash\*</c> entry (locked ones are left). Never throws.</summary>
        public PluginHousekeepingResult Housekeeping()
        {
            int staging = 0, trash = 0, failed = 0;
            var now = _clock();
            try
            {
                foreach (var folder in _directories.EnumerateDirectories(StagingRoot))
                {
                    DateTimeOffset written;
                    try { written = _directories.GetLastWriteTimeUtc(folder); }
                    catch (Exception) { written = DateTimeOffset.MinValue; }
                    if (now - written < StagingMaxAge) continue;
                    if (TryDelete(folder)) staging++;
                    else failed++;
                }
                foreach (var folder in _directories.EnumerateDirectories(TrashRoot))
                {
                    if (TryDelete(folder)) trash++;
                    else failed++;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Plugin housekeeping failed ({ex.GetType().Name}).");
            }
            return new PluginHousekeepingResult(staging, trash, failed);
        }

        #endregion

        private bool TryDelete(string folder)
        {
            try
            {
                _directories.DeleteDirectory(folder);
                return !_directories.DirectoryExists(folder);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Plugin folder couldn't be deleted ({ex.GetType().Name}).");
                return false;
            }
        }

        private void DeleteQuietly(string folder) => TryDelete(folder);

        private static string? GetName(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            var trimmed = path.TrimEnd('/', '\\');
            var index = trimmed.LastIndexOfAny(new[] { '/', '\\' });
            return index >= 0 ? trimmed.Substring(index + 1) : trimmed;
        }

        private static PluginDiagnostic ToDiagnostic(PluginInstallIssue issue) =>
            new(issue.Code, issue.IsWarning ? PluginDiagnosticSeverity.Warning : PluginDiagnosticSeverity.Error, "$", issue.Message);

        private static PluginDiagnostic Error(string code, string message) => new(code, PluginDiagnosticSeverity.Error, "$", message);

        private static PluginInstallPreparation Fail(List<PluginDiagnostic> diagnostics, string? sourceName, PluginDescriptor? candidate = null)
        {
            if (!diagnostics.Any(d => d.IsError)) diagnostics.Add(Error(PluginInstallCodes.Invalid, "The plugin couldn't be installed."));
            var first = diagnostics.First(d => d.IsError);
            return new PluginInstallPreparation(false, null, candidate, null, Array.Empty<string>(), diagnostics, first.Message)
            {
                SourceName = sourceName,
            };
        }
    }
}
