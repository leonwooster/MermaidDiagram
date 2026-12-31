using System;
using System.Collections.Generic;
using System.Text.Json;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Message type names exchanged between UnifiedRenderer.html and the host.
/// </summary>
public static class WebMessageTypes
{
    public const string Ready = "ready";
    public const string InitError = "initError";
    public const string RenderComplete = "renderComplete";
    public const string RenderSuperseded = "renderSuperseded";
    public const string RenderError = "renderError";
    public const string AllDiagramsRendered = "allDiagramsRendered";
    public const string Log = "log";
    public const string DiagramAction = "diagramAction";
    public const string KeyPress = "keypress";
    public const string ScrollToLine = "scrollToLine";
    public const string PreviewZoom = "previewZoom";

    /// <summary>A Mermaid diagram failed to render: diagramIndex, error, line (Mermaid), docLine, fenceLine.</summary>
    public const string DiagramError = "diagramError";

    /// <summary>The user clicked a diagram error banner: jump the editor to the error line.</summary>
    public const string JumpToLine = "jumpToLine";

    /// <summary>The user scrolled the preview (Sync Scroll): fraction (0..1) and topLine (1-based, 0 = unknown).</summary>
    public const string PreviewScroll = "previewScroll";

    /// <summary>Where the preview's Markdown blocks sit: anchors = [[0-based line, fraction], ...].</summary>
    public const string PreviewScrollAnchors = "previewScrollAnchors";

    /// <summary>
    /// The user clicked an inspectable diagram element: docId, renderId, diagramIndex, elementId,
    /// kind, label, line (1-based, may be stale), source ("preview" | "lightbox"), anchor {x,y,width,height}.
    /// </summary>
    public const string DiagramElementClick = "diagramElementClick";

    /// <summary>Presentation Mode state: active, index (0-based), total, startLine.</summary>
    public const string PresentationState = "presentationState";

    /// <summary>Esc in the page while presenting (and the lightbox is closed): index.</summary>
    public const string PresentationExit = "presentationExit";

    /// <summary>
    /// A plain (non-JSON) string message such as the legacy "MermaidReady" or "F11_PRESSED".
    /// The raw text is available through <see cref="WebMessage.Text"/>.
    /// </summary>
    public const string Legacy = "legacy";
}

/// <summary>
/// Where a clicked diagram element sits in the preview, in viewport CSS pixels (= DIPs).
/// </summary>
public sealed record InspectAnchor(double X, double Y, double Width, double Height);

/// <summary>
/// A parsed WebView2 web message. Wraps the JSON object sent by JavaScript and offers
/// lenient, never-throwing accessors for its properties.
/// </summary>
public sealed class WebMessage
{
    private readonly JsonElement _root;

    internal WebMessage(string type, JsonElement root, string? text)
    {
        Type = type;
        _root = root;
        Text = text;
    }

    /// <summary>
    /// The message "type" property, or <see cref="WebMessageTypes.Legacy"/> for plain string messages.
    /// </summary>
    public string Type { get; }

    /// <summary>
    /// The raw text of a legacy plain-string message; null for JSON object messages.
    /// </summary>
    public string? Text { get; }

    public bool IsLegacy => Type == WebMessageTypes.Legacy;

    public bool HasProperty(string name) => TryGetProperty(name, out _);

    public string? GetString(string name)
    {
        if (!TryGetProperty(name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            _ => null
        };
    }

    /// <summary>
    /// <see cref="GetString(string)"/> cut to at most <paramref name="maxLength"/> characters
    /// (page-supplied ids and labels are capped before they are used or logged).
    /// </summary>
    public string? GetString(string name, int maxLength)
    {
        var value = GetString(name);
        if (value == null || maxLength < 0 || value.Length <= maxLength) return value;
        // Don't split a surrogate pair
        var length = maxLength > 0 && char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
        return value.Substring(0, length);
    }

    /// <summary>
    /// Reads <c>{x, y, width, height}</c>. Null unless all four are finite numbers and width /
    /// height are not negative.
    /// </summary>
    public InspectAnchor? GetRect(string name)
    {
        if (!TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Object) return null;

        static double? Read(JsonElement obj, string property) =>
            obj.TryGetProperty(property, out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetDouble(out var number)
            && double.IsFinite(number)
                ? number
                : null;

        var x = Read(value, "x");
        var y = Read(value, "y");
        var width = Read(value, "width");
        var height = Read(value, "height");
        if (x == null || y == null || width == null || height == null || width < 0 || height < 0) return null;
        return new InspectAnchor(x.Value, y.Value, width.Value, height.Value);
    }

    public bool GetBoolean(string name, bool defaultValue = false)
    {
        if (!TryGetProperty(name, out var value)) return defaultValue;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(value.GetString(), out var parsed) => parsed,
            _ => defaultValue
        };
    }

    public long? GetInt64(string name)
    {
        if (!TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (value.TryGetInt64(out var whole)) return whole;
            if (value.TryGetDouble(out var real) && !double.IsNaN(real) && real >= long.MinValue && real <= long.MaxValue)
            {
                return (long)real;
            }
            return null;
        }
        if (value.ValueKind == JsonValueKind.String
            && long.TryParse(value.GetString(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var fromString))
        {
            return fromString;
        }
        return null;
    }

    public int? GetInt32(string name)
    {
        var value = GetInt64(name);
        return value is >= int.MinValue and <= int.MaxValue ? (int)value.Value : null;
    }

    /// <summary>A finite number (or numeric string); null otherwise.</summary>
    public double? GetDouble(string name)
    {
        if (!TryGetProperty(name, out var value)) return null;
        double result;
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (!value.TryGetDouble(out result)) return null;
        }
        else if (value.ValueKind != JsonValueKind.String
            || !double.TryParse(value.GetString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out result))
        {
            return null;
        }
        return double.IsFinite(result) ? result : null;
    }

    /// <summary>
    /// Reads <c>[[line, fraction], ...]</c> (or <c>[{line, fraction}, ...]</c>) as scroll sync
    /// anchors. Malformed entries are skipped; a missing or non-array property gives an empty list.
    /// </summary>
    public IReadOnlyList<ScrollSyncAnchor> GetScrollSyncAnchors(string name)
    {
        if (!TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<ScrollSyncAnchor>();
        }

        var anchors = new List<ScrollSyncAnchor>(value.GetArrayLength());
        foreach (var item in value.EnumerateArray())
        {
            JsonElement lineElement, fractionElement;
            if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() >= 2)
            {
                lineElement = item[0];
                fractionElement = item[1];
            }
            else if (item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("line", out lineElement)
                && item.TryGetProperty("fraction", out fractionElement))
            {
            }
            else
            {
                continue;
            }

            if (lineElement.ValueKind != JsonValueKind.Number || fractionElement.ValueKind != JsonValueKind.Number) continue;
            if (!lineElement.TryGetDouble(out var line) || !fractionElement.TryGetDouble(out var fraction)) continue;
            if (!double.IsFinite(line) || !double.IsFinite(fraction) || line < 0 || line > int.MaxValue) continue;

            anchors.Add(new ScrollSyncAnchor((int)line, fraction));
        }
        return anchors;
    }

