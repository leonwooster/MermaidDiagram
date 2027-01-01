using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>The permission catalog of spec §3.2.3 as data (pure, static).</summary>
public static class PluginPermissionCatalog
{
    public const string DocumentRead = "document.read";
    public const string DocumentWrite = "document.write";
    public const string FilesImport = "files.import";
    public const string FilesExport = "files.export";
    public const string ClipboardWrite = "clipboard.write";
    public const string UiNotify = "ui.notify";
    public const string UiOverlay = "ui.overlay";
    public const string UiTheme = "ui.theme";
    public const string UiIconPack = "ui.iconPack";
    public const string Storage = "storage";
    public const string HostDrawio = "host.drawio";
    public const string FsWorkspaceRead = "fs.workspace.read";
    public const string FsWorkspaceWrite = "fs.workspace.write";
    public const string NetworkMediated = "network.mediated";
    public const string Secrets = "secrets";
    public const string HostPlantUml = "host.plantuml";

    public const int MaxPermissions = 16;

    /// <summary>Fixed, non-dismissable notice shown for every sidecar plugin.</summary>
    public const string NativePluginWarning =
        "Native plugins run with your Windows account's rights. MermaidDiagram can't stop them from reading files or using the network directly. Install only plugins you trust.";

    /// <summary>All permissions in catalog order.</summary>
    public static IReadOnlyList<PluginPermissionInfo> All { get; } = new[]
    {
        new PluginPermissionInfo(DocumentRead, PluginTierMask.Both, "Read the active document and its diagrams", PluginPermissionRisk.Medium, "host"),
        new PluginPermissionInfo(DocumentWrite, PluginTierMask.Both, "Change the active document (each change can be undone)", PluginPermissionRisk.Medium, "host"),
        new PluginPermissionInfo(FilesImport, PluginTierMask.Both, "Open files you choose for import", PluginPermissionRisk.Low, "host"),
        new PluginPermissionInfo(FilesExport, PluginTierMask.Both, "Save exports to files you choose", PluginPermissionRisk.Low, "host"),
        new PluginPermissionInfo(ClipboardWrite, PluginTierMask.Both, "Copy text to the clipboard when you run its commands", PluginPermissionRisk.Low, "host"),
        new PluginPermissionInfo(UiNotify, PluginTierMask.Web, "Show notifications", PluginPermissionRisk.Low, "host"),
        new PluginPermissionInfo(UiOverlay, PluginTierMask.Web, "Add badges to the preview", PluginPermissionRisk.Low, "renderer"),
        new PluginPermissionInfo(UiTheme, PluginTierMask.Web, "Add diagram themes", PluginPermissionRisk.Low, "host"),
        new PluginPermissionInfo(UiIconPack, PluginTierMask.Web, "Add icon packs", PluginPermissionRisk.Low, "host"),
        new PluginPermissionInfo(Storage, PluginTierMask.Both, "Store its own settings", PluginPermissionRisk.Low, "host"),
        new PluginPermissionInfo(HostDrawio, PluginTierMask.Web, "Use the built-in draw.io converter and open draw.io", PluginPermissionRisk.Low, "host"),
        new PluginPermissionInfo(FsWorkspaceRead, PluginTierMask.Sidecar, "Read files in the open workspace folder", PluginPermissionRisk.High, "host mediation (declared, not contained)"),
        new PluginPermissionInfo(FsWorkspaceWrite, PluginTierMask.Sidecar, "Write files in the open workspace folder (asks each time)", PluginPermissionRisk.High, "host mediation with per-file confirmation"),
        new PluginPermissionInfo(NetworkMediated, PluginTierMask.Sidecar, "Connect to the internet", PluginPermissionRisk.High, "host mediation (declared, not contained)"),
        new PluginPermissionInfo(Secrets, PluginTierMask.Sidecar, "Use secrets you enter for this plugin", PluginPermissionRisk.High, "host"),
        new PluginPermissionInfo(HostPlantUml, PluginTierMask.Web, "Use the built-in PlantUML converter", PluginPermissionRisk.Low, "host"),
    };

    private static readonly Dictionary<string, PluginPermissionInfo> ByName = All.ToDictionary(p => p.Name, StringComparer.Ordinal);

    /// <summary>All permission names in catalog order.</summary>
    public static IReadOnlyList<string> Names { get; } = All.Select(p => p.Name).ToArray();

    public static bool IsKnown(string? name) => name != null && ByName.ContainsKey(name);

    public static bool TryGet(string? name, out PluginPermissionInfo info)
    {
        if (name != null && ByName.TryGetValue(name, out var found))
        {
            info = found;
            return true;
        }
        info = null!;
        return false;
    }

    public static PluginPermissionInfo? Find(string? name) => name != null && ByName.TryGetValue(name, out var info) ? info : null;

    public static bool IsAllowedForTier(string? name, PluginTier tier) => Find(name)?.AllowsTier(tier) == true;

    /// <summary>User-facing label, or the raw name for unknown permissions.</summary>
    public static string LabelFor(string name) => Find(name)?.Label ?? name;

    public static PluginPermissionRisk RiskFor(string name) => Find(name)?.Risk ?? PluginPermissionRisk.High;

    public static bool IsHighRisk(string name) => RiskFor(name) == PluginPermissionRisk.High;

    /// <summary>Permissions every item of a contribution kind requires (spec §3.2.2 table).</summary>
    public static IReadOnlyList<string> RequiredFor(PluginContributionKind kind) => kind switch
    {
        PluginContributionKind.Importer => new[] { FilesImport, DocumentWrite },
        PluginContributionKind.Exporter => new[] { FilesExport, DocumentRead },
        PluginContributionKind.Linter => new[] { DocumentRead },
        PluginContributionKind.Overlay => new[] { DocumentRead, UiOverlay },
        _ => Array.Empty<string>(),
    };

    /// <summary>Permissions in <paramref name="requested"/> that are not in <paramref name="granted"/> (ordinal, catalog order first).</summary>
    public static IReadOnlyList<string> Added(IEnumerable<string>? granted, IEnumerable<string>? requested)
    {
        var grantedSet = new HashSet<string>(granted ?? Array.Empty<string>(), StringComparer.Ordinal);
        return Order((requested ?? Array.Empty<string>()).Where(p => !grantedSet.Contains(p)).Distinct(StringComparer.Ordinal));
    }

    /// <summary>True if every requested permission is in the granted set.</summary>
    public static bool IsSubset(IEnumerable<string>? requested, IEnumerable<string>? granted) => Added(granted, requested).Count == 0;

    /// <summary>True if both sets contain the same permissions (order and duplicates ignored).</summary>
    public static bool SetEquals(IEnumerable<string>? left, IEnumerable<string>? right) =>
        new HashSet<string>(left ?? Array.Empty<string>(), StringComparer.Ordinal).SetEquals(right ?? Array.Empty<string>());

    /// <summary>Sorts permissions in catalog order; unknown names last, ordinal.</summary>
    public static IReadOnlyList<string> Order(IEnumerable<string> permissions)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < All.Count; i++) index[All[i].Name] = i;
        return permissions
            .OrderBy(p => index.TryGetValue(p, out var i) ? i : int.MaxValue)
            .ThenBy(p => p, StringComparer.Ordinal)
            .ToArray();
    }
}
