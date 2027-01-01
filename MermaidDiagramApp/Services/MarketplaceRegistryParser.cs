using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Validates a marketplace registry (<c>registry/v1/plugins.json</c>, spec §7.1). Pure and never throws:
/// ≤ 1 MB and ≤ 500 entries; ids via <see cref="PluginIdRules"/> (the <c>com.mermaiddiagram.</c> prefix only with
/// <c>"bundled": true</c>); SemVer versions; <c>sha256</c> = 64 lowercase hex; <c>download</c> must be https on a
/// <see cref="MarketplaceRegistryClient.AllowedHosts"/> host; <c>homepage</c> must be https (any host, it is only
/// opened through the guarded launcher); permissions from <see cref="PluginPermissionCatalog"/> and valid for the tier;
/// categories from <see cref="PluginManifestParser.ContributionKindNames"/>; tier web|sidecar. Invalid entries are
/// dropped with a diagnostic; unknown properties are ignored (forward compatibility).
/// </summary>
public static class MarketplaceRegistryParser
{
    public const int MaxBytes = 1024 * 1024;
    public const int MaxEntries = 500;
    public const int SupportedRegistryVersion = 1;
    public const int MaxNameLength = 100;
    public const int MaxPublisherLength = 100;
    public const int MaxDescriptionLength = 2000;
    public const int MaxUrlLength = 2048;

    /// <summary>Largest package the catalog may announce (the downloader's hard cap).</summary>
    public const long MaxPackageSize = 50L * 1024 * 1024;

