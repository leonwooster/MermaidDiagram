using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>A folder discovery skipped without listing it (dot-folder, link, no plugin.json).</summary>
public sealed record PluginDiscoverySkip(string FolderPath, PluginSource Source, string Reason);

/// <summary>
/// Finds and validates plugins (spec §3.4). Cheap: no plugin code runs. Roots: bundled first, then user; only
/// direct child folders containing <c>plugin.json</c> are plugins; dot-folders (<c>.staging</c>, <c>.trash</c>) and
/// reparse points are skipped; folders over the caps are listed as Invalid (<c>E-TOO-LARGE</c>). Within a root,
/// folders are ordered by name (ordinal, case-insensitive). First occurrence of an id wins; later ones are
/// <see cref="PluginState.Conflict"/>. State resolution: Invalid &gt; Conflict &gt; Incompatible &gt;
/// BlockedByStorePolicy &gt; consent (NeedsReview) &gt; Enabled/Disabled. Never throws.
/// </summary>
public sealed class PluginDiscoveryService
{
    public const string FolderNameWarningCode = "W-FOLDER-NAME";

    private readonly IPluginFileSystem _files;
    private readonly List<PluginDiscoverySkip> _skipped = new();

    public PluginDiscoveryService(IPluginFileSystem? files = null)
    {
        _files = files ?? PhysicalPluginFileSystem.Instance;
    }

    public IPluginFileSystem FileSystem => _files;

    /// <summary>Folders skipped by the last <see cref="Discover"/> call (for logging).</summary>
    public IReadOnlyList<PluginDiscoverySkip> LastSkipped => _skipped.ToList();

