using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>An enabled importer. <see cref="Key"/> = <c>pluginId/importerId</c>.</summary>
public sealed record RegisteredImporter(string PluginId, string PluginName, PluginImporterContribution Contribution, int Order)
{
    public string Key => PluginIdRules.CommandKey(PluginId, Contribution.Id);
}

public sealed record RegisteredExporter(string PluginId, string PluginName, PluginExporterContribution Contribution, int Order)
{
    public string Key => PluginIdRules.CommandKey(PluginId, Contribution.Id);
}

public sealed record RegisteredLinter(string PluginId, string PluginName, PluginLinterContribution Contribution, int Order)
{
    public string Key => PluginIdRules.CommandKey(PluginId, Contribution.Id);
}

public sealed record RegisteredOverlay(string PluginId, string PluginName, PluginOverlayContribution Contribution, int Order)
{
    public string Key => PluginIdRules.CommandKey(PluginId, Contribution.Id);
}

/// <summary>An enabled command; <see cref="Key"/> = <c>pluginId/commandId</c>; palette title "&lt;Plugin name&gt;: &lt;title&gt;".</summary>
public sealed record RegisteredCommand(string PluginId, string PluginName, PluginCommandContribution Contribution, int Order)
{
    public string Key => PluginIdRules.CommandKey(PluginId, Contribution.Id);
    public string PaletteTitle => PluginName + ": " + Contribution.Title;
}

/// <summary>A declarative theme; preset id <c>plugin:&lt;pluginId&gt;:&lt;themeId&gt;</c>; <see cref="FilePath"/> is resolved inside the plugin folder.</summary>
public sealed record RegisteredTheme(string PluginId, string PluginName, PluginThemeContribution Contribution, string PresetId, string FilePath, int Order);

/// <summary>A declarative icon pack; pack id <c>plg-&lt;8 hex&gt;</c> (C20), display "&lt;Pack&gt; (&lt;Plugin name&gt;)".</summary>
public sealed record RegisteredIconPack(string PluginId, string PluginName, PluginIconPackContribution Contribution, string PackId, string DisplayName, string FolderPath, int Order);

/// <summary>What changed between two registry states. Keys are "kind:pluginId/contributionId" (themes/icon packs use their preset/pack ids).</summary>
public sealed class PluginRegistryChangedEventArgs : EventArgs
{
    public PluginRegistryChangedEventArgs(IReadOnlyList<string> added, IReadOnlyList<string> removed, IReadOnlyList<string> changedPlugins,
        IReadOnlyList<RegisteredTheme> removedThemes, IReadOnlyList<RegisteredIconPack> removedIconPacks)
    {
        Added = added;
        Removed = removed;
        ChangedPlugins = changedPlugins;
        RemovedThemes = removedThemes;
        RemovedIconPacks = removedIconPacks;
    }

    public IReadOnlyList<string> Added { get; }
    public IReadOnlyList<string> Removed { get; }

    /// <summary>Plugin keys whose state, version, hash or contributions changed (or that appeared/disappeared).</summary>
    public IReadOnlyList<string> ChangedPlugins { get; }

    /// <summary>Themes to remove from <c>ThemePresetService</c>.</summary>
    public IReadOnlyList<RegisteredTheme> RemovedThemes { get; }

    /// <summary>Icon packs to remove through <c>IconPackCatalogService.RemoveLocalPack</c>.</summary>
    public IReadOnlyList<RegisteredIconPack> RemovedIconPacks { get; }

    public bool IsEmpty => Added.Count == 0 && Removed.Count == 0 && ChangedPlugins.Count == 0;
}

/// <summary>
/// Index of enabled contributions (spec §3.4, §3.8): extension → importers, diagram type → exporters / linters /
/// overlays, namespaced commands, themes and icon packs, with change diffs so menus and the palette update without a
/// restart. Order = discovery order (bundled first) then label. Only <see cref="PluginState.Enabled"/> and
/// <see cref="PluginState.Faulted"/> plugins contribute. Pure; not thread-safe (UI thread).
/// </summary>
public sealed class PluginRegistry
{
    private IReadOnlyList<PluginDescriptor> _plugins = Array.Empty<PluginDescriptor>();
    private List<RegisteredImporter> _importers = new();
    private List<RegisteredExporter> _exporters = new();
    private List<RegisteredLinter> _linters = new();
    private List<RegisteredOverlay> _overlays = new();
    private List<RegisteredCommand> _commands = new();
    private List<RegisteredTheme> _themes = new();
    private List<RegisteredIconPack> _iconPacks = new();

    public event EventHandler<PluginRegistryChangedEventArgs>? Changed;