    public const string Sha256Pattern = "^[0-9a-f]{64}$";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly Regex Sha256Regex = new(Sha256Pattern, RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex DateRegex = new(@"^\d{4}-\d{2}-\d{2}$", RegexOptions.CultureInvariant, RegexTimeout);

    /// <summary>Parses and validates registry JSON. Never throws; a null/empty/oversized/malformed text gives an empty, unusable catalog.</summary>
    public static MarketplaceParseResult Parse(string? json)
    {
        var diagnostics = new List<MarketplaceDiagnostic>();
        try
        {
            return ParseCore(json, diagnostics);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            diagnostics.Add(Error("E-INTERNAL", "$", "The catalog could not be read."));
            return new MarketplaceParseResult(MarketplaceCatalog.Empty, diagnostics, false);
        }
    }

    /// <summary>True when <paramref name="value"/> is 64 lowercase hex characters.</summary>
    public static bool IsValidSha256(string? value)
    {
        if (value == null || value.Length != 64) return false;
        try
        {
            return Sha256Regex.IsMatch(value);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    /// <summary>True for an absolute https URL without user info on the default port (any host).</summary>
    public static bool IsHttpsUrl(string? url) =>
        url != null && url.Length <= MaxUrlLength
        && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)
        && string.IsNullOrEmpty(uri.UserInfo) && uri.IsDefaultPort && !string.IsNullOrEmpty(uri.Host);

    private static MarketplaceParseResult ParseCore(string? json, List<MarketplaceDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            diagnostics.Add(Error("E-EMPTY", "$", "The catalog is empty."));
            return Unusable(diagnostics);
        }
        if (json.Length > MaxBytes || Encoding.UTF8.GetByteCount(json) > MaxBytes)
        {
            diagnostics.Add(Error("E-TOO-LARGE", "$", "The catalog is larger than 1 MB."));
            return Unusable(diagnostics);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
        }
        catch (JsonException)
        {
            diagnostics.Add(Error("E-JSON", "$", "The catalog is not valid JSON."));
            return Unusable(diagnostics);
        }
        catch (ArgumentException)
        {
            diagnostics.Add(Error("E-JSON", "$", "The catalog is not valid JSON."));
            return Unusable(diagnostics);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                diagnostics.Add(Error("E-TYPE", "$", "The catalog must be a JSON object."));
                return Unusable(diagnostics);
            }

            if (!root.TryGetProperty("registryVersion", out var versionElement) || versionElement.ValueKind != JsonValueKind.Number
                || !versionElement.TryGetInt32(out var registryVersion) || registryVersion < 1)
            {
                diagnostics.Add(Error("E-REGISTRY-VERSION", "$.registryVersion", "'registryVersion' must be a positive integer."));
                return Unusable(diagnostics);
            }
            if (registryVersion > SupportedRegistryVersion)
            {
                diagnostics.Add(Error("E-REGISTRY-VERSION", "$.registryVersion", $"Registry version {registryVersion} needs a newer MermaidDiagram."));
                return Unusable(diagnostics);
            }

            DateTimeOffset? generated = null;
            if (root.TryGetProperty("generated", out var generatedElement) && generatedElement.ValueKind != JsonValueKind.Null)
            {
                if (generatedElement.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(generatedElement.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                {
                    generated = parsed;
                }
                else
                {
                    diagnostics.Add(Warning("W-GENERATED", "$.generated", "'generated' is not an ISO 8601 date; ignored."));
                }
            }

            if (!root.TryGetProperty("plugins", out var plugins) || plugins.ValueKind != JsonValueKind.Array)
            {
                diagnostics.Add(Error("E-PLUGINS", "$.plugins", "'plugins' must be a list."));
                return Unusable(diagnostics);
            }

            var entries = new List<MarketplaceEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var index = 0;
            foreach (var item in plugins.EnumerateArray())
            {
                var path = "$.plugins[" + index.ToString(CultureInfo.InvariantCulture) + "]";
                if (index >= MaxEntries)
                {
                    diagnostics.Add(Error("E-TOO-MANY", path, $"The catalog lists more than {MaxEntries} plugins; the rest are ignored."));
                    break;
                }
                index++;

                var entry = ParseEntry(item, path, diagnostics);
                if (entry == null) continue;
                if (!seen.Add(entry.Id))
                {
                    diagnostics.Add(Error("E-DUPLICATE", path + ".id", $"'{entry.Id}' is listed more than once; only the first is kept."));
                    continue;
                }
                entries.Add(entry);
            }

            return new MarketplaceParseResult(new MarketplaceCatalog(registryVersion, generated, entries), diagnostics, true);
        }
    }

    private static MarketplaceEntry? ParseEntry(JsonElement item, string path, List<MarketplaceDiagnostic> diagnostics)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(Error("E-TYPE", path, "A plugin entry must be an object."));
            return null;
        }

        var errors = diagnostics.Count(d => d.IsError);
        bool Failed() => diagnostics.Count(d => d.IsError) > errors;

        var bundled = ReadBool(item, "bundled", path, diagnostics);
        var verified = ReadBool(item, "verified", path, diagnostics);

        var id = ReadString(item, "id", path, diagnostics, required: true, maxLength: PluginIdRules.MaxIdLength + 1);
        if (id != null)
        {
            var code = PluginIdRules.Validate(id, bundled);
            if (code != null)
            {
                diagnostics.Add(Error("E-ID", path + ".id",
                    code == "E-ID-RESERVED" && PluginIdRules.IsReservedForBundled(id)
                        ? $"'{id}' uses the prefix reserved for plugins bundled with MermaidDiagram."
                        : $"'{id}' is not a valid plugin id."));
            }
        }

        var name = ReadString(item, "name", path, diagnostics, required: true, maxLength: MaxNameLength);
        var publisher = ReadString(item, "publisher", path, diagnostics, required: true, maxLength: MaxPublisherLength);
        var description = ReadString(item, "description", path, diagnostics, required: false, maxLength: MaxDescriptionLength) ?? string.Empty;

        // Tier
        var tier = PluginTier.Web;
        var tierText = ReadString(item, "tier", path, diagnostics, required: true, maxLength: 16);
        if (tierText != null)
        {
            if (string.Equals(tierText, "web", StringComparison.Ordinal)) tier = PluginTier.Web;
            else if (string.Equals(tierText, "sidecar", StringComparison.Ordinal)) tier = PluginTier.Sidecar;
            else diagnostics.Add(Error("E-TIER", path + ".tier", "'tier' must be \"web\" or \"sidecar\"."));
        }

        // Homepage (https, any host)
        var homepage = ReadString(item, "homepage", path, diagnostics, required: false, maxLength: MaxUrlLength);
        if (homepage != null && !IsHttpsUrl(homepage))
        {
            diagnostics.Add(Error("E-URL", path + ".homepage", "'homepage' must be an https URL."));
        }

        // Categories
        var categories = ReadStringList(item, "categories", path, diagnostics, 16);
        foreach (var category in categories)
        {
            if (!PluginManifestParser.ContributionKindNames.Contains(category, StringComparer.Ordinal))
            {
                diagnostics.Add(Error("E-CATEGORY", path + ".categories", $"Unknown category '{Shorten(category)}'."));
            }
        }

        // Permissions
        var permissions = ReadStringList(item, "permissions", path, diagnostics, PluginPermissionCatalog.MaxPermissions + 1);
        if (permissions.Count > PluginPermissionCatalog.MaxPermissions)
        {
            diagnostics.Add(Error("E-PERMISSIONS", path + ".permissions", $"At most {PluginPermissionCatalog.MaxPermissions} permissions are allowed."));
        }
        foreach (var permission in permissions)
        {
            if (!PluginPermissionCatalog.IsKnown(permission))
            {
                diagnostics.Add(Error("E-PERMISSION", path + ".permissions", $"Unknown permission '{Shorten(permission)}'."));
            }
            else if (tierText != null && !Failed() && !PluginPermissionCatalog.IsAllowedForTier(permission, tier))
            {
                diagnostics.Add(Error("E-PERMISSION-TIER", path + ".permissions", $"'{permission}' is not available to {tierText} plugins."));
            }
        }

        var latest = ParseLatest(item, path, bundled, diagnostics);

        if (Failed() || id == null || name == null || publisher == null || latest == null)
        {
            return null;
        }

        return new MarketplaceEntry(id, name, publisher, description, categories, tier, homepage, permissions, verified, bundled, latest);
    }

