using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services;

/// <summary>
/// v1.9 UI preferences in the key/value settings store (spec §7, additive keys only): <c>Plugins.DeveloperMode</c>
/// (false), <c>Plugins.ManagerLastSelected</c>, <c>Plugins.ManagerFilter</c> (<c>all|enabled|builtin|installed|problems</c>),
/// <c>Plugins.DefaultImporter.&lt;ext&gt;</c> (<c>pluginId/importerId</c>), <c>CommandPalette.Recent</c> (≤ 8 ids joined by
/// <c>\n</c>), <c>Drawio.DesktopPath</c>, <c>Drawio.LastExportFormat</c> (<c>drawio|drawio-svg</c>) and
/// <c>Drawio.ImportAllPages</c> (false). No secrets and no permission grants (those live in <c>plugins-state.json</c>).
/// Wrong types read as defaults. Never throws.
/// </summary>
public sealed class PluginSettingsService
{
    public const string DeveloperModeKey = "Plugins.DeveloperMode";
    public const string ManagerLastSelectedKey = "Plugins.ManagerLastSelected";
    public const string ManagerFilterKey = "Plugins.ManagerFilter";
    public const string DefaultImporterKeyPrefix = "Plugins.DefaultImporter.";
    public const string CommandPaletteRecentKey = "CommandPalette.Recent";
    public const string DrawioDesktopPathKey = "Drawio.DesktopPath";
    public const string DrawioLastExportFormatKey = "Drawio.LastExportFormat";
    public const string DrawioImportAllPagesKey = "Drawio.ImportAllPages";

    /// <summary>v2.0 §9.1: the Plugin Manager tab last shown (<c>installed|marketplace</c>).</summary>
    public const string MarketplaceLastTabKey = "Marketplace.LastTab";

    public const int MaxRecentCommands = 8;
    public const int MaxCommandIdLength = 200;
    public const int MaxPathLength = 1024;

    public static IReadOnlyList<string> ManagerFilters { get; } = new[] { "all", "enabled", "builtin", "installed", "problems" };
    public static IReadOnlyList<string> DrawioExportFormats { get; } = new[] { "drawio", "drawio-svg" };

    public const string DefaultManagerFilter = "all";
    public const string DefaultDrawioExportFormat = "drawio";

    public static IReadOnlyList<string> ManagerTabs { get; } = new[] { "installed", "marketplace" };
    public const string DefaultManagerTab = "installed";

    private readonly IKeyValueStore? _store;

    /// <summary>Uses the shared settings file in the local data folder.</summary>
    public PluginSettingsService()
        : this(TryGetDefaultStore())
    {
    }

    /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
    internal PluginSettingsService(IKeyValueStore? store)
    {
        _store = store;
    }

    public bool LoadDeveloperMode() => Read(DeveloperModeKey) is bool b && b;

    public void SaveDeveloperMode(bool enabled) => Write(DeveloperModeKey, enabled);

    /// <summary>The last selected plugin id, or null when missing / not a valid id.</summary>
    public string? LoadManagerLastSelected() =>
        Read(ManagerLastSelectedKey) is string s && PluginIdRules.IsValidIdFormat(s.Trim()) ? s.Trim() : null;