    public IReadOnlyList<PluginDescriptor> Plugins => _plugins;
    public IReadOnlyList<RegisteredImporter> Importers => _importers;
    public IReadOnlyList<RegisteredExporter> Exporters => _exporters;
    public IReadOnlyList<RegisteredLinter> Linters => _linters;
    public IReadOnlyList<RegisteredOverlay> Overlays => _overlays;
    public IReadOnlyList<RegisteredCommand> Commands => _commands;
    public IReadOnlyList<RegisteredTheme> Themes => _themes;
    public IReadOnlyList<RegisteredIconPack> IconPacks => _iconPacks;

    /// <summary>True when the plugin's contributions are indexed.</summary>
    public static bool Contributes(PluginDescriptor descriptor) =>
        descriptor.Manifest != null && descriptor.State is PluginState.Enabled or PluginState.Faulted;

    public PluginDescriptor? Find(string pluginId) =>
        _plugins.FirstOrDefault(p => p.Manifest != null && string.Equals(p.Manifest.Id, pluginId, StringComparison.Ordinal) && p.State != PluginState.Conflict);

    /// <summary>Plugins in Error-like states (the toolbar problems badge): enabled but Faulted/Suspended.</summary>
    public bool HasProblems => _plugins.Any(p => p.State is PluginState.Faulted or PluginState.Suspended);

    /// <summary>Replaces the plugin list, re-indexes and raises <see cref="Changed"/> with the diff (only when something changed).</summary>
    public PluginRegistryChangedEventArgs Update(IReadOnlyList<PluginDescriptor> descriptors)
    {
        descriptors ??= Array.Empty<PluginDescriptor>();
        var oldKeys = ContributionKeys();
        var oldThemes = _themes;
        var oldPacks = _iconPacks;
        var oldPlugins = _plugins;

        _plugins = descriptors.ToList();
        Rebuild();

        var newKeys = ContributionKeys();
        var added = newKeys.Where(k => !oldKeys.Contains(k)).ToList();
        var removed = oldKeys.Where(k => !newKeys.Contains(k)).ToList();
        var changedPlugins = ChangedPluginKeys(oldPlugins, _plugins);
        var newThemeIds = new HashSet<string>(_themes.Select(t => t.PresetId), StringComparer.Ordinal);
        var newPackIds = new HashSet<string>(_iconPacks.Select(p => p.PackId), StringComparer.Ordinal);

        var args = new PluginRegistryChangedEventArgs(added, removed, changedPlugins,
            oldThemes.Where(t => !newThemeIds.Contains(t.PresetId)).ToList(),
            oldPacks.Where(p => !newPackIds.Contains(p.PackId)).ToList());
        if (!args.IsEmpty) Changed?.Invoke(this, args);
        return args;
    }

    /// <summary>Replaces one plugin's descriptor (reload / state change) by key and re-indexes.</summary>
    public PluginRegistryChangedEventArgs UpdatePlugin(PluginDescriptor descriptor)
    {
        var list = _plugins.ToList();
        var index = list.FindIndex(p => p.Key == descriptor.Key && PluginPaths.AreSame(p.FolderPath, descriptor.FolderPath));
        if (index < 0) index = list.FindIndex(p => PluginPaths.AreSame(p.FolderPath, descriptor.FolderPath));
        if (index >= 0) list[index] = descriptor;
        else list.Add(descriptor);
        return Update(list);
    }

    /// <summary>Removes a plugin (by folder) and re-indexes.</summary>
    public PluginRegistryChangedEventArgs RemovePlugin(string folderPath) =>
        Update(_plugins.Where(p => !PluginPaths.AreSame(p.FolderPath, folderPath)).ToList());

    #region Routing

    /// <summary>
    /// Candidate extensions of a file name, longest first: "a.drawio.svg" → ".drawio.svg", ".svg". Lowercase.
    /// </summary>
    public static IReadOnlyList<string> CandidateExtensions(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return Array.Empty<string>();
        var name = PluginPaths.GetName(fileName.Trim()).ToLowerInvariant();
        var list = new List<string>();
        for (var i = 1; i < name.Length - 1; i++)
        {
            if (name[i] != '.') continue;
            var ext = name.Substring(i);
            if (ext.Count(c => c == '.') <= 2) list.Add(ext);
        }
        return list.OrderByDescending(e => e.Length).ToList();
    }

