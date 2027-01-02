using System;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services;

/// <summary>diagramDiffModeChanged: <paramref name="Mode"/> is <c>side</c> or <c>overlay</c>.</summary>
public sealed record DiagramDiffModeMessage(string Mode);

/// <summary>diagramDiffFilterChanged: which change kinds are visible.</summary>
public sealed record DiagramDiffFilterMessage(bool Added, bool Removed, bool Modified, bool Unchanged);

/// <summary>diagramDiffElementClick: <paramref name="Side"/> is <c>before</c>, <c>after</c> or <c>overlay</c>; <paramref name="Line"/> 1-based or null.</summary>
public sealed record DiagramDiffElementClickMessage(string Key, string Side, int? Line);

/// <summary>lintHotspotClick: a badge in diagram <paramref name="DiagramIndex"/> (1-based) for <paramref name="RuleId"/>.</summary>
public sealed record LintHotspotClickMessage(string DocId, int DiagramIndex, string RuleId, string Key);

/// <summary>
/// Typed, bounded readers for the v2.1 page → host messages (spec §8.5). Every reader returns null for
/// another type, a missing/blank/oversized field or an out-of-range value; never throws. Keys are
/// rejected (not cut) above 512 characters, rule ids must match <c>^[A-Z]{2,6}\d{3}$</c>.
/// The <c>string</c> overloads take the raw <c>WebMessageAsJson</c> text (needed for the nested filter object).
/// </summary>
public static class V210WebMessages
{
    public const int MaxKeyLength = 512;
    public const int MaxDocIdLength = 200;
    public const int MaxLine = 10_000_000;
    public const int MaxDiagramIndex = 100_000;

    public static readonly string[] Modes = { "side", "overlay" };
    public static readonly string[] Sides = { "before", "after", "overlay" };

    private static readonly Regex RuleIdPattern = new(@"^[A-Z]{2,6}\d{3}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static bool IsValidRuleId(string? ruleId)
    {
        if (string.IsNullOrEmpty(ruleId) || ruleId.Length > 9) return false;
        try { return RuleIdPattern.IsMatch(ruleId); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    public static DiagramDiffModeMessage? ReadDiagramDiffModeChanged(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.DiagramDiffModeChanged)) return null;
        var mode = Known(message!.GetString("mode"), Modes);
        return mode == null ? null : new DiagramDiffModeMessage(mode);
    }

    public static DiagramDiffModeMessage? ReadDiagramDiffModeChanged(string? json) =>
        WithRoot(json, WebMessageTypes.DiagramDiffModeChanged, root =>
        {
            var mode = Known(GetString(root, "mode"), Modes);
            return mode == null ? null : new DiagramDiffModeMessage(mode);
        });

    /// <summary>
    /// Flat form (<c>added</c>, <c>removed</c>, … at the top level). Missing flags default to true
    /// (visible); non-boolean flags reject the message.
    /// </summary>
    public static DiagramDiffFilterMessage? ReadDiagramDiffFilterChanged(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.DiagramDiffFilterChanged)) return null;
        bool? Flag(string name)
        {
            if (!message!.HasProperty(name)) return true;
            var text = message.GetString(name);
            return text switch { "true" => true, "false" => false, _ => null };
        }