    /// <summary>
    /// Interprets a "keypress" message as a <see cref="KeyboardEventMessage"/>.
    /// </summary>
    public KeyboardEventMessage ToKeyboardEvent() => new()
    {
        Type = Type,
        Key = GetString("key") ?? string.Empty,
        CtrlKey = GetBoolean("ctrlKey"),
        ShiftKey = GetBoolean("shiftKey"),
        AltKey = GetBoolean("altKey")
    };

    private bool TryGetProperty(string name, out JsonElement value)
    {
        if (_root.ValueKind == JsonValueKind.Object && _root.TryGetProperty(name, out value))
        {
            return value.ValueKind != JsonValueKind.Null && value.ValueKind != JsonValueKind.Undefined;
        }
        value = default;
        return false;
    }
}

/// <summary>
/// Parses the JSON text of a WebView2 web message (<c>CoreWebView2WebMessageReceivedEventArgs.WebMessageAsJson</c>).
/// JavaScript may send either an object (<c>postMessage({ type: ... })</c>), a JSON-encoded string
/// (<c>postMessage(JSON.stringify({ type: ... }))</c>) or a plain string (<c>postMessage('MermaidReady')</c>);
/// all three are accepted. Pure and UI-independent so it can be unit tested.
/// </summary>
public static class WebMessageParser
{
    /// <summary>
    /// Maximum nesting allowed when a JSON string wraps further JSON.
    /// </summary>
    private const int MaxUnwrapDepth = 2;

    /// <summary>
    /// Attempts to parse a web message. Never throws; returns false for empty, malformed
    /// or type-less messages.
    /// </summary>
    public static bool TryParse(string? webMessageAsJson, out WebMessage? message)
    {
        message = null;
        if (string.IsNullOrWhiteSpace(webMessageAsJson)) return false;

        return TryParseCore(webMessageAsJson, 0, out message);
    }

    private static bool TryParseCore(string json, int depth, out WebMessage? message)
    {
        message = null;
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(json);
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Not JSON at all. WebMessageAsJson always yields JSON, but callers may pass raw
            // strings (e.g. from TryGetWebMessageAsString) — treat those as legacy text.
            return TryCreateLegacy(json, out message);
        }

        switch (root.ValueKind)
        {
            case JsonValueKind.Object:
                return TryCreateFromObject(root, out message);

            case JsonValueKind.String:
                var inner = root.GetString();
                if (string.IsNullOrWhiteSpace(inner)) return false;

                var trimmed = inner.TrimStart();
                if (depth < MaxUnwrapDepth && (trimmed.StartsWith('{') || trimmed.StartsWith('"')))
                {
                    if (TryParseCore(inner, depth + 1, out message) && !message!.IsLegacy)
                    {
                        return true;
                    }
                }
                return TryCreateLegacy(inner, out message);

            default:
                return false;
        }
    }

    private static bool TryCreateFromObject(JsonElement root, out WebMessage? message)
    {
        message = null;
        if (!root.TryGetProperty("type", out var typeElement) || typeElement.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var type = typeElement.GetString();
        if (string.IsNullOrWhiteSpace(type)) return false;

        message = new WebMessage(type, root, null);
        return true;
    }

    private static bool TryCreateLegacy(string text, out WebMessage? message)
    {
        message = null;
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return false;

        message = new WebMessage(WebMessageTypes.Legacy, default, trimmed);
        return true;
    }
}