    private static MarketplaceRelease? ParseLatest(JsonElement item, string entryPath, bool bundled, List<MarketplaceDiagnostic> diagnostics)
    {
        var path = entryPath + ".latest";
        if (!item.TryGetProperty("latest", out var latest) || latest.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(Error("E-LATEST", path, "'latest' must be an object."));
            return null;
        }

        var errors = diagnostics.Count(d => d.IsError);

        SemVersion version = default;
        var versionText = ReadString(latest, "version", path, diagnostics, required: true, maxLength: 64);
        if (versionText != null && !SemVersion.TryParse(versionText, out version))
        {
            diagnostics.Add(Error("E-VERSION", path + ".version", $"'{Shorten(versionText)}' is not a valid version."));
        }

        var min = ReadOptionalVersion(latest, "minAppVersion", path, diagnostics);
        var max = ReadOptionalVersion(latest, "maxAppVersion", path, diagnostics);
        if (min is { } minV && max is { } maxV && minV > maxV)
        {
            diagnostics.Add(Error("E-APP-RANGE", path, "'minAppVersion' is higher than 'maxAppVersion'."));
        }

        string? download = null;
        string? sha = null;
        long size = 0;
        if (bundled)
        {
            if (HasNonNull(latest, "download") || HasNonNull(latest, "sha256"))
            {
                diagnostics.Add(Warning("W-BUNDLED-DOWNLOAD", path, "Bundled plugins are never downloaded; 'download' and 'sha256' are ignored."));
            }
            if (HasNonNull(latest, "size")) size = ReadSize(latest, path, diagnostics, required: false);
        }
        else
        {
            download = ReadString(latest, "download", path, diagnostics, required: true, maxLength: MaxUrlLength);
            if (download != null && !MarketplaceRegistryClient.IsAllowedUrl(download))
            {
                diagnostics.Add(Error("E-URL", path + ".download", "'download' must be an https URL on an allowed host."));
            }

            sha = ReadString(latest, "sha256", path, diagnostics, required: true, maxLength: 64);
            if (sha != null && !IsValidSha256(sha))
            {
                diagnostics.Add(Error("E-SHA256", path + ".sha256", "'sha256' must be 64 lowercase hex characters."));
            }

            size = ReadSize(latest, path, diagnostics, required: true);
        }

        string? released = null;
        var releasedText = ReadString(latest, "released", path, diagnostics, required: false, maxLength: 40, warnOnly: true);
        if (releasedText != null)
        {
            if (IsDate(releasedText)) released = releasedText;
            else diagnostics.Add(Warning("W-RELEASED", path + ".released", "'released' is not a yyyy-MM-dd date; ignored."));
        }

        if (diagnostics.Count(d => d.IsError) > errors || versionText == null) return null;
        return new MarketplaceRelease(version, min, max, download, sha, size, released);
    }