        var a = Flag("added");
        var r = Flag("removed");
        var m = Flag("modified");
        var u = Flag("unchanged");
        return a == null || r == null || m == null || u == null ? null : new DiagramDiffFilterMessage(a.Value, r.Value, m.Value, u.Value);
    }

    /// <summary>Nested <c>filter:{added,removed,modified,unchanged}</c> (or the flat form); missing flags default to true.</summary>
    public static DiagramDiffFilterMessage? ReadDiagramDiffFilterChanged(string? json) =>
        WithRoot(json, WebMessageTypes.DiagramDiffFilterChanged, root =>
        {
            var source = root.TryGetProperty("filter", out var f) && f.ValueKind == JsonValueKind.Object ? f : root;
            if (root.TryGetProperty("filter", out var bad) && bad.ValueKind != JsonValueKind.Object && bad.ValueKind != JsonValueKind.Null) return null;
            bool? Flag(string name)
            {
                if (!source.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return true;
                return v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
            }

            var a = Flag("added");
            var r = Flag("removed");
            var m = Flag("modified");
            var u = Flag("unchanged");
            return a == null || r == null || m == null || u == null ? null : new DiagramDiffFilterMessage(a.Value, r.Value, m.Value, u.Value);
        });

    public static DiagramDiffElementClickMessage? ReadDiagramDiffElementClick(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.DiagramDiffElementClick)) return null;
        var key = ReadKey(message!.GetString("key"));
        var side = Known(message.GetString("side"), Sides);
        if (key == null || side == null) return null;
        int? line = null;
        if (message.HasProperty("line"))
        {
            line = message.GetInt32("line");
            if (line is null or < 1 or > MaxLine) return null;
        }

        return new DiagramDiffElementClickMessage(key, side, line);
    }

    public static DiagramDiffElementClickMessage? ReadDiagramDiffElementClick(string? json) =>
        WithRoot(json, WebMessageTypes.DiagramDiffElementClick, root =>
        {
            var key = ReadKey(GetString(root, "key"));
            var side = Known(GetString(root, "side"), Sides);
            if (key == null || side == null) return null;
            int? line = null;
            if (root.TryGetProperty("line", out var l) && l.ValueKind != JsonValueKind.Null)
            {
                if (l.ValueKind != JsonValueKind.Number || !l.TryGetInt32(out var v) || v < 1 || v > MaxLine) return null;
                line = v;
            }

            return new DiagramDiffElementClickMessage(key, side, line);
        });

    public static LintHotspotClickMessage? ReadLintHotspotClick(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.LintHotspotClick)) return null;
        var docId = ReadDocId(message!.GetString("docId"));
        var index = message.GetInt32("diagramIndex");
        var ruleId = message.GetString("ruleId")?.Trim();
        var key = ReadKey(message.GetString("key"));
        if (docId == null || index is null or < 1 or > MaxDiagramIndex || !IsValidRuleId(ruleId) || key == null) return null;
        return new LintHotspotClickMessage(docId, index.Value, ruleId!, key);
    }

    public static LintHotspotClickMessage? ReadLintHotspotClick(string? json) =>
        WithRoot(json, WebMessageTypes.LintHotspotClick, root =>
        {
            var docId = ReadDocId(GetString(root, "docId"));
            int index = -1;
            if (root.TryGetProperty("diagramIndex", out var di) && di.ValueKind == JsonValueKind.Number) di.TryGetInt32(out index);
            var ruleId = GetString(root, "ruleId")?.Trim();
            var key = ReadKey(GetString(root, "key"));
            if (docId == null || index < 1 || index > MaxDiagramIndex || !IsValidRuleId(ruleId) || key == null) return null;
            return new LintHotspotClickMessage(docId, index, ruleId!, key);
        });

    private static T? WithRoot<T>(string? json, string type, Func<JsonElement, T?> read) where T : class
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 1_000_000) return null;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.String)
            {
                var inner = root.GetString();
                if (string.IsNullOrWhiteSpace(inner)) return null;
                using var innerDoc = JsonDocument.Parse(inner, new JsonDocumentOptions { MaxDepth = 8 });
                return ReadObject(innerDoc.RootElement, type, read);
            }

            return ReadObject(root, type, read);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static T? ReadObject<T>(JsonElement root, string type, Func<JsonElement, T?> read) where T : class
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (!root.TryGetProperty("type", out var t) || t.ValueKind != JsonValueKind.String || t.GetString() != type) return null;
        return read(root);
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Is(WebMessage? message, string type) =>
        message != null && string.Equals(message.Type, type, StringComparison.Ordinal);

    private static string? Known(string? value, string[] allowed)
    {
        var text = value?.Trim();
        foreach (var candidate in allowed)
        {
            if (string.Equals(candidate, text, StringComparison.Ordinal)) return candidate;
        }

        return null;
    }

    private static string? ReadKey(string? value)
    {
        var key = value?.Trim();
        if (string.IsNullOrEmpty(key) || key.Length > MaxKeyLength) return null;
        foreach (var c in key)
        {
            if (char.IsControl(c)) return null;
        }

        return key;
    }

    private static string? ReadDocId(string? value)
    {
        var id = value?.Trim();
        if (string.IsNullOrEmpty(id)) return null;
        if (id.Length > MaxDocIdLength)
        {
            var length = char.IsHighSurrogate(id[MaxDocIdLength - 1]) ? MaxDocIdLength - 1 : MaxDocIdLength;
            id = id.Substring(0, length);
        }

        return id;
    }
}
