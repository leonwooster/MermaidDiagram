using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Models;

public enum PluginTier { Web, Sidecar }

public enum PluginSource { Bundled, User }

public enum PluginActivation { OnUse, Startup }

public enum PluginState { Enabled, Disabled, NeedsReview, Invalid, Incompatible, Conflict, BlockedByStorePolicy, Faulted, Suspended }

public enum PluginContributionKind { Importer, Exporter, Linter, Theme, IconPack, Command, Overlay }

public enum PluginLinterRunOn { Check, Render }

public enum PluginCommandWhen { Always, Diagram, BridgeActive }

public enum PluginPermissionRisk { Low, Medium, High }

/// <summary>Which tiers a permission is valid for.</summary>
[Flags]
public enum PluginTierMask { None = 0, Web = 1, Sidecar = 2, Both = Web | Sidecar }

/// <summary>One row of the permission catalog (spec §3.2.3).</summary>
public sealed record PluginPermissionInfo(string Name, PluginTierMask Tiers, string Label, PluginPermissionRisk Risk, string EnforcedBy)
{
    public bool AllowsTier(PluginTier tier) => (Tiers & (tier == PluginTier.Web ? PluginTierMask.Web : PluginTierMask.Sidecar)) != 0;
}

public sealed record PluginImporterContribution(string Id, string Label, IReadOnlyList<string> Extensions, bool Sniff, bool Binary);

public sealed record PluginExporterContribution(string Id, string Label, string Extension, IReadOnlyList<string> DiagramTypes, bool Binary);

public sealed record PluginLinterContribution(string Id, string Label, IReadOnlyList<string> DiagramTypes, PluginLinterRunOn RunOn);

public sealed record PluginThemeContribution(string Id, string Label, string File);

public sealed record PluginIconPackContribution(string Id, string Label, string Folder);

public sealed record PluginCommandContribution(string Id, string Title, string? Category, PluginCommandWhen When);

public sealed record PluginOverlayContribution(string Id, string Label, IReadOnlyList<string> DiagramTypes);

public sealed record PluginContributions(
    IReadOnlyList<PluginImporterContribution> Importers,
    IReadOnlyList<PluginExporterContribution> Exporters,
    IReadOnlyList<PluginLinterContribution> Linters,
    IReadOnlyList<PluginThemeContribution> Themes,
    IReadOnlyList<PluginIconPackContribution> IconPacks,
    IReadOnlyList<PluginCommandContribution> Commands,
    IReadOnlyList<PluginOverlayContribution> Overlays)
{
    public static PluginContributions Empty { get; } = new(
        Array.Empty<PluginImporterContribution>(), Array.Empty<PluginExporterContribution>(),
        Array.Empty<PluginLinterContribution>(), Array.Empty<PluginThemeContribution>(),
        Array.Empty<PluginIconPackContribution>(), Array.Empty<PluginCommandContribution>(),
        Array.Empty<PluginOverlayContribution>());

    /// <summary>Total number of contribution items across all kinds.</summary>
    public int Count => Importers.Count + Exporters.Count + Linters.Count + Themes.Count + IconPacks.Count + Commands.Count + Overlays.Count;

    /// <summary>True when the plugin contributes something that needs code (importers, exporters, linters, commands, overlays).</summary>
    public bool HasCodeContributions => Importers.Count + Exporters.Count + Linters.Count + Commands.Count + Overlays.Count > 0;

    /// <summary>Contribution ids of one kind, in manifest order.</summary>
    public IReadOnlyList<string> IdsOf(PluginContributionKind kind) => kind switch
    {
        PluginContributionKind.Importer => Importers.Select(c => c.Id).ToList(),
        PluginContributionKind.Exporter => Exporters.Select(c => c.Id).ToList(),
        PluginContributionKind.Linter => Linters.Select(c => c.Id).ToList(),
        PluginContributionKind.Theme => Themes.Select(c => c.Id).ToList(),
        PluginContributionKind.IconPack => IconPacks.Select(c => c.Id).ToList(),
        PluginContributionKind.Command => Commands.Select(c => c.Id).ToList(),
        PluginContributionKind.Overlay => Overlays.Select(c => c.Id).ToList(),
        _ => Array.Empty<string>(),
    };
}

public sealed record PluginSecretSpec(string Name, string Label);

public sealed record PluginSidecarSpec(IReadOnlyList<string> Args, int ProtocolVersion, int RequestTimeoutMs, IReadOnlyList<PluginSecretSpec> Secrets)
{
    public const int DefaultRequestTimeoutMs = 15000;
    public static PluginSidecarSpec Default { get; } = new(Array.Empty<string>(), 1, DefaultRequestTimeoutMs, Array.Empty<PluginSecretSpec>());
}

