using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Pure id / contribution id / extension / path-segment rules for plugins (spec §3.2.2, C30).
/// </summary>
public static class PluginIdRules
{
    public const int MinIdLength = 3;
    public const int MaxIdLength = 64;

    public const string IdPattern = @"^[a-z0-9]+(?:-[a-z0-9]+)*(?:\.[a-z0-9]+(?:-[a-z0-9]+)*)+$";
    public const string ContributionIdPattern = "^[a-z0-9][a-z0-9-]{0,39}$";
    public const string ExtensionPattern = @"^\.[a-z0-9]{1,10}(\.[a-z0-9]{1,10})?$";
    public const string SecretNamePattern = "^[a-z0-9][a-z0-9-]{0,31}$";

    /// <summary>Prefix reserved for plugins bundled with the app.</summary>
    public const string ReservedBundledPrefix = "com.mermaiddiagram.";

    private static readonly Regex IdRegex = new(IdPattern, RegexOptions.CultureInvariant);
    private static readonly Regex ContributionIdRegex = new(ContributionIdPattern, RegexOptions.CultureInvariant);
    private static readonly Regex ExtensionRegex = new(ExtensionPattern, RegexOptions.CultureInvariant);
    private static readonly Regex SecretNameRegex = new(SecretNamePattern, RegexOptions.CultureInvariant);

    /// <summary>First segments that no plugin may use.</summary>
    public static IReadOnlyList<string> ReservedFirstSegments { get; } = new[] { "mdd", "app", "host", "builtin" };

    /// <summary>Windows device names (C30); refused as any dot-separated id segment and as any path segment base name.</summary>
    public static IReadOnlyList<string> DeviceNames { get; } = new[]
    {
        "con", "prn", "aux", "nul",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    };

    private static readonly HashSet<string> DeviceNameSet = new(DeviceNames, StringComparer.OrdinalIgnoreCase);

    /// <summary>Format only: length 3–64 and the reverse-DNS regex.</summary>
    public static bool IsValidIdFormat(string? id) =>
        id != null && id.Length >= MinIdLength && id.Length <= MaxIdLength && IdRegex.IsMatch(id);

    /// <summary>True if the id has a device-name segment (case-insensitive) or a reserved first segment.</summary>
    public static bool HasReservedSegment(string? id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        var segments = id.Split('.');
        if (Contains(ReservedFirstSegments, segments[0])) return true;
        foreach (var segment in segments)
        {
            if (DeviceNameSet.Contains(segment)) return true;
        }
        return false;
    }

    /// <summary>True if the id starts with the prefix reserved for bundled plugins.</summary>
    public static bool IsReservedForBundled(string? id) =>
        id != null && id.StartsWith(ReservedBundledPrefix, StringComparison.Ordinal);

    /// <summary>
    /// Full id check. Returns null when valid, else the diagnostic code (<c>E-ID-FORMAT</c> or <c>E-ID-RESERVED</c>).
    /// <paramref name="isBundled"/> allows the reserved <c>com.mermaiddiagram.</c> prefix.
    /// </summary>
    public static string? Validate(string? id, bool isBundled)
    {
        if (!IsValidIdFormat(id)) return "E-ID-FORMAT";
        if (HasReservedSegment(id)) return "E-ID-RESERVED";
        if (!isBundled && IsReservedForBundled(id)) return "E-ID-RESERVED";
        return null;
    }

    public static bool IsValid(string? id, bool isBundled) => Validate(id, isBundled) == null;

    public static bool IsValidContributionId(string? id) => id != null && ContributionIdRegex.IsMatch(id);

    /// <summary>Lowercase extension with a leading dot, at most two parts (".drawio", ".drawio.svg").</summary>
    public static bool IsValidExtension(string? extension) => extension != null && ExtensionRegex.IsMatch(extension);

    public static bool IsValidSecretName(string? name) => name != null && SecretNameRegex.IsMatch(name);

    /// <summary>True if a file or folder name is a Windows device name, with or without an extension ("con", "NUL.txt", "com1.plugin").</summary>
    public static bool IsDeviceName(string? segment)
    {
        if (string.IsNullOrEmpty(segment)) return false;
        var dot = segment.IndexOf('.');
        var baseName = (dot >= 0 ? segment.Substring(0, dot) : segment).TrimEnd(' ');
        return DeviceNameSet.Contains(baseName);
    }

    /// <summary>Namespaced command id <c>&lt;pluginId&gt;/&lt;commandId&gt;</c>.</summary>
    public static string CommandKey(string pluginId, string commandId) => pluginId + "/" + commandId;

    /// <summary>Plugin theme preset id <c>plugin:&lt;pluginId&gt;:&lt;themeId&gt;</c>.</summary>
    public static string ThemePresetId(string pluginId, string themeId) => "plugin:" + pluginId + ":" + themeId;

    /// <summary>
    /// Icon pack id for a plugin pack (C20): <c>plg-</c> + first 8 lowercase hex chars of SHA-256(<c>pluginId/packId</c>).
    /// </summary>
    public static string IconPackId(string pluginId, string packId)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(pluginId + "/" + packId));
        return "plg-" + Convert.ToHexString(bytes, 0, 4).ToLowerInvariant();
    }

    /// <summary>
    /// Validates a manifest-relative path (entry, theme file, icon pack folder, icon): not empty, ≤ 200 chars,
    /// no NUL/control chars, no rooted/drive/UNC form, no ':' (ADS), no '.'/'..' segment, no empty segment,
    /// no trailing dot/space segment, no device-name segment. Accepts '/' and '\'. Returns the segments on success.
    /// </summary>
    public static bool TryNormalizeRelativePath(string? path, out IReadOnlyList<string> segments)
    {
        segments = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(path) || path.Length > 200) return false;
        foreach (var c in path)
        {
            if (char.IsControl(c) || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|') return false;
        }
        var normalized = path.Replace('\\', '/');
        if (normalized.StartsWith("/", StringComparison.Ordinal)) return false;

        var parts = normalized.Split('/');
        var list = new List<string>(parts.Length);
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            // Allow a single trailing separator for folders ("icons/").
            if (part.Length == 0 && i == parts.Length - 1 && i > 0) continue;
            if (part.Length == 0 || part == "." || part == "..") return false;
            if (part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal) || part.StartsWith(" ", StringComparison.Ordinal)) return false;
            if (IsDeviceName(part)) return false;
            list.Add(part);
        }
        if (list.Count == 0 || list.Count > 16) return false;
        segments = list;
        return true;
    }

    private static bool Contains(IReadOnlyList<string> list, string value)
    {
        foreach (var item in list)
        {
            if (string.Equals(item, value, StringComparison.Ordinal)) return true;
        }
        return false;
    }
}
