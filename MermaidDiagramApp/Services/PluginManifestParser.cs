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
/// Strict, hand-written validator for <c>plugin.json</c> (spec §3.2, §3.3). Pure, static, never throws;
/// collects every diagnostic instead of stopping at the first. The JSON Schema file
/// (<c>Assets/plugin-manifest.schema.json</c>) is documentation; this class is authoritative.
/// </summary>
public static class PluginManifestParser
{
    public const string ManifestFileName = "plugin.json";
    public const int MaxManifestBytes = 64 * 1024;
    public const int MaxDepth = 16;
    public const int MaxNameLength = 60;
    public const int MaxDescriptionLength = 500;
    public const int MaxLicenseLength = 60;
    public const int MaxHomepageLength = 300;
    public const int MaxVersionLength = 32;
    public const int MaxPathLength = 200;
    public const int MaxContributionsPerKind = 20;
    public const int MaxCategoryLength = 30;
    public const int MaxImporterExtensions = 8;
    public const long MaxWebEntryBytes = 2L * 1024 * 1024;
    public const long MaxSidecarEntryBytes = 200L * 1024 * 1024;
    public const long MaxThemeFileBytes = 64 * 1024;
    public const long MaxIconBytes = 64 * 1024;
    public const int MaxIconPixels = 256;
    public const int MaxSidecarArgs = 16;
    public const int MaxSidecarArgLength = 256;
    public const int MaxSidecarSecrets = 8;
    public const int MinRequestTimeoutMs = 1000;
    public const int MaxRequestTimeoutMs = 120000;

    /// <summary>Strict SemVer 2.0 (three numeric parts, optional pre-release and build metadata).</summary>
    public const string SemVerPattern = @"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$";

    public static IReadOnlyList<string> Tiers { get; } = new[] { "web", "sidecar" };
    public static IReadOnlyList<string> Activations { get; } = new[] { "onUse", "startup" };
    public static IReadOnlyList<string> LinterRunOnValues { get; } = new[] { "check", "render" };
    public static IReadOnlyList<string> CommandWhenValues { get; } = new[] { "always", "diagram", "bridgeActive" };

    /// <summary>Contribution kinds as they appear in <c>contributes</c>.</summary>
    public static IReadOnlyList<string> ContributionKindNames { get; } = new[] { "importers", "exporters", "linters", "themes", "iconPacks", "commands", "overlays" };

    /// <summary>Diagram types accepted in <c>diagramTypes</c> (<c>*</c> = all).</summary>
    public static IReadOnlyList<string> DiagramTypes { get; } = new[]
    {
        "*", "flowchart", "sequence", "er", "class", "state", "gantt", "pie", "mindmap", "timeline", "gitgraph",
        "architecture", "block", "c4", "quadrant", "sankey", "xychart", "journey", "requirement", "kanban", "packet", "radar", "treemap",
    };

    /// <summary>Top-level property names (anything else → <c>W-UNKNOWN-PROPERTY</c>).</summary>
    public static IReadOnlyList<string> TopLevelProperties { get; } = new[]
    {
        "$schema", "manifestVersion", "id", "name", "version", "publisher", "description", "license", "homepage", "icon",
        "tier", "entry", "activation", "minAppVersion", "maxAppVersion", "permissions", "sidecar", "contributes",
    };

    /// <summary>Required top-level properties.</summary>
    public static IReadOnlyList<string> RequiredProperties { get; } = new[]
    {
        "manifestVersion", "id", "name", "version", "publisher", "tier", "minAppVersion", "permissions", "contributes",
    };

    private static readonly Regex SemVerRegex = new(SemVerPattern, RegexOptions.CultureInvariant);
    private static readonly Regex SimplePropertyName = new("^[A-Za-z_$][A-Za-z0-9_$]*$", RegexOptions.CultureInvariant);
    private static readonly Regex PlaceholderRegex = new(@"\{[^{}]*\}", RegexOptions.CultureInvariant);

    private static readonly string[] SidecarProperties = { "args", "protocolVersion", "requestTimeoutMs", "secrets" };
    private static readonly string[] SecretProperties = { "name", "label" };
    private static readonly string[] ImporterProperties = { "id", "label", "extensions", "sniff", "binary" };
    private static readonly string[] ExporterProperties = { "id", "label", "extension", "diagramTypes", "binary" };
    private static readonly string[] LinterProperties = { "id", "label", "diagramTypes", "runOn" };
    private static readonly string[] ThemeProperties = { "id", "label", "file" };
    private static readonly string[] IconPackProperties = { "id", "label", "folder" };
    private static readonly string[] CommandProperties = { "id", "title", "category", "when" };
    private static readonly string[] OverlayProperties = { "id", "label", "diagramTypes" };

    /// <summary>Kind names as used in messages ("Two exporters use the id …").</summary>
    public static string KindPlural(PluginContributionKind kind) => kind switch
    {
        PluginContributionKind.Importer => "importers",
        PluginContributionKind.Exporter => "exporters",
        PluginContributionKind.Linter => "linters",
        PluginContributionKind.Theme => "themes",
        PluginContributionKind.IconPack => "iconPacks",
        PluginContributionKind.Command => "commands",
        PluginContributionKind.Overlay => "overlays",
        _ => "contributions",
    };

    /// <summary>Parses and validates a user plugin manifest.</summary>
    public static PluginManifestValidationResult Parse(string? json, string pluginFolder, IPluginFileProbe files, SemVersion appVersion) =>
        Parse(json, pluginFolder, files, appVersion, PluginSource.User);

    /// <summary>
    /// Parses and validates a manifest. <paramref name="source"/> = <see cref="PluginSource.Bundled"/> allows the
    /// reserved <c>com.mermaiddiagram.</c> prefix. Never throws.
    /// </summary>
    public static PluginManifestValidationResult Parse(string? json, string pluginFolder, IPluginFileProbe files, SemVersion appVersion, PluginSource source)
    {
        var context = new Context(pluginFolder ?? string.Empty, files, source);
        try
        {
            return ParseCore(json, context, appVersion);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            context.Error("E-JSON", "$", "plugin.json couldn't be read.");
            return new PluginManifestValidationResult(null, context.Diagnostics, false);
        }
    }