public sealed record PluginManifest(
    int ManifestVersion,
    string Id,
    string Name,
    SemVersion Version,
    string Publisher,
    string? Description,
    string? License,
    string? Homepage,
    string? Icon,
    PluginTier Tier,
    string? Entry,
    PluginActivation Activation,
    SemVersion MinAppVersion,
    SemVersion? MaxAppVersion,
    IReadOnlyList<string> Permissions,
    PluginContributions Contributes,
    PluginSidecarSpec? Sidecar)
{
    public bool HasPermission(string permission) => Permissions.Contains(permission, StringComparer.Ordinal);
}

public enum PluginDiagnosticSeverity { Error, Warning }

public sealed record PluginDiagnostic(string Code, PluginDiagnosticSeverity Severity, string JsonPath, string Message)
{
    public bool IsError => Severity == PluginDiagnosticSeverity.Error;
}

/// <summary>Result of <c>PluginManifestParser.Parse</c>. <see cref="Manifest"/> is null when any error was found.</summary>
public sealed record PluginManifestValidationResult(PluginManifest? Manifest, IReadOnlyList<PluginDiagnostic> Diagnostics, bool IsCompatible)
{
    /// <summary>User-facing reason when <see cref="IsCompatible"/> is false.</summary>
    public string? IncompatibilityReason { get; init; }

    /// <summary>The id read from the manifest when it was a string (even if invalid or other fields failed).</summary>
    public string? RawId { get; init; }

    /// <summary>True when the manifest declares a manifestVersion newer than this app supports.</summary>
    public bool IsNewerManifestVersion { get; init; }

    public bool IsValid => Manifest != null && !Diagnostics.Any(d => d.Severity == PluginDiagnosticSeverity.Error);
    public IEnumerable<PluginDiagnostic> Errors => Diagnostics.Where(d => d.Severity == PluginDiagnosticSeverity.Error);
    public IEnumerable<PluginDiagnostic> Warnings => Diagnostics.Where(d => d.Severity == PluginDiagnosticSeverity.Warning);
}

/// <summary>Result of <c>PluginCompatibility.Check</c>. <see cref="Reason"/> is a user-facing sentence when incompatible.</summary>
public sealed record PluginCompatibilityResult(bool IsCompatible, string? Reason)
{
    public static PluginCompatibilityResult Compatible { get; } = new(true, null);
}

/// <summary>One discovered plugin folder (valid or not).</summary>
public sealed record PluginDescriptor(
    string FolderPath,
    PluginSource Source,
    PluginManifest? Manifest,
    IReadOnlyList<PluginDiagnostic> Diagnostics,
    string? ContentHash,
    PluginState State,
    string? StateReason)
{
    public string Key => Manifest?.Id ?? ("folder:" + FolderPath);

    public bool IsValid => Manifest != null && !Diagnostics.Any(d => d.Severity == PluginDiagnosticSeverity.Error);

    public bool IsBundled => Source == PluginSource.Bundled;

    /// <summary>States whose enable toggle is on (Enabled, Faulted, Suspended).</summary>
    public bool IsEnabledState => State is PluginState.Enabled or PluginState.Faulted or PluginState.Suspended;

    /// <summary>Folder name (last path segment, either separator style).</summary>
    public string FolderName
    {
        get
        {
            var trimmed = FolderPath.TrimEnd('/', '\\');
            var index = trimmed.LastIndexOfAny(new[] { '/', '\\' });
            return index >= 0 ? trimmed.Substring(index + 1) : trimmed;
        }
    }
}

/// <summary>The two discovery roots (bundled first, then user). Either may be null or missing on disk.</summary>
public sealed record PluginDiscoveryRoots(string? BundledPluginsFolder, string? UserPluginsFolder);

/// <summary>One recorded fault: UTC time + short code (never a message).</summary>
public sealed record PluginFaultRecord(DateTimeOffset Utc, string Code);

/// <summary>Persisted per-plugin state (one entry of <c>plugins-state.json</c>).</summary>
public sealed record PluginStateRecord(
    bool Enabled,
    PluginSource Source,
    IReadOnlyList<string> GrantedPermissions,
    string? GrantedHash,
    DateTimeOffset? InstalledUtc,
    DateTimeOffset UpdatedUtc,
    IReadOnlyList<PluginFaultRecord> Faults)
{
    /// <summary>Set when discovery last found no folder for this id; records missing for 30 days are pruned.</summary>
    public DateTimeOffset? MissingSinceUtc { get; init; }
}

/// <summary>Read-only view of <c>plugins-state.json</c> used by discovery.</summary>
public sealed class PluginStateSnapshot
{
    public PluginStateSnapshot(IReadOnlyDictionary<string, PluginStateRecord>? records, bool isReadOnly = false)
    {
        Records = records ?? new Dictionary<string, PluginStateRecord>(StringComparer.Ordinal);
        IsReadOnly = isReadOnly;
    }

    public static PluginStateSnapshot Empty { get; } = new(null);

    public IReadOnlyDictionary<string, PluginStateRecord> Records { get; }

    /// <summary>True when the file was written by a newer version (nothing may be saved).</summary>
    public bool IsReadOnly { get; }

    public PluginStateRecord? Get(string id) => Records.TryGetValue(id, out var record) ? record : null;
}