    public void SaveManagerLastSelected(string? pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId)) Write(ManagerLastSelectedKey, string.Empty);
        else if (PluginIdRules.IsValidIdFormat(pluginId.Trim())) Write(ManagerLastSelectedKey, pluginId.Trim());
    }

    public string LoadManagerFilter() =>
        Read(ManagerFilterKey) is string s && ManagerFilters.Contains(s.Trim(), StringComparer.Ordinal) ? s.Trim() : DefaultManagerFilter;

    public void SaveManagerFilter(string? filter)
    {
        if (filter != null && ManagerFilters.Contains(filter, StringComparer.Ordinal)) Write(ManagerFilterKey, filter);
    }

    /// <summary>Settings key for an extension (".drawio" → "Plugins.DefaultImporter..drawio"); null for invalid extensions.</summary>
    public static string? DefaultImporterKey(string? extension)
    {
        var ext = extension?.Trim().ToLowerInvariant();
        return PluginIdRules.IsValidExtension(ext) ? DefaultImporterKeyPrefix + ext : null;
    }

    /// <summary>The preferred importer key (<c>pluginId/importerId</c>) for an extension, or null.</summary>
    public string? LoadDefaultImporter(string? extension)
    {
        var key = DefaultImporterKey(extension);
        if (key == null) return null;
        return Read(key) is string s && IsImporterKey(s.Trim()) ? s.Trim() : null;
    }

    /// <summary>Saves the preferred importer; null/blank clears it; malformed keys are ignored.</summary>
    public void SaveDefaultImporter(string? extension, string? importerKey)
    {
        var key = DefaultImporterKey(extension);
        if (key == null) return;
        if (string.IsNullOrWhiteSpace(importerKey)) Write(key, string.Empty);
        else if (IsImporterKey(importerKey.Trim())) Write(key, importerKey.Trim());
    }

    /// <summary>True for <c>pluginId/contributionId</c>.</summary>
    public static bool IsImporterKey(string? key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        var slash = key.IndexOf('/');
        if (slash <= 0 || slash != key.LastIndexOf('/')) return false;
        return PluginIdRules.IsValidIdFormat(key.Substring(0, slash)) && PluginIdRules.IsValidContributionId(key.Substring(slash + 1));
    }

    /// <summary>Recently used palette command ids, most recent first (≤ 8, ids only).</summary>
    public IReadOnlyList<string> LoadCommandPaletteRecent()
    {
        if (Read(CommandPaletteRecentKey) is not string text) return Array.Empty<string>();
        return NormalizeRecent(text.Split('\n'));
    }

    public void SaveCommandPaletteRecent(IEnumerable<string> ids) =>
        Write(CommandPaletteRecentKey, string.Join("\n", NormalizeRecent(ids ?? Array.Empty<string>())));

    public static IReadOnlyList<string> NormalizeRecent(IEnumerable<string> ids) =>
        ids.Select(i => i?.Trim() ?? string.Empty)
            .Where(i => i.Length > 0 && i.Length <= MaxCommandIdLength && !i.Any(char.IsControl))
            .Distinct(StringComparer.Ordinal)
            .Take(MaxRecentCommands)
            .ToList();

    /// <summary>The user's draw.io Desktop override path, or null.</summary>
    public string? LoadDrawioDesktopPath() =>
        Read(DrawioDesktopPathKey) is string s && s.Trim().Length > 0 && s.Length <= MaxPathLength && !s.Any(char.IsControl) ? s.Trim() : null;

    public void SaveDrawioDesktopPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) Write(DrawioDesktopPathKey, string.Empty);
        else if (path.Length <= MaxPathLength && !path.Any(char.IsControl)) Write(DrawioDesktopPathKey, path.Trim());
    }

    public string LoadDrawioLastExportFormat() =>
        Read(DrawioLastExportFormatKey) is string s && DrawioExportFormats.Contains(s.Trim(), StringComparer.Ordinal) ? s.Trim() : DefaultDrawioExportFormat;

    public void SaveDrawioLastExportFormat(string? format)
    {
        if (format != null && DrawioExportFormats.Contains(format, StringComparer.Ordinal)) Write(DrawioLastExportFormatKey, format);
    }

    public bool LoadDrawioImportAllPages() => Read(DrawioImportAllPagesKey) is bool b && b;

    public void SaveDrawioImportAllPages(bool value) => Write(DrawioImportAllPagesKey, value);

    public string LoadMarketplaceLastTab() =>
        Read(MarketplaceLastTabKey) is string s && ManagerTabs.Contains(s.Trim(), StringComparer.Ordinal) ? s.Trim() : DefaultManagerTab;

    public void SaveMarketplaceLastTab(string? tab)
    {
        if (tab != null && ManagerTabs.Contains(tab, StringComparer.Ordinal)) Write(MarketplaceLastTabKey, tab);
    }

    private object? Read(string key)
    {
        if (_store == null) return null;
        try
        {
            return _store.TryGetValue(key, out var value) ? value : null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to read {key}: {ex.GetType().Name}");
            return null;
        }
    }

    private void Write(string key, object value)
    {
        if (_store == null) return;
        try
        {
            _store.Set(key, value);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to save {key}: {ex.GetType().Name}");
        }
    }

    private static IKeyValueStore? TryGetDefaultStore()
    {
        try
        {
            return PortableKeyValueStore.Instance;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Plugin settings unavailable: {ex.GetType().Name}");
            return null;
        }
    }
}