    /// <summary>
    /// Discovers both roots. <paramref name="computeBundledHashes"/> = false (default) leaves bundled hashes null
    /// (computed lazily for the details pane, spec §3.5).
    /// </summary>
    public IReadOnlyList<PluginDescriptor> Discover(PluginDiscoveryRoots roots, PluginStateSnapshot state, PluginTierPolicy policy, SemVersion appVersion, bool computeBundledHashes = false)
    {
        if (roots == null) throw new ArgumentNullException(nameof(roots));
        state ??= PluginStateSnapshot.Empty;
        policy ??= PluginTierPolicy.Standalone;
        _skipped.Clear();

        var result = new List<PluginDescriptor>();
        var owners = new Dictionary<string, PluginDescriptor>(StringComparer.Ordinal);
        foreach (var (root, source) in new[] { (roots.BundledPluginsFolder, PluginSource.Bundled), (roots.UserPluginsFolder, PluginSource.User) })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            foreach (var folder in CandidateFolders(root, source))
            {
                var descriptor = Evaluate(folder, source, state, policy, appVersion, computeBundledHashes || source == PluginSource.User);
                if (descriptor.Manifest != null && descriptor.State != PluginState.Invalid)
                {
                    if (owners.TryGetValue(descriptor.Manifest.Id, out var owner))
                    {
                        descriptor = descriptor with
                        {
                            State = PluginState.Conflict,
                            StateReason = $"Another plugin ({owner.FolderName}) already uses this id.",
                        };
                    }
                    else
                    {
                        owners[descriptor.Manifest.Id] = descriptor;
                    }
                }
                result.Add(descriptor);
            }
        }
        return result;
    }

    /// <summary>
    /// Validates one plugin folder (reload, install review) without the duplicate-id check.
    /// </summary>
    public PluginDescriptor DiscoverFolder(string folder, PluginSource source, PluginStateSnapshot state, PluginTierPolicy policy, SemVersion appVersion, bool computeHash = true) =>
        Evaluate(folder, source, state ?? PluginStateSnapshot.Empty, policy ?? PluginTierPolicy.Standalone, appVersion, computeHash);

    /// <summary>Child folders of a root in discovery order, with skips recorded.</summary>
    private IEnumerable<string> CandidateFolders(string root, PluginSource source)
    {
        IReadOnlyList<string> children;
        try
        {
            if (_files.IsReparsePoint(root))
            {
                _skipped.Add(new PluginDiscoverySkip(root, source, "The plugins folder is a link and was ignored."));
                return Array.Empty<string>();
            }
            children = _files.EnumerateDirectories(root);
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }

        var list = new List<string>();
        foreach (var child in children.OrderBy(c => PluginPaths.GetName(c), StringComparer.OrdinalIgnoreCase).ThenBy(c => PluginPaths.GetName(c), StringComparer.Ordinal))
        {
            var name = PluginPaths.GetName(child);
            if (name.StartsWith(".", StringComparison.Ordinal))
            {
                _skipped.Add(new PluginDiscoverySkip(child, source, "Housekeeping folder."));
                continue;
            }
            if (_files.IsReparsePoint(child))
            {
                _skipped.Add(new PluginDiscoverySkip(child, source, "Linked folders (symbolic links, junctions) aren't loaded."));
                continue;
            }
            if (!_files.FileExists(PluginPaths.Combine(child, new[] { PluginManifestParser.ManifestFileName })))
            {
                _skipped.Add(new PluginDiscoverySkip(child, source, "No plugin.json."));
                continue;
            }
            list.Add(child);
        }
        return list;
    }

    private PluginDescriptor Evaluate(string folder, PluginSource source, PluginStateSnapshot state, PluginTierPolicy policy, SemVersion appVersion, bool computeHash)
    {
        try
        {
            return EvaluateCore(folder, source, state, policy, appVersion, computeHash);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Invalid(folder, source, new[] { new PluginDiagnostic("E-JSON", PluginDiagnosticSeverity.Error, "$", "The plugin couldn't be read.") });
        }
    }

    private PluginDescriptor EvaluateCore(string folder, PluginSource source, PluginStateSnapshot state, PluginTierPolicy policy, SemVersion appVersion, bool computeHash)
    {
        var manifestPath = PluginPaths.Combine(folder, new[] { PluginManifestParser.ManifestFileName });
        if (_files.IsReparsePoint(manifestPath))
        {
            return Invalid(folder, source, new[] { Error("E-ASSET-PATH", "$", "plugin.json can't be a link.") });
        }
        if (!_files.FileExists(manifestPath))
        {
            return Invalid(folder, source, new[] { Error("E-MISSING", "$", "plugin.json is missing.") });
        }
        if (_files.GetLength(manifestPath) > PluginManifestParser.MaxManifestBytes)
        {
            return Invalid(folder, source, new[] { Error("E-TOO-LARGE", "$", "plugin.json is larger than 64 KB.") });
        }

        var inventory = PluginContentHasher.Inventory(_files, folder);
        if (inventory.ExceedsLimits)
        {
            return Invalid(folder, source, new[] { Error("E-TOO-LARGE", "$", inventory.LimitReason ?? "The plugin folder is too large.") });
        }

        var json = _files.ReadAllTextLimited(manifestPath, PluginManifestParser.MaxManifestBytes);
        var parsed = PluginManifestParser.Parse(json, folder, _files, appVersion, source);
        var diagnostics = parsed.Diagnostics.ToList();

        var folderName = PluginPaths.GetName(folder);
        var manifestId = parsed.Manifest?.Id ?? parsed.RawId;
        if (manifestId != null && !string.Equals(folderName, manifestId, StringComparison.Ordinal))
        {
            diagnostics.Add(new PluginDiagnostic(FolderNameWarningCode, PluginDiagnosticSeverity.Warning, "$.id",
                $"The folder name '{PluginManifestParser.Display(folderName)}' doesn't match the id '{PluginManifestParser.Display(manifestId)}'."));
        }

        // A newer manifest format is Incompatible, whatever else it contains.
        if (parsed.IsNewerManifestVersion)
        {
            return new PluginDescriptor(folder, source, parsed.Manifest, diagnostics, null, PluginState.Incompatible, parsed.IncompatibilityReason);
        }

        if (parsed.Manifest == null)
        {
            var errors = diagnostics.Where(d => d.IsError).ToList();
            if (errors.Count > 0 && errors.All(d => d.Code == "E-ID-RESERVED"))
            {
                return new PluginDescriptor(folder, source, null, diagnostics, null, PluginState.Conflict, errors[0].Message);
            }
            return new PluginDescriptor(folder, source, null, diagnostics, null, PluginState.Invalid, errors.FirstOrDefault()?.Message ?? "plugin.json isn't valid.");
        }

        var manifest = parsed.Manifest;
        var hash = computeHash ? PluginContentHasher.Compute(_files, folder) : null;

        if (!parsed.IsCompatible)
        {
            return new PluginDescriptor(folder, source, manifest, diagnostics, hash, PluginState.Incompatible, parsed.IncompatibilityReason);
        }

        var tierDecision = policy.EvaluateRun(manifest.Tier, source);
        if (!tierDecision.Allowed)
        {
            return new PluginDescriptor(folder, source, manifest, diagnostics, hash, tierDecision.BlockedState ?? PluginState.BlockedByStorePolicy, tierDecision.Reason);
        }

        var consent = PluginStateStore.Evaluate(state.Get(manifest.Id), source, manifest.Permissions, hash);
        return new PluginDescriptor(folder, source, manifest, diagnostics, hash, consent.State, consent.Reason);
    }

    private static PluginDiagnostic Error(string code, string path, string message) => new(code, PluginDiagnosticSeverity.Error, path, message);

    private static PluginDescriptor Invalid(string folder, PluginSource source, IReadOnlyList<PluginDiagnostic> diagnostics) =>
        new(folder, source, null, diagnostics, null, PluginState.Invalid, diagnostics.FirstOrDefault(d => d.IsError)?.Message);

    /// <summary>
    /// Added permissions (requested − granted) for a NeedsReview descriptor, in catalog order (the review panel's "New:" list).
    /// </summary>
    public static IReadOnlyList<string> AddedPermissions(PluginDescriptor descriptor, PluginStateSnapshot state)
    {
        if (descriptor.Manifest == null) return Array.Empty<string>();
        var record = state?.Get(descriptor.Manifest.Id);
        return PluginPermissionCatalog.Added(record?.GrantedPermissions, descriptor.Manifest.Permissions);
    }

    /// <summary>
    /// Ids whose stored hash should be updated silently (Enabled, requested ⊆ granted, hash changed; spec §3.5).
    /// </summary>
    public static IReadOnlyList<(string Id, string Hash)> SilentHashUpdates(IEnumerable<PluginDescriptor> descriptors, PluginStateSnapshot state)
    {
        var list = new List<(string, string)>();
        foreach (var d in descriptors)
        {
            if (d.Manifest == null || d.Source != PluginSource.User || d.ContentHash == null) continue;
            if (d.State != PluginState.Enabled && d.State != PluginState.Disabled) continue;
            var record = state?.Get(d.Manifest.Id);
            if (record?.GrantedHash == null || string.Equals(record.GrantedHash, d.ContentHash, StringComparison.Ordinal)) continue;
            list.Add((d.Manifest.Id, d.ContentHash));
        }
        return list;
    }
}