    private static long ReadSize(JsonElement latest, string path, List<MarketplaceDiagnostic> diagnostics, bool required)
    {
        if (!latest.TryGetProperty("size", out var element) || element.ValueKind == JsonValueKind.Null)
        {
            if (required) diagnostics.Add(Error("E-SIZE", path + ".size", "'size' is required."));
            return 0;
        }
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out var size) || size <= 0 || size > MaxPackageSize)
        {
            diagnostics.Add(Error("E-SIZE", path + ".size", "'size' must be a whole number of bytes between 1 and 50 MB."));
            return 0;
        }
        return size;
    }

    private static SemVersion? ReadOptionalVersion(JsonElement obj, string name, string path, List<MarketplaceDiagnostic> diagnostics)
    {
        if (!obj.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null) return null;
        if (element.ValueKind == JsonValueKind.String && SemVersion.TryParse(element.GetString(), out var version)) return version;
        diagnostics.Add(Error("E-VERSION", path + "." + name, $"'{name}' must be a version or null."));
        return null;
    }

    private static bool IsDate(string text)
    {
        try
        {
            return DateRegex.IsMatch(text)
                && DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static bool HasNonNull(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var element) && element.ValueKind != JsonValueKind.Null;

    private static bool ReadBool(JsonElement obj, string name, string path, List<MarketplaceDiagnostic> diagnostics)
    {
        if (!obj.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null) return false;
        if (element.ValueKind == JsonValueKind.True) return true;
        if (element.ValueKind == JsonValueKind.False) return false;
        diagnostics.Add(Error("E-TYPE", path + "." + name, $"'{name}' must be true or false."));
        return false;
    }

    private static string? ReadString(JsonElement obj, string name, string path, List<MarketplaceDiagnostic> diagnostics, bool required, int maxLength, bool warnOnly = false)
    {
        if (!obj.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            if (required) diagnostics.Add(Error("E-REQUIRED", path + "." + name, $"'{name}' is required."));
            return null;
        }
        if (element.ValueKind != JsonValueKind.String)
        {
            diagnostics.Add(warnOnly
                ? Warning("W-TYPE", path + "." + name, $"'{name}' must be a string; ignored.")
                : Error("E-TYPE", path + "." + name, $"'{name}' must be a string."));
            return null;
        }
        var value = (element.GetString() ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            if (required) diagnostics.Add(Error("E-REQUIRED", path + "." + name, $"'{name}' must not be empty."));
            return null;
        }
        if (value.Length > maxLength)
        {
            diagnostics.Add(warnOnly
                ? Warning("W-TOO-LONG", path + "." + name, $"'{name}' is too long; ignored.")
                : Error("E-TOO-LONG", path + "." + name, $"'{name}' is longer than {maxLength} characters."));
            return null;
        }
        foreach (var c in value)
        {
            if (char.IsControl(c) && c != '\n' && c != '\r' && c != '\t')
            {
                diagnostics.Add(warnOnly
                    ? Warning("W-CONTROL-CHAR", path + "." + name, $"'{name}' contains control characters; ignored.")
                    : Error("E-CONTROL-CHAR", path + "." + name, $"'{name}' contains control characters."));
                return null;
            }
        }
        return value;
    }

    private static IReadOnlyList<string> ReadStringList(JsonElement obj, string name, string path, List<MarketplaceDiagnostic> diagnostics, int maxItems)
    {
        if (!obj.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null) return Array.Empty<string>();
        if (element.ValueKind != JsonValueKind.Array)
        {
            diagnostics.Add(Error("E-TYPE", path + "." + name, $"'{name}' must be a list of strings."));
            return Array.Empty<string>();
        }
        var list = new List<string>();
        foreach (var value in element.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String)
            {
                diagnostics.Add(Error("E-TYPE", path + "." + name, $"'{name}' must be a list of strings."));
                return Array.Empty<string>();
            }
            var text = value.GetString() ?? string.Empty;
            if (!list.Contains(text, StringComparer.Ordinal)) list.Add(text);
            if (list.Count >= maxItems) break;
        }
        return list;
    }

    private static string Shorten(string text) => text.Length <= 40 ? text : text.Substring(0, 40) + "…";

    private static MarketplaceParseResult Unusable(List<MarketplaceDiagnostic> diagnostics) =>
        new(MarketplaceCatalog.Empty, diagnostics, false);

    private static MarketplaceDiagnostic Error(string code, string path, string message) =>
        new(code, MarketplaceDiagnosticSeverity.Error, path, message);

    private static MarketplaceDiagnostic Warning(string code, string path, string message) =>
        new(code, MarketplaceDiagnosticSeverity.Warning, path, message);
}