    /// <summary>
    /// Importers for a file name (or a bare extension such as ".drawio"): most specific extension first, then discovery order.
    /// </summary>
    public IReadOnlyList<RegisteredImporter> GetImportersFor(string? fileNameOrExtension)
    {
        if (string.IsNullOrWhiteSpace(fileNameOrExtension)) return Array.Empty<RegisteredImporter>();
        var text = fileNameOrExtension.Trim();
        var candidates = text.StartsWith(".", StringComparison.Ordinal) && text.IndexOf('/') < 0 && text.IndexOf('\\') < 0
            ? CandidateExtensions("x" + text)
            : CandidateExtensions(text);
        var result = new List<RegisteredImporter>();
        foreach (var ext in candidates)
        {
            foreach (var importer in _importers)
            {
                if (importer.Contribution.Extensions.Contains(ext, StringComparer.Ordinal) && !result.Contains(importer)) result.Add(importer);
            }
        }
        return result;
    }

    /// <summary>
    /// The importer used for a file opened by association / command line: the configured default for the most specific
    /// matching extension (<c>Plugins.DefaultImporter.&lt;ext&gt;</c> = <c>pluginId/importerId</c>) if it is still enabled
    /// and claims that extension, else the first by discovery order. Null when nobody claims the file.
    /// </summary>
    public RegisteredImporter? ResolveDefaultImporter(string? fileName, Func<string, string?>? defaultImporterForExtension = null)
    {
        var candidates = GetImportersFor(fileName);
        if (candidates.Count == 0) return null;
        if (defaultImporterForExtension != null)
        {
            var extensions = fileName != null && fileName.Trim().StartsWith(".", StringComparison.Ordinal) ? CandidateExtensions("x" + fileName.Trim()) : CandidateExtensions(fileName);
            foreach (var ext in extensions)
            {
                var key = defaultImporterForExtension(ext);
                if (string.IsNullOrEmpty(key)) continue;
                var match = candidates.FirstOrDefault(i => i.Key == key && i.Contribution.Extensions.Contains(ext, StringComparer.Ordinal));
                if (match != null) return match;
            }
        }
        return candidates[0];
    }

    /// <summary>Every extension claimed by an enabled importer (for Open/Import picker filters), in discovery order.</summary>
    public IReadOnlyList<string> ImportExtensions =>
        _importers.SelectMany(i => i.Contribution.Extensions).Distinct(StringComparer.Ordinal).ToList();

    public static bool MatchesDiagramType(IReadOnlyList<string> declared, string? diagramType) =>
        declared.Contains("*", StringComparer.Ordinal) || (diagramType != null && declared.Contains(diagramType.Trim().ToLowerInvariant(), StringComparer.Ordinal));

    public IReadOnlyList<RegisteredExporter> GetExportersFor(string? diagramType) =>
        _exporters.Where(e => MatchesDiagramType(e.Contribution.DiagramTypes, diagramType)).ToList();

    public IReadOnlyList<RegisteredLinter> GetLintersFor(string? diagramType, PluginLinterRunOn? runOn = null) =>
        _linters.Where(l => MatchesDiagramType(l.Contribution.DiagramTypes, diagramType)
            && (runOn == null || runOn == PluginLinterRunOn.Check || l.Contribution.RunOn == runOn)).ToList();

    public IReadOnlyList<RegisteredOverlay> GetOverlaysFor(string? diagramType) =>
        _overlays.Where(o => MatchesDiagramType(o.Contribution.DiagramTypes, diagramType)).ToList();

    public RegisteredCommand? FindCommand(string? key) => key == null ? null : _commands.FirstOrDefault(c => c.Key == key);

    public RegisteredImporter? FindImporter(string? key) => key == null ? null : _importers.FirstOrDefault(c => c.Key == key);

    public RegisteredExporter? FindExporter(string? key) => key == null ? null : _exporters.FirstOrDefault(c => c.Key == key);

    /// <summary>Commands grouped by plugin (Tools ▸ Plugin Commands), plugins in discovery order.</summary>
    public IReadOnlyList<IGrouping<string, RegisteredCommand>> CommandsByPlugin() =>
        _commands.GroupBy(c => c.PluginId).ToList();

    /// <summary>Commands available in a context (<c>when</c> clauses).</summary>
    public IReadOnlyList<RegisteredCommand> GetAvailableCommands(bool hasDiagram, bool bridgeActive) =>
        _commands.Where(c => IsAvailable(c.Contribution.When, hasDiagram, bridgeActive)).ToList();

    public static bool IsAvailable(PluginCommandWhen when, bool hasDiagram, bool bridgeActive) => when switch
    {
        PluginCommandWhen.Diagram => hasDiagram,
        PluginCommandWhen.BridgeActive => bridgeActive,
        _ => true,
    };

    #endregion