    /// <summary>True if <paramref name="text"/> contains a control character (other than allowed newlines) or a bidi override.</summary>
    public static bool HasForbiddenCharacters(string text, bool allowNewlines)
    {
        foreach (var c in text)
        {
            if (allowNewlines && (c == '\n' || c == '\r' || c == '\t')) continue;
            if (char.IsControl(c)) return true;
            if (IsBidiOverride(c)) return true;
            if (c == '\u2028' || c == '\u2029') return true;
        }
        return false;
    }

    public static bool IsBidiOverride(char c) => (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069');

    /// <summary>Strict SemVer 2.0 check followed by <see cref="SemVersion.TryParse"/>.</summary>
    public static bool TryParseStrictVersion(string? text, out SemVersion version)
    {
        version = default;
        if (text == null || text.Length > MaxVersionLength || !SemVerRegex.IsMatch(text)) return false;
        return SemVersion.TryParse(text, out version);
    }

    /// <summary>Absolute https URL without userinfo, ≤ 300 chars.</summary>
    public static bool IsValidHomepage(string? url)
    {
        if (string.IsNullOrEmpty(url) || url.Length > MaxHomepageLength) return false;
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
        if (HasForbiddenCharacters(url, allowNewlines: false) || url.Any(char.IsWhiteSpace)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        return uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo) && !string.IsNullOrEmpty(uri.Host);
    }

    /// <summary>Formats a JSON path segment: <c>$.a.b</c> for simple names, <c>$['a b']</c> otherwise.</summary>
    public static string Child(string path, string name) =>
        SimplePropertyName.IsMatch(name) ? path + "." + name : path + "['" + name.Replace("'", "\\'") + "']";

    public static string Index(string path, int index) => path + "[" + index.ToString(CultureInfo.InvariantCulture) + "]";

    private static PluginManifestValidationResult ParseCore(string? json, Context ctx, SemVersion appVersion)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            ctx.Error("E-JSON", "$", "plugin.json is empty.");
            return new PluginManifestValidationResult(null, ctx.Diagnostics, false);
        }
        if (json.Length > MaxManifestBytes || Encoding.UTF8.GetByteCount(json) > MaxManifestBytes)
        {
            ctx.Error("E-TOO-LARGE", "$", "plugin.json is larger than 64 KB.");
            return new PluginManifestValidationResult(null, ctx.Diagnostics, false);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                MaxDepth = MaxDepth,
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (JsonException ex)
        {
            var line = (ex.LineNumber ?? 0) + 1;
            var column = (ex.BytePositionInLine ?? 0) + 1;
            var message = ex.Message.Contains("depth", StringComparison.OrdinalIgnoreCase)
                ? $"plugin.json is nested too deeply (more than {MaxDepth} levels)."
                : $"plugin.json isn't valid JSON (line {line.ToString(CultureInfo.InvariantCulture)}, column {column.ToString(CultureInfo.InvariantCulture)}).";
            ctx.Error("E-JSON", "$", message);
            return new PluginManifestValidationResult(null, ctx.Diagnostics, false);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                ctx.Error("E-TYPE", "$", "plugin.json must contain a JSON object.");
                return new PluginManifestValidationResult(null, ctx.Diagnostics, false);
            }

            CheckDuplicates(root, "$", ctx);
            return ParseRoot(root, ctx, appVersion);
        }
    }

    private static void CheckDuplicates(JsonElement element, string path, Context ctx)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    ctx.Error("E-DUPLICATE-PROPERTY", Child(path, property.Name), $"'{Display(property.Name)}' appears twice.");
                }
                CheckDuplicates(property.Value, Child(path, property.Name), ctx);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var item in element.EnumerateArray())
            {
                CheckDuplicates(item, Index(path, i++), ctx);
            }
        }
    }

    private static PluginManifestValidationResult ParseRoot(JsonElement root, Context ctx, SemVersion appVersion)
    {
        var props = Properties(root, "$", TopLevelProperties, ctx);

        foreach (var required in RequiredProperties)
        {
            if (!props.ContainsKey(required)) ctx.Error("E-MISSING", Child("$", required), $"'{required}' is required.");
        }

        // manifestVersion
        var manifestVersion = 0;
        var manifestVersionOk = false;
        if (props.TryGetValue("manifestVersion", out var mv))
        {
            if (mv.ValueKind == JsonValueKind.Number && mv.TryGetInt32(out var value) && value >= 1)
            {
                manifestVersion = value;
                manifestVersionOk = true;
            }
            else
            {
                ctx.Error("E-TYPE", "$.manifestVersion", "'manifestVersion' must be a whole number (1).");
            }
        }
        var isNewer = manifestVersionOk && manifestVersion > PluginCompatibility.SupportedManifestVersion;

        // id
        string? id = null;
        string? rawId = null;
        if (props.TryGetValue("id", out var idElement))
        {
            if (idElement.ValueKind != JsonValueKind.String)
            {
                ctx.Error("E-TYPE", "$.id", "'id' must be a string.");
            }
            else
            {
                rawId = idElement.GetString();
                var code = PluginIdRules.Validate(rawId, ctx.Source == PluginSource.Bundled);
                if (code == "E-ID-FORMAT")
                {
                    ctx.Error(code, "$.id", "The id must look like 'publisher.plugin-name' (lowercase letters, digits, '-' and '.').");
                }
                else if (code == "E-ID-RESERVED")
                {
                    var message = PluginIdRules.HasReservedSegment(rawId)
                        ? $"The id '{Display(rawId!)}' uses a reserved or device name (such as 'con', 'nul', 'com1', 'mdd' or 'app')."
                        : "Ids starting with 'com.mermaiddiagram.' are reserved for built-in plugins.";
                    ctx.Error(code, "$.id", message);
                }
                else
                {
                    id = rawId;
                }
            }
        }

        var name = ReadText(props, "name", "$", MaxNameLength, required: true, allowNewlines: false, ctx);
        var publisher = ReadText(props, "publisher", "$", MaxNameLength, required: true, allowNewlines: false, ctx);
        var description = ReadText(props, "description", "$", MaxDescriptionLength, required: false, allowNewlines: true, ctx, allowEmpty: true);
        var license = ReadText(props, "license", "$", MaxLicenseLength, required: false, allowNewlines: false, ctx, allowEmpty: true);

        SemVersion? version = ReadVersion(props, "version", ctx);
        SemVersion? minApp = ReadVersion(props, "minAppVersion", ctx);
        SemVersion? maxApp = ReadVersion(props, "maxAppVersion", ctx);
        if (minApp is { } minV && maxApp is { } maxV && maxV < minV)
        {
            ctx.Error("E-APP-RANGE", "$.maxAppVersion", "'maxAppVersion' is lower than 'minAppVersion'.");
        }

        // homepage
        string? homepage = null;
        if (props.TryGetValue("homepage", out var hp))
        {
            if (hp.ValueKind != JsonValueKind.String)
            {
                ctx.Error("E-TYPE", "$.homepage", "'homepage' must be a string.");
            }
            else if (!IsValidHomepage(hp.GetString()))
            {
                ctx.Error("E-URL", "$.homepage", "'homepage' must be an https:// address.");
            }
            else
            {
                homepage = hp.GetString();
            }
        }

        // tier
        PluginTier? tier = null;
        if (props.TryGetValue("tier", out var tierElement))
        {
            var t = tierElement.ValueKind == JsonValueKind.String ? tierElement.GetString() : null;
            if (t == "web") tier = PluginTier.Web;
            else if (t == "sidecar") tier = PluginTier.Sidecar;
            else ctx.Error("E-TIER", "$.tier", "'tier' must be 'web' or 'sidecar'.");
        }

        // activation
        var activation = PluginActivation.OnUse;
        if (props.TryGetValue("activation", out var act))
        {
            var a = act.ValueKind == JsonValueKind.String ? act.GetString() : null;
            if (a == "onUse") activation = PluginActivation.OnUse;
            else if (a == "startup")
            {
                activation = PluginActivation.Startup;
                if (tier == PluginTier.Sidecar) ctx.Error("E-TIER", "$.activation", "'activation: startup' only applies to web plugins.");
            }
            else ctx.Error("E-TYPE", "$.activation", "'activation' must be 'onUse' or 'startup'.");
        }

        // permissions
        var permissions = new List<string>();
        if (props.TryGetValue("permissions", out var perms))
        {
            if (perms.ValueKind != JsonValueKind.Array)
            {
                ctx.Error("E-TYPE", "$.permissions", "'permissions' must be a list of strings.");
            }
            else
            {
                if (perms.GetArrayLength() > PluginPermissionCatalog.MaxPermissions)
                {
                    ctx.Error("E-TYPE", "$.permissions", $"A plugin can request at most {PluginPermissionCatalog.MaxPermissions} permissions.");
                }
                var i = 0;
                foreach (var p in perms.EnumerateArray())
                {
                    var path = Index("$.permissions", i++);
                    if (p.ValueKind != JsonValueKind.String)
                    {
                        ctx.Error("E-TYPE", path, "'permissions' must be a list of strings.");
                        continue;
                    }
                    var permission = p.GetString()!;
                    if (!PluginPermissionCatalog.TryGet(permission, out var info))
                    {
                        ctx.Error("E-PERMISSION-UNKNOWN", path, $"Unknown permission '{Display(permission)}'.");
                        continue;
                    }
                    if (permissions.Contains(permission, StringComparer.Ordinal))
                    {
                        ctx.Error("E-TYPE", path, $"'{permission}' is listed twice.");
                        continue;
                    }
                    if (tier is { } pt && !info.AllowsTier(pt))
                    {
                        var only = info.Tiers == PluginTierMask.Sidecar ? "sidecar" : "web";
                        ctx.Error("E-PERMISSION-TIER", path, $"'{permission}' is only available to {only} plugins.");
                    }
                    permissions.Add(permission);
                }
            }
        }

        // contributes
        var contributions = PluginContributions.Empty;
        if (props.TryGetValue("contributes", out var contributes))
        {
            if (contributes.ValueKind != JsonValueKind.Object)
            {
                ctx.Error("E-TYPE", "$.contributes", "'contributes' must be an object.");
            }
            else
            {
                contributions = ParseContributions(contributes, permissions, activation, ctx);
            }
        }

        // sidecar
        PluginSidecarSpec? sidecar = null;
        if (props.TryGetValue("sidecar", out var sidecarElement))
        {
            if (tier == PluginTier.Web)
            {
                ctx.Error("E-TIER", "$.sidecar", "'sidecar' settings only apply to sidecar plugins.");
            }
            else if (sidecarElement.ValueKind != JsonValueKind.Object)
            {
                ctx.Error("E-TYPE", "$.sidecar", "'sidecar' must be an object.");
            }
            else
            {
                sidecar = ParseSidecar(sidecarElement, permissions, ctx);
            }
        }
        if (tier == PluginTier.Sidecar && sidecar == null && !props.ContainsKey("sidecar"))
        {
            sidecar = PluginSidecarSpec.Default;
        }

        // entry
        string? entry = null;
        var needsEntry = contributions.HasCodeContributions || tier == PluginTier.Sidecar;
        if (props.TryGetValue("entry", out var entryElement))
        {
            if (entryElement.ValueKind != JsonValueKind.String)
            {
                ctx.Error("E-TYPE", "$.entry", "'entry' must be a string.");
            }
            else
            {
                entry = CheckEntry(entryElement.GetString()!, tier, ctx) ? entryElement.GetString() : null;
            }
        }
        else if (needsEntry)
        {
            var what = tier == PluginTier.Sidecar ? "is a sidecar plugin" : "contributes " + FirstCodeKind(contributions);
            ctx.Error("E-ENTRY-REQUIRED", "$.entry", $"This plugin {what}, so it needs an 'entry' file.");
        }

        // icon
        string? icon = null;
        if (props.TryGetValue("icon", out var iconElement))
        {
            if (iconElement.ValueKind != JsonValueKind.String)
            {
                ctx.Error("E-TYPE", "$.icon", "'icon' must be a string.");
            }
            else if (CheckIcon(iconElement.GetString()!, ctx))
            {
                icon = iconElement.GetString();
            }
        }

        var compatibility = manifestVersionOk
            ? PluginCompatibility.Check(manifestVersion, minApp, maxApp, appVersion)
            : PluginCompatibilityResult.Compatible;
        var isCompatible = manifestVersionOk && compatibility.IsCompatible;

        PluginManifest? manifest = null;
        if (!ctx.HasErrors && id != null && name != null && publisher != null && version is { } ver && minApp is { } min && tier is { } tr)
        {
            manifest = new PluginManifest(manifestVersion, id, name, ver, publisher, description, license, homepage, icon, tr, entry,
                activation, min, maxApp, permissions, contributions, tr == PluginTier.Sidecar ? sidecar ?? PluginSidecarSpec.Default : null);
        }

        return new PluginManifestValidationResult(manifest, ctx.Diagnostics, isCompatible)
        {
            IncompatibilityReason = compatibility.IsCompatible ? null : compatibility.Reason,
            RawId = rawId,
            IsNewerManifestVersion = isNewer,
        };
    }

    private static string FirstCodeKind(PluginContributions c)
    {
        if (c.Commands.Count > 0) return "commands";
        if (c.Importers.Count > 0) return "importers";
        if (c.Exporters.Count > 0) return "exporters";
        if (c.Linters.Count > 0) return "linters";
        return "overlays";
    }

    private static PluginContributions ParseContributions(JsonElement contributes, List<string> permissions, PluginActivation activation, Context ctx)
    {
        var kinds = Properties(contributes, "$.contributes", ContributionKindNames, ctx);

        var importers = ParseKind(kinds, "importers", PluginContributionKind.Importer, ImporterProperties, ctx, (item, path, id, label) =>
        {
            var extensions = new List<string>();
            if (item.TryGetValue("extensions", out var exts))
            {
                if (exts.ValueKind != JsonValueKind.Array)
                {
                    ctx.Error("E-TYPE", Child(path, "extensions"), "'extensions' must be a list of strings.");
                }
                else
                {
                    var count = exts.GetArrayLength();
                    if (count < 1 || count > MaxImporterExtensions)
                    {
                        ctx.Error("E-CONTRIBUTION-VALUE", Child(path, "extensions"), $"An importer needs 1 to {MaxImporterExtensions} extensions.");
                    }
                    var i = 0;
                    foreach (var e in exts.EnumerateArray())
                    {
                        var ep = Index(Child(path, "extensions"), i++);
                        var ext = ReadExtension(e, ep, ctx);
                        if (ext == null) continue;
                        if (extensions.Contains(ext, StringComparer.Ordinal))
                        {
                            ctx.Error("E-CONTRIBUTION-VALUE", ep, $"'{ext}' is listed twice.");
                            continue;
                        }
                        extensions.Add(ext);
                    }
                }
            }
            else
            {
                ctx.Error("E-MISSING", Child(path, "extensions"), "'extensions' is required.");
            }
            var sniff = ReadBool(item, "sniff", path, ctx);
            var binary = ReadBool(item, "binary", path, ctx);
            if (!sniff && extensions.Any(e => e == ".xml" || e == ".svg"))
            {
                ctx.Warning("W-EXT-SNIFF", Child(path, "sniff"), "'.xml' and '.svg' importers should set \"sniff\": true.");
            }
            return new PluginImporterContribution(id, label, extensions, sniff, binary);
        });

        var exporters = ParseKind(kinds, "exporters", PluginContributionKind.Exporter, ExporterProperties, ctx, (item, path, id, label) =>
        {
            string extension = string.Empty;
            if (item.TryGetValue("extension", out var e))
            {
                extension = ReadExtension(e, Child(path, "extension"), ctx) ?? string.Empty;
            }
            else
            {
                ctx.Error("E-MISSING", Child(path, "extension"), "'extension' is required.");
            }
            var types = ReadDiagramTypes(item, path, required: true, ctx);
            var binary = ReadBool(item, "binary", path, ctx);
            return new PluginExporterContribution(id, label, extension, types, binary);
        });

        var linters = ParseKind(kinds, "linters", PluginContributionKind.Linter, LinterProperties, ctx, (item, path, id, label) =>
        {
            var types = ReadDiagramTypes(item, path, required: true, ctx);
            var runOn = PluginLinterRunOn.Check;
            if (item.TryGetValue("runOn", out var r))
            {
                var value = r.ValueKind == JsonValueKind.String ? r.GetString() : null;
                if (value == "check") runOn = PluginLinterRunOn.Check;
                else if (value == "render")
                {
                    runOn = PluginLinterRunOn.Render;
                    if (activation != PluginActivation.Startup)
                    {
                        ctx.Error("E-CONTRIBUTION-VALUE", Child(path, "runOn"), "Linters that run on every render need \"activation\": \"startup\".");
                    }
                }
                else ctx.Error("E-CONTRIBUTION-VALUE", Child(path, "runOn"), "'runOn' must be 'check' or 'render'.");
            }
            return new PluginLinterContribution(id, label, types, runOn);
        });

        var themes = ParseKind(kinds, "themes", PluginContributionKind.Theme, ThemeProperties, ctx, (item, path, id, label) =>
        {
            var file = ReadAssetPath(item, "file", path, ctx);
            if (file != null)
            {
                CheckAssetFile(file, Child(path, "file"), new[] { ".json" }, MaxThemeFileBytes, ctx);
            }
            return new PluginThemeContribution(id, label, file ?? string.Empty);
        });

        var iconPacks = ParseKind(kinds, "iconPacks", PluginContributionKind.IconPack, IconPackProperties, ctx, (item, path, id, label) =>
        {
            var folder = ReadAssetPath(item, "folder", path, ctx);
            if (folder != null && PluginIdRules.TryNormalizeRelativePath(folder, out var segments))
            {
                var full = PluginPaths.Combine(ctx.Folder, segments);
                if (HasReparseOnTheWay(segments, ctx))
                {
                    ctx.Error("E-ASSET-PATH", Child(path, "folder"), $"'{Display(folder)}' must be a folder inside the plugin folder.");
                }
                else if (!ctx.Files.DirectoryExists(full))
                {
                    ctx.Error("E-ASSET-MISSING", Child(path, "folder"), $"The folder '{Display(folder)}' doesn't exist.");
                }
            }
            return new PluginIconPackContribution(id, label, folder ?? string.Empty);
        });

        var commands = ParseKind(kinds, "commands", PluginContributionKind.Command, CommandProperties, ctx, (item, path, id, label) =>
        {
            string? category = null;
            if (item.TryGetValue("category", out var c))
            {
                if (c.ValueKind != JsonValueKind.String)
                {
                    ctx.Error("E-TYPE", Child(path, "category"), "'category' must be a string.");
                }
                else
                {
                    var text = c.GetString()!.Trim();
                    if (text.Length > MaxCategoryLength)
                        ctx.Error("E-STRING", Child(path, "category"), $"'category' must be at most {MaxCategoryLength} characters.");
                    else if (HasForbiddenCharacters(text, allowNewlines: false))
                        ctx.Error("E-STRING", Child(path, "category"), "'category' contains control or direction-override characters.");
                    else if (text.Length > 0)
                        category = text;
                }
            }
            var when = PluginCommandWhen.Always;
            if (item.TryGetValue("when", out var w))
            {
                var value = w.ValueKind == JsonValueKind.String ? w.GetString() : null;
                switch (value)
                {
                    case "always": when = PluginCommandWhen.Always; break;
                    case "diagram": when = PluginCommandWhen.Diagram; break;
                    case "bridgeActive": when = PluginCommandWhen.BridgeActive; break;
                    default:
                        ctx.Warning("W-WHEN", Child(path, "when"), $"Unknown 'when' value '{Display(value ?? w.GetRawText())}' was treated as 'always'.");
                        break;
                }
            }
            return new PluginCommandContribution(id, label, category, when);
        }, labelProperty: "title");

        var overlays = ParseKind(kinds, "overlays", PluginContributionKind.Overlay, OverlayProperties, ctx, (item, path, id, label) =>
        {
            var types = ReadDiagramTypes(item, path, required: true, ctx);
            return new PluginOverlayContribution(id, label, types);
        });

        var result = new PluginContributions(importers, exporters, linters, themes, iconPacks, commands, overlays);

        foreach (var kind in Enum.GetValues<PluginContributionKind>())
        {
            if (result.IdsOf(kind).Count == 0 && !HasItems(kinds, KindPlural(kind))) continue;
            var required = PluginPermissionCatalog.RequiredFor(kind);
            if (required.Count == 0) continue;
            if (required.All(p => permissions.Contains(p, StringComparer.Ordinal))) continue;
            ctx.Error("E-CONTRIBUTION-PERMISSION", Child("$.contributes", KindPlural(kind)),
                $"{Capitalize(KindPlural(kind))} need the {string.Join(" and ", required.Select(p => "'" + p + "'"))} permission{(required.Count > 1 ? "s" : string.Empty)}.");
        }

        return result;
    }

    private static bool HasItems(Dictionary<string, JsonElement> kinds, string name) =>
        kinds.TryGetValue(name, out var e) && e.ValueKind == JsonValueKind.Array && e.GetArrayLength() > 0;

    private static IReadOnlyList<T> ParseKind<T>(
        Dictionary<string, JsonElement> kinds, string kindName, PluginContributionKind kind, string[] allowed, Context ctx,
        Func<Dictionary<string, JsonElement>, string, string, string, T> build, string labelProperty = "label")
    {
        if (!kinds.TryGetValue(kindName, out var array)) return Array.Empty<T>();
        var kindPath = Child("$.contributes", kindName);
        if (array.ValueKind != JsonValueKind.Array)
        {
            ctx.Error("E-TYPE", kindPath, $"'{kindName}' must be a list.");
            return Array.Empty<T>();
        }
        if (array.GetArrayLength() > MaxContributionsPerKind)
        {
            ctx.Error("E-TYPE", kindPath, $"A plugin can contribute at most {MaxContributionsPerKind} {kindName}.");
        }

        var list = new List<T>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var itemElement in array.EnumerateArray())
        {
            var path = Index(kindPath, index++);
            if (itemElement.ValueKind != JsonValueKind.Object)
            {
                ctx.Error("E-TYPE", path, $"Each item in '{kindName}' must be an object.");
                continue;
            }
            var item = Properties(itemElement, path, allowed, ctx);

            string? id = null;
            if (!item.TryGetValue("id", out var idElement))
            {
                ctx.Error("E-MISSING", Child(path, "id"), "'id' is required.");
            }
            else if (idElement.ValueKind != JsonValueKind.String)
            {
                ctx.Error("E-TYPE", Child(path, "id"), "'id' must be a string.");
            }
            else
            {
                var value = idElement.GetString()!;
                if (!PluginIdRules.IsValidContributionId(value))
                {
                    ctx.Error("E-CONTRIBUTION-ID", Child(path, "id"), $"Contribution id '{Display(value)}' must use lowercase letters, digits and '-'.");
                }
                else if (!ids.Add(value))
                {
                    ctx.Error("E-CONTRIBUTION-DUPLICATE", Child(path, "id"), $"Two {kindName} use the id '{value}'.");
                }
                else
                {
                    id = value;
                }
            }

            var label = ReadText(item, labelProperty, path, MaxNameLength, required: true, allowNewlines: false, ctx);
            var built = build(item, path, id ?? string.Empty, label ?? string.Empty);
            if (id != null && label != null) list.Add(built);
        }
        return list;
    }

    private static PluginSidecarSpec ParseSidecar(JsonElement element, List<string> permissions, Context ctx)
    {
        var props = Properties(element, "$.sidecar", SidecarProperties, ctx);

        var args = new List<string>();
        if (props.TryGetValue("args", out var argsElement))
        {
            if (argsElement.ValueKind != JsonValueKind.Array)
            {
                ctx.Error("E-TYPE", "$.sidecar.args", "'args' must be a list of strings.");
            }
            else
            {
                if (argsElement.GetArrayLength() > MaxSidecarArgs)
                {
                    ctx.Error("E-SIDECAR-ARGS", "$.sidecar.args", $"A sidecar can have at most {MaxSidecarArgs} arguments.");
                }
                var i = 0;
                foreach (var a in argsElement.EnumerateArray())
                {
                    var path = Index("$.sidecar.args", i++);
                    if (a.ValueKind != JsonValueKind.String)
                    {
                        ctx.Error("E-TYPE", path, "'args' must be a list of strings.");
                        continue;
                    }
                    var arg = a.GetString()!;
                    if (!IsValidSidecarArg(arg))
                    {
                        ctx.Error("E-SIDECAR-ARGS", path, "Sidecar arguments can't contain line breaks or placeholders.");
                        continue;
                    }
                    args.Add(arg);
                }
            }
        }

        var protocolVersion = 1;
        if (props.TryGetValue("protocolVersion", out var pv))
        {
            if (pv.ValueKind != JsonValueKind.Number || !pv.TryGetInt32(out var value) || value != 1)
            {
                ctx.Error("E-TYPE", "$.sidecar.protocolVersion", "'protocolVersion' must be 1.");
            }
        }

        var timeout = PluginSidecarSpec.DefaultRequestTimeoutMs;
        if (props.TryGetValue("requestTimeoutMs", out var rt))
        {
            if (rt.ValueKind != JsonValueKind.Number || !rt.TryGetInt32(out var value) || value < MinRequestTimeoutMs || value > MaxRequestTimeoutMs)
            {
                ctx.Error("E-TYPE", "$.sidecar.requestTimeoutMs", $"'requestTimeoutMs' must be a whole number from {MinRequestTimeoutMs} to {MaxRequestTimeoutMs}.");
            }
            else
            {
                timeout = value;
            }
        }

        var secrets = new List<PluginSecretSpec>();
        if (props.TryGetValue("secrets", out var secretsElement))
        {
            if (secretsElement.ValueKind != JsonValueKind.Array)
            {
                ctx.Error("E-TYPE", "$.sidecar.secrets", "'secrets' must be a list.");
            }
            else
            {
                if (secretsElement.GetArrayLength() > MaxSidecarSecrets)
                {
                    ctx.Error("E-TYPE", "$.sidecar.secrets", $"A sidecar can declare at most {MaxSidecarSecrets} secrets.");
                }
                var i = 0;
                foreach (var s in secretsElement.EnumerateArray())
                {
                    var path = Index("$.sidecar.secrets", i++);
                    if (s.ValueKind != JsonValueKind.Object)
                    {
                        ctx.Error("E-TYPE", path, "Each secret must be an object with 'name' and 'label'.");
                        continue;
                    }
                    var sp = Properties(s, path, SecretProperties, ctx);
                    string? secretName = null;
                    if (!sp.TryGetValue("name", out var n)) ctx.Error("E-MISSING", Child(path, "name"), "'name' is required.");
                    else if (n.ValueKind != JsonValueKind.String || !PluginIdRules.IsValidSecretName(n.GetString()))
                        ctx.Error("E-CONTRIBUTION-ID", Child(path, "name"), "Secret names must use lowercase letters, digits and '-' (up to 32 characters).");
                    else if (secrets.Any(x => x.Name == n.GetString()))
                        ctx.Error("E-CONTRIBUTION-DUPLICATE", Child(path, "name"), $"Two secrets use the name '{n.GetString()}'.");
                    else secretName = n.GetString();
                    var label = ReadText(sp, "label", path, MaxNameLength, required: true, allowNewlines: false, ctx);
                    if (secretName != null && label != null) secrets.Add(new PluginSecretSpec(secretName, label));
                }
                if (secretsElement.GetArrayLength() > 0 && !permissions.Contains(PluginPermissionCatalog.Secrets, StringComparer.Ordinal))
                {
                    ctx.Error("E-CONTRIBUTION-PERMISSION", "$.sidecar.secrets", "Declared secrets need the 'secrets' permission.");
                }
            }
        }

        return new PluginSidecarSpec(args, protocolVersion, timeout, secrets);
    }

    /// <summary>A literal sidecar argument: ≤ 256 chars, no NUL/CR/LF, no <c>{…}</c> placeholder.</summary>
    public static bool IsValidSidecarArg(string? arg)
    {
        if (arg == null || arg.Length > MaxSidecarArgLength) return false;
        if (arg.IndexOf('\0') >= 0 || arg.IndexOf('\r') >= 0 || arg.IndexOf('\n') >= 0) return false;
        return !PlaceholderRegex.IsMatch(arg);
    }

    private static bool CheckEntry(string entry, PluginTier? tier, Context ctx)
    {
        const string path = "$.entry";
        if (entry.Length > MaxPathLength || !PluginIdRules.TryNormalizeRelativePath(entry, out var segments) || entry.EndsWith("/", StringComparison.Ordinal) || entry.EndsWith("\\", StringComparison.Ordinal))
        {
            ctx.Error("E-ENTRY-PATH", path, "'entry' must be a path inside the plugin folder.");
            return false;
        }
        if (HasReparseOnTheWay(segments, ctx))
        {
            ctx.Error("E-ENTRY-PATH", path, "'entry' must be a path inside the plugin folder (links aren't allowed).");
            return false;
        }

        var fileName = segments[segments.Count - 1];
        var ok = true;
        if (tier == PluginTier.Web && !fileName.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Error("E-ENTRY-TYPE", path, "Web plugins need a .js entry; sidecar plugins need a .exe.");
            ok = false;
        }
        else if (tier == PluginTier.Sidecar && OperatingSystem.IsWindows() && !fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Error("E-ENTRY-TYPE", path, "Web plugins need a .js entry; sidecar plugins need a .exe.");
            ok = false;
        }
        else if (tier == PluginTier.Sidecar && fileName.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Error("E-ENTRY-TYPE", path, "Web plugins need a .js entry; sidecar plugins need a .exe.");
            ok = false;
        }

        var full = PluginPaths.Combine(ctx.Folder, segments);
        if (!ctx.Files.FileExists(full))
        {
            ctx.Error("E-ENTRY-MISSING", path, $"'{Display(entry)}' doesn't exist.");
            return false;
        }
        var length = ctx.Files.GetLength(full);
        var max = tier == PluginTier.Sidecar ? MaxSidecarEntryBytes : MaxWebEntryBytes;
        if (length > max)
        {
            ctx.Error("E-ENTRY-SIZE", path, tier == PluginTier.Sidecar ? $"'{Display(entry)}' is larger than 200 MB." : $"'{Display(entry)}' is larger than 2 MB.");
            ok = false;
        }
        return ok;
    }

    private static bool CheckIcon(string icon, Context ctx)
    {
        const string path = "$.icon";
        var lower = icon.ToLowerInvariant();
        if (!lower.EndsWith(".svg", StringComparison.Ordinal) && !lower.EndsWith(".png", StringComparison.Ordinal))
        {
            ctx.Error("E-ASSET-PATH", path, "'icon' must be a .svg or .png file.");
            return false;
        }
        if (!CheckAssetFile(icon, path, new[] { ".svg", ".png" }, MaxIconBytes, ctx)) return false;

        PluginIdRules.TryNormalizeRelativePath(icon, out var segments);
        var full = PluginPaths.Combine(ctx.Folder, segments);
        if (lower.EndsWith(".svg", StringComparison.Ordinal))
        {
            var text = ctx.Files.ReadAllTextLimited(full, MaxIconBytes);
            if (text == null || !SvgSanitizer.Sanitize(text, SvgSanitizeProfile.Icon).Success)
            {
                ctx.Error("E-ASSET-SIZE", path, "The icon isn't a valid SVG.");
                return false;
            }
        }
        else
        {
            var bytes = ctx.Files.ReadAllBytesLimited(full, MaxIconBytes);
            if (bytes == null || !PngInfo.TryReadSize(bytes, out var w, out var h))
            {
                ctx.Error("E-ASSET-SIZE", path, "The icon isn't a valid PNG.");
                return false;
            }
            if (w > MaxIconPixels || h > MaxIconPixels)
            {
                ctx.Error("E-ASSET-SIZE", path, $"The icon must be at most {MaxIconPixels} × {MaxIconPixels} pixels.");
                return false;
            }
        }
        return true;
    }

    private static string? ReadAssetPath(Dictionary<string, JsonElement> item, string property, string path, Context ctx)
    {
        if (!item.TryGetValue(property, out var element))
        {
            ctx.Error("E-MISSING", Child(path, property), $"'{property}' is required.");
            return null;
        }
        if (element.ValueKind != JsonValueKind.String)
        {
            ctx.Error("E-TYPE", Child(path, property), $"'{property}' must be a string.");
            return null;
        }
        var value = element.GetString()!;
        if (value.Length > MaxPathLength || !PluginIdRules.TryNormalizeRelativePath(value, out _))
        {
            ctx.Error("E-ASSET-PATH", Child(path, property), $"'{Display(value)}' must be a path inside the plugin folder.");
            return null;
        }
        return value;
    }

    private static bool CheckAssetFile(string relative, string path, string[] extensions, long maxBytes, Context ctx)
    {
        if (!PluginIdRules.TryNormalizeRelativePath(relative, out var segments) || relative.EndsWith("/", StringComparison.Ordinal) || relative.EndsWith("\\", StringComparison.Ordinal))
        {
            ctx.Error("E-ASSET-PATH", path, $"'{Display(relative)}' must be a path inside the plugin folder.");
            return false;
        }
        var fileName = segments[segments.Count - 1];
        if (!extensions.Any(e => fileName.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
        {
            ctx.Error("E-ASSET-PATH", path, $"'{Display(relative)}' must be a {string.Join(" or ", extensions)} file.");
            return false;
        }
        if (HasReparseOnTheWay(segments, ctx))
        {
            ctx.Error("E-ASSET-PATH", path, $"'{Display(relative)}' must be a path inside the plugin folder (links aren't allowed).");
            return false;
        }
        var full = PluginPaths.Combine(ctx.Folder, segments);
        if (!ctx.Files.FileExists(full))
        {
            ctx.Error("E-ASSET-MISSING", path, $"'{Display(relative)}' doesn't exist.");
            return false;
        }
        if (ctx.Files.GetLength(full) > maxBytes)
        {
            ctx.Error("E-ASSET-SIZE", path, $"'{Display(relative)}' is larger than {maxBytes / 1024} KB.");
            return false;
        }
        return true;
    }

    private static bool HasReparseOnTheWay(IReadOnlyList<string> segments, Context ctx)
    {
        var walked = new List<string>(segments.Count);
        foreach (var segment in segments)
        {
            walked.Add(segment);
            if (ctx.Files.IsReparsePoint(PluginPaths.Combine(ctx.Folder, walked))) return true;
        }
        return false;
    }

    private static string? ReadExtension(JsonElement element, string path, Context ctx)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            ctx.Error("E-TYPE", path, "Extensions must be strings.");
            return null;
        }
        var ext = element.GetString()!;
        if (!PluginIdRules.IsValidExtension(ext))
        {
            ctx.Error("E-CONTRIBUTION-VALUE", path, $"'{Display(ext)}' isn't a valid extension (use lowercase, e.g. '.drawio').");
            return null;
        }
        return ext;
    }

    private static IReadOnlyList<string> ReadDiagramTypes(Dictionary<string, JsonElement> item, string path, bool required, Context ctx)
    {
        var typesPath = Child(path, "diagramTypes");
        if (!item.TryGetValue("diagramTypes", out var element))
        {
            if (required) ctx.Error("E-MISSING", typesPath, "'diagramTypes' is required.");
            return Array.Empty<string>();
        }
        if (element.ValueKind != JsonValueKind.Array)
        {
            ctx.Error("E-TYPE", typesPath, "'diagramTypes' must be a list of strings.");
            return Array.Empty<string>();
        }
        var types = new List<string>();
        var i = 0;
        foreach (var t in element.EnumerateArray())
        {
            var tp = Index(typesPath, i++);
            var value = t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            if (value == null || !DiagramTypes.Contains(value, StringComparer.Ordinal))
            {
                ctx.Error("E-CONTRIBUTION-VALUE", tp, $"'{Display(value ?? t.GetRawText())}' isn't a known diagram type.");
                continue;
            }
            if (!types.Contains(value, StringComparer.Ordinal)) types.Add(value);
        }
        if (types.Count == 0 && i == 0)
        {
            ctx.Error("E-CONTRIBUTION-VALUE", typesPath, "'diagramTypes' needs at least one diagram type (or \"*\").");
        }
        return types;
    }

    private static bool ReadBool(Dictionary<string, JsonElement> item, string property, string path, Context ctx)
    {
        if (!item.TryGetValue(property, out var element)) return false;
        if (element.ValueKind == JsonValueKind.True) return true;
        if (element.ValueKind == JsonValueKind.False) return false;
        ctx.Error("E-TYPE", Child(path, property), $"'{property}' must be true or false.");
        return false;
    }

    private static SemVersion? ReadVersion(Dictionary<string, JsonElement> props, string property, Context ctx)
    {
        if (!props.TryGetValue(property, out var element)) return null;
        var path = Child("$", property);
        if (element.ValueKind != JsonValueKind.String)
        {
            ctx.Error("E-TYPE", path, $"'{property}' must be a string.");
            return null;
        }
        if (!TryParseStrictVersion(element.GetString(), out var version))
        {
            ctx.Error("E-VERSION-FORMAT", path, $"'{property}' must be a semantic version such as 1.2.0.");
            return null;
        }
        return version;
    }

    private static string? ReadText(Dictionary<string, JsonElement> props, string property, string parent, int maxLength, bool required, bool allowNewlines, Context ctx, bool allowEmpty = false)
    {
        var path = Child(parent, property);
        if (!props.TryGetValue(property, out var element))
        {
            // Top-level required properties are reported once by the RequiredProperties loop.
            if (required && parent != "$") ctx.Error("E-MISSING", path, $"'{property}' is required.");
            return null;
        }
        if (element.ValueKind != JsonValueKind.String)
        {
            ctx.Error("E-TYPE", path, $"'{property}' must be a string.");
            return null;
        }
        var raw = element.GetString()!;
        if (HasForbiddenCharacters(raw, allowNewlines))
        {
            ctx.Error("E-STRING", path, $"'{property}' contains control or direction-override characters.");
            return null;
        }
        var text = allowNewlines ? raw.Trim() : raw.Trim();
        if (text.Length == 0 && !allowEmpty)
        {
            ctx.Error("E-STRING", path, $"'{property}' can't be empty.");
            return null;
        }
        if (text.Length > maxLength)
        {
            ctx.Error("E-STRING", path, $"'{property}' must be at most {maxLength} characters.");
            return null;
        }
        return text.Length == 0 ? null : text;
    }

    /// <summary>Object properties (first occurrence wins); unknown names produce <c>W-UNKNOWN-PROPERTY</c>.</summary>
    private static Dictionary<string, JsonElement> Properties(JsonElement element, string path, IReadOnlyList<string> allowed, Context ctx)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                ctx.Warning("W-UNKNOWN-PROPERTY", Child(path, property.Name), $"'{Display(property.Name)}' isn't used by this version and was ignored.");
                continue;
            }
            result.TryAdd(property.Name, property.Value);
        }
        return result;
    }

    private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

    /// <summary>Makes untrusted text safe to embed in a diagnostic message (no control/bidi chars, ≤ 60 chars).</summary>
    public static string Display(string text)
    {
        var builder = new StringBuilder(System.Math.Min(text.Length, 61));
        foreach (var c in text)
        {
            if (builder.Length >= 60) { builder.Append('…'); break; }
            builder.Append(char.IsControl(c) || IsBidiOverride(c) || c == '\u2028' || c == '\u2029' ? '?' : c);
        }
        return builder.ToString();
    }

    private sealed class Context
    {
        private readonly List<PluginDiagnostic> _diagnostics = new();

        public Context(string folder, IPluginFileProbe files, PluginSource source)
        {
            Folder = folder;
            Files = files;
            Source = source;
        }

        public string Folder { get; }
        public IPluginFileProbe Files { get; }
        public PluginSource Source { get; }
        public IReadOnlyList<PluginDiagnostic> Diagnostics => _diagnostics;
        public bool HasErrors => _diagnostics.Any(d => d.Severity == PluginDiagnosticSeverity.Error);

        public void Error(string code, string path, string message) =>
            _diagnostics.Add(new PluginDiagnostic(code, PluginDiagnosticSeverity.Error, path, message));

        public void Warning(string code, string path, string message) =>
            _diagnostics.Add(new PluginDiagnostic(code, PluginDiagnosticSeverity.Warning, path, message));
    }
}