    private void Rebuild()
    {
        var importers = new List<RegisteredImporter>();
        var exporters = new List<RegisteredExporter>();
        var linters = new List<RegisteredLinter>();
        var overlays = new List<RegisteredOverlay>();
        var commands = new List<RegisteredCommand>();
        var themes = new List<RegisteredTheme>();
        var packs = new List<RegisteredIconPack>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        var order = 0;
        foreach (var plugin in _plugins)
        {
            order++;
            if (!Contributes(plugin)) continue;
            var m = plugin.Manifest!;
            if (!seen.Add(m.Id)) continue; // first occurrence wins
            var c = m.Contributes;
            importers.AddRange(c.Importers.OrderBy(i => i.Label, StringComparer.CurrentCultureIgnoreCase).Select(i => new RegisteredImporter(m.Id, m.Name, i, order)));
            exporters.AddRange(c.Exporters.OrderBy(i => i.Label, StringComparer.CurrentCultureIgnoreCase).Select(i => new RegisteredExporter(m.Id, m.Name, i, order)));
            linters.AddRange(c.Linters.OrderBy(i => i.Label, StringComparer.CurrentCultureIgnoreCase).Select(i => new RegisteredLinter(m.Id, m.Name, i, order)));
            overlays.AddRange(c.Overlays.OrderBy(i => i.Label, StringComparer.CurrentCultureIgnoreCase).Select(i => new RegisteredOverlay(m.Id, m.Name, i, order)));
            commands.AddRange(c.Commands.Select(i => new RegisteredCommand(m.Id, m.Name, i, order)));
            foreach (var theme in c.Themes)
            {
                PluginIdRules.TryNormalizeRelativePath(theme.File, out var segments);
                themes.Add(new RegisteredTheme(m.Id, m.Name, theme, PluginIdRules.ThemePresetId(m.Id, theme.Id), PluginPaths.Combine(plugin.FolderPath, segments), order));
            }
            foreach (var pack in c.IconPacks)
            {
                PluginIdRules.TryNormalizeRelativePath(pack.Folder, out var segments);
                packs.Add(new RegisteredIconPack(m.Id, m.Name, pack, PluginIdRules.IconPackId(m.Id, pack.Id, plugin.Source), pack.Label + " (" + m.Name + ")",
                    PluginPaths.Combine(plugin.FolderPath, segments), order));
            }
        }

        _importers = importers;
        _exporters = exporters;
        _linters = linters;
        _overlays = overlays;
        _commands = commands;
        _themes = themes;
        _iconPacks = packs;
    }

    private HashSet<string> ContributionKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var i in _importers) keys.Add("importer:" + i.Key);
        foreach (var e in _exporters) keys.Add("exporter:" + e.Key);
        foreach (var l in _linters) keys.Add("linter:" + l.Key);
        foreach (var o in _overlays) keys.Add("overlay:" + o.Key);
        foreach (var c in _commands) keys.Add("command:" + c.Key);
        foreach (var t in _themes) keys.Add("theme:" + t.PresetId);
        foreach (var p in _iconPacks) keys.Add("iconPack:" + p.PackId);
        return keys;
    }

    private static IReadOnlyList<string> ChangedPluginKeys(IReadOnlyList<PluginDescriptor> before, IReadOnlyList<PluginDescriptor> after)
    {
        var result = new List<string>();
        var old = new Dictionary<string, PluginDescriptor>(StringComparer.Ordinal);
        foreach (var d in before) old.TryAdd(d.Key, d);
        var current = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in after)
        {
            if (!current.Add(d.Key)) continue;
            if (!old.TryGetValue(d.Key, out var previous) || !SameDescriptor(previous, d)) result.Add(d.Key);
        }
        foreach (var key in old.Keys)
        {
            if (!current.Contains(key)) result.Add(key);
        }
        return result;
    }

    private static bool SameDescriptor(PluginDescriptor a, PluginDescriptor b)
    {
        if (a.State != b.State || a.StateReason != b.StateReason) return false;
        if (!string.Equals(a.ContentHash, b.ContentHash, StringComparison.Ordinal)) return false;
        if (!PluginPaths.AreSame(a.FolderPath, b.FolderPath) || a.Diagnostics.Count != b.Diagnostics.Count) return false;
        if (a.Manifest == null || b.Manifest == null) return a.Manifest == null && b.Manifest == null;
        return a.Manifest.Version == b.Manifest.Version
            && a.Manifest.Name == b.Manifest.Name
            && SameContributions(a.Manifest.Contributes, b.Manifest.Contributes);
    }

    private static bool SameContributions(PluginContributions a, PluginContributions b) =>
        Enum.GetValues<PluginContributionKind>().All(k => a.IdsOf(k).SequenceEqual(b.IdsOf(k), StringComparer.Ordinal));
}
