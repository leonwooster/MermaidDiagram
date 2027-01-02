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

    /// <summary>Canvas Edit (v1.6): add a node. docId, diagramIndex, label (≤500), shape, id? (≤64).</summary>
    public const string CanvasAddNode = "canvasAddNode";

    /// <summary>Canvas Edit: connect two nodes. docId, diagramIndex, fromId, toId (≤200), edgeStyle, label? (≤500).</summary>
    public const string CanvasConnectNodes = "canvasConnectNodes";

    /// <summary>Canvas Edit: change a node's shape. docId, diagramIndex, nodeId, shape.</summary>
    public const string CanvasChangeNodeShape = "canvasChangeNodeShape";

    /// <summary>Canvas Edit: delete a node (and its edges). docId, diagramIndex, nodeId.</summary>
    public const string CanvasDeleteNode = "canvasDeleteNode";

    /// <summary>Canvas Edit: delete one edge. docId, diagramIndex, fromId, toId, occurrence (0..10000).</summary>
    public const string CanvasDeleteEdge = "canvasDeleteEdge";

    /// <summary>Canvas Edit: the default shape / edge style picked in the pill bar (persisted). shape, edgeStyle.</summary>
    public const string CanvasPreferences = "canvasPreferences";

    /// <summary>The page's own close button on the Canvas Edit bar (the host unchecks the menu item).</summary>
    public const string CanvasExit = "canvasExit";

    /// <summary>The diagram diff overlay was closed in the page.</summary>
    public const string DiagramDiffExit = "diagramDiffExit";

    /// <summary>Diagram diff overlay preferences: dimUnchanged (bool).</summary>
    public const string DiagramDiffPreferences = "diagramDiffPreferences";

    /// <summary>
    /// v1.7: the user clicked a link in the preview (Markdown anchor, Mermaid <c>click</c> node or
    /// <c>window.open</c>): docId, href (≤ 2048), source, diagramIndex?, nodeId?. The page never navigates itself.
    /// </summary>
    public const string WorkspaceNavigateLink = "workspaceNavigateLink";

    /// <summary>v1.7: "Fix with AI" next to a diagram error banner: docId, diagramIndex, error, line?, column?, docLine, fenceLine.</summary>
    public const string AiFixRequest = "aiFixRequest";

    /// <summary>v1.7: result of a host-requested Mermaid parse check: requestId, ok, error?.</summary>
    public const string MermaidValidation = "mermaidValidation";

    /// <summary>Canvas Edit (v1.7, sequence): add a participant. docId, diagramIndex, id (≤64), alias? (≤200), kind.</summary>
    public const string CanvasSeqAddParticipant = "canvasSeqAddParticipant";

    /// <summary>Canvas Edit (sequence): add a message. docId, diagramIndex, fromId, toId (≤200), arrow, label? (≤500).</summary>
    public const string CanvasSeqAddMessage = "canvasSeqAddMessage";

    /// <summary>Canvas Edit (sequence): relabel a message. docId, diagramIndex, messageIndex, label (≤500, may be empty).</summary>
    public const string CanvasSeqEditMessage = "canvasSeqEditMessage";

    /// <summary>Canvas Edit (sequence): delete a participant and its messages. docId, diagramIndex, id.</summary>
    public const string CanvasSeqDeleteParticipant = "canvasSeqDeleteParticipant";

    /// <summary>Canvas Edit (sequence): delete one message. docId, diagramIndex, messageIndex.</summary>
    public const string CanvasSeqDeleteMessage = "canvasSeqDeleteMessage";

    /// <summary>Canvas Edit (ER): add an entity. docId, diagramIndex, name (≤64).</summary>
    public const string CanvasErAddEntity = "canvasErAddEntity";

    /// <summary>Canvas Edit (ER): add an attribute. docId, diagramIndex, entity, dataType, name, keyType?, comment?.</summary>
    public const string CanvasErAddAttribute = "canvasErAddAttribute";

    /// <summary>Canvas Edit (ER): relate two entities. docId, diagramIndex, left, right, leftCardinality, rightCardinality, identifying, label?.</summary>
    public const string CanvasErConnect = "canvasErConnect";

    /// <summary>Canvas Edit (ER): delete an entity and its relationships. docId, diagramIndex, name.</summary>
    public const string CanvasErDeleteEntity = "canvasErDeleteEntity";

    /// <summary>Canvas Edit (ER): delete one relationship. docId, diagramIndex, left, right, occurrence.</summary>
    public const string CanvasErDeleteRelationship = "canvasErDeleteRelationship";

    /// <summary>Canvas Edit (class): add a class. docId, diagramIndex, name (≤64), stereotype? (≤32).</summary>
    public const string CanvasClassAdd = "canvasClassAdd";

    /// <summary>Canvas Edit (class): add a member. docId, diagramIndex, className, visibility, signature, isMethod.</summary>
    public const string CanvasClassAddMember = "canvasClassAddMember";

    /// <summary>Canvas Edit (class): relate two classes. docId, diagramIndex, fromClass, toClass, relation, label?.</summary>
    public const string CanvasClassConnect = "canvasClassConnect";

    /// <summary>Canvas Edit (class): delete a class and its relations. docId, diagramIndex, name.</summary>
    public const string CanvasClassDelete = "canvasClassDelete";

    /// <summary>Canvas Edit (class): delete one relation. docId, diagramIndex, fromClass, toClass, occurrence.</summary>
    public const string CanvasClassDeleteRelationship = "canvasClassDeleteRelationship";

    /// <summary>v1.8: drill into a node's sub-diagram. docId, diagramIndex (≥ 0), nodeId (≤ 200, rejected not cut).</summary>
    public const string DrillRequest = "drillRequest";

    /// <summary>v1.8: breadcrumb / drill history navigation. docId, action (back|forward|up|jump), index (jump only, 0..11).</summary>
    public const string DrillNavigate = "drillNavigate";

    /// <summary>v1.8: the drill bar's "Hide badges" / "Show badges" menu choice. visible (JSON boolean).</summary>
    public const string DrillBadgesVisibility = "drillBadgesVisibility";

    /// <summary>v1.8: the Style Inspector target picked in the page. docId, diagramIndex, kind (node|edge|subgraph|none), id | from/to/occurrence.</summary>
    public const string StyleTargetSelected = "styleTargetSelected";

    /// <summary>v1.8: Smart Layout pill choice. docId, diagramIndex, presetId (a preset id or "remove").</summary>
    public const string LayoutPresetRequest = "layoutPresetRequest";

    /// <summary>v1.8: canvas "Sub-diagram" tool on one selected node. docId, diagramIndex, nodeId.</summary>
    public const string CreateSubDiagramRequest = "createSubDiagramRequest";

    /// <summary>v1.9: the page's plugin runtime started. protocol (must be 1).</summary>
    public const string PluginRuntimeReady = "pluginRuntimeReady";

    /// <summary>v1.9: a web plugin finished top-level code. pluginId, registrations [{kind, id}], ms.</summary>
    public const string PluginActivated = "pluginActivated";

    /// <summary>v1.9: a web plugin failed to activate. pluginId, code (timeout|exception|undeclared|protocol|load), message.</summary>
    public const string PluginActivationFailed = "pluginActivationFailed";

    /// <summary>v1.9: result of a host-started plugin call. callId, pluginId, ok, value?, error? {code, message}.</summary>
    public const string PluginResult = "pluginResult";

    /// <summary>v1.9: a plugin asks the host for something. requestId, pluginId, invocationId?, method, params.</summary>
    public const string PluginHostRequest = "pluginHostRequest";

    /// <summary>v1.9: the page terminated or flagged a plugin. pluginId, code (timeout|protocol|crash|navigation|quota), message.</summary>
    public const string PluginFault = "pluginFault";

    /// <summary>v1.9: a plugin log line. pluginId, level (info|warn|error), message (≤ 500).</summary>
    public const string PluginLog = "pluginLog";

    /// <summary>v1.9: overlay status for one diagram. pluginId, overlayId, diagramIndex, count (0–500).</summary>
    public const string PluginOverlayState = "pluginOverlayState";

    /// <summary>v2.0: walkthrough state. active, index, total, diagramIndex, missing.</summary>
    public const string WalkthroughState = "walkthroughState";

    /// <summary>v2.0: the page asks to leave the walkthrough (Esc). index.</summary>
    public const string WalkthroughExit = "walkthroughExit";

    /// <summary>v2.0: speaker notes drawer toggled in a walkthrough. visible (JSON boolean).</summary>
    public const string WalkthroughNotesVisibility = "walkthroughNotesVisibility";

    /// <summary>v2.0: speaker notes drawer toggled in Presentation Mode. visible (JSON boolean).</summary>
    public const string PresentationNotesVisibility = "presentationNotesVisibility";

    /// <summary>v2.0 hybrid canvas: inline label edit. docId, diagramIndex, family, target {kind, id?, from?, to?, occ?, index?}, label (≤ 500).</summary>
    public const string CanvasRenameLabel = "canvasRenameLabel";

    /// <summary>v2.0 hybrid canvas: add a node connected to fromId. docId, diagramIndex, family, fromId, label, shape, edgeStyle, edgeLabel?.</summary>
    public const string CanvasAddConnectedNode = "canvasAddConnectedNode";

    /// <summary>v2.0 hybrid canvas: move a node into a subgraph (null = top level). docId, diagramIndex, family, nodeId, subgraphId.</summary>
    public const string CanvasMoveToSubgraph = "canvasMoveToSubgraph";

    /// <summary>v2.0 hybrid canvas: wrap nodes in a new subgraph. docId, diagramIndex, family, title (≤ 200), nodeIds (≤ 200).</summary>
    public const string CanvasAddSubgraph = "canvasAddSubgraph";

    /// <summary>v2.0 hybrid canvas: change an edge's arrow style. docId, diagramIndex, family, from, to, occ, edgeStyle.</summary>
    public const string CanvasSetEdgeStyle = "canvasSetEdgeStyle";

    /// <summary>v2.0 state canvas: add a state. docId, diagramIndex, family, label, parentId?.</summary>
    public const string CanvasStateAdd = "canvasStateAdd";

    /// <summary>v2.0 state canvas: add a transition. docId, diagramIndex, family, fromId, toId, label?.</summary>
    public const string CanvasStateConnect = "canvasStateConnect";

    /// <summary>v2.0 state canvas: delete a state. docId, diagramIndex, family, stateId.</summary>
    public const string CanvasStateDelete = "canvasStateDelete";

    /// <summary>v2.0 state canvas: delete one transition. docId, diagramIndex, family, from, to, occ.</summary>
    public const string CanvasStateDeleteTransition = "canvasStateDeleteTransition";

    /// <summary>v2.1 visual diff: the user switched Side-by-Side / Overlay. mode.</summary>
    public const string DiagramDiffModeChanged = "diagramDiffModeChanged";

    /// <summary>v2.1 visual diff: the filter chips changed. filter {added, removed, modified, unchanged}.</summary>
    public const string DiagramDiffFilterChanged = "diagramDiffFilterChanged";

    /// <summary>v2.1 visual diff: an element was clicked. key, side, line?.</summary>
    public const string DiagramDiffElementClick = "diagramDiffElementClick";

    /// <summary>v2.1 lint hotspots: a badge was clicked. docId, diagramIndex, ruleId, key.</summary>
    public const string LintHotspotClick = "lintHotspotClick";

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

/// <summary>canvasAddNode: <paramref name="Id"/> is null when the page lets the host pick one.</summary>
public sealed record CanvasAddNodeMessage(string DocId, int DiagramIndex, string Label, string Shape, string? Id);

/// <summary>canvasConnectNodes: <paramref name="Label"/> is null for an unlabeled edge.</summary>
public sealed record CanvasConnectNodesMessage(string DocId, int DiagramIndex, string FromId, string ToId, string EdgeStyle, string? Label);

/// <summary>canvasChangeNodeShape.</summary>
public sealed record CanvasChangeNodeShapeMessage(string DocId, int DiagramIndex, string NodeId, string Shape);

/// <summary>canvasDeleteNode.</summary>
public sealed record CanvasDeleteNodeMessage(string DocId, int DiagramIndex, string NodeId);

/// <summary>canvasDeleteEdge: <paramref name="Occurrence"/> is the 0-based index among the edges from → to.</summary>
public sealed record CanvasDeleteEdgeMessage(string DocId, int DiagramIndex, string FromId, string ToId, int Occurrence);

/// <summary>canvasPreferences: either value may be null (not sent or not recognised).</summary>
public sealed record CanvasPreferencesMessage(string? Shape, string? EdgeStyle);

/// <summary>diagramDiffPreferences.</summary>
public sealed record DiagramDiffPreferencesMessage(bool DimUnchanged);

/// <summary>
/// Typed, capped readers for the v1.6 Canvas Edit / diagram diff messages (§5.3). Every reader
/// returns null when the message has another type or a required field is missing, empty, of the
/// wrong type or out of range, so the host can ignore it (with a debug log). Ids are capped at
/// <see cref="MaxIdLength"/>, labels at <see cref="MaxLabelLength"/>; shapes and edge styles go
/// through whitelists and are returned lower-case. Never throws.
/// </summary>
public static class CanvasWebMessages
{
    public const int MaxDocIdLength = 200;
    public const int MaxIdLength = 200;
    public const int MaxNewNodeIdLength = 64;
    public const int MaxLabelLength = 500;
    public const int MaxEdgeOccurrence = 10000;

    /// <summary>Node shapes the page may send (as plain strings).</summary>
    public static IReadOnlyList<string> Shapes { get; } = new[] { "rect", "rounded", "diamond", "database", "circle" };

    /// <summary>Edge styles the page may send (as plain strings).</summary>
    public static IReadOnlyList<string> EdgeStyles { get; } = new[] { "arrow", "dotted", "thick" };

    /// <summary>
    /// canvasAddNode. The label is required (non-blank, cut to 500). An <c>id</c> that is blank or
    /// longer than 64 characters is treated as absent (the host generates one) rather than cut,
    /// since a cut id would silently differ from what the user typed.
    /// </summary>
    public static CanvasAddNodeMessage? ReadAddNode(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.CanvasAddNode)) return null;
        var docId = ReadId(message!, "docId", MaxDocIdLength);
        var index = ReadDiagramIndex(message!);
        var label = ReadLabel(message!, "label");
        var shape = ReadChoice(message!, "shape", Shapes);
        if (docId == null || index == null || label == null || shape == null) return null;

        var id = message!.GetString("id");
        if (string.IsNullOrWhiteSpace(id) || id.Length > MaxNewNodeIdLength) id = null;
        return new CanvasAddNodeMessage(docId, index.Value, label, shape, id?.Trim());
    }

    /// <summary>canvasConnectNodes. A blank or missing label means "no label".</summary>
    public static CanvasConnectNodesMessage? ReadConnectNodes(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.CanvasConnectNodes)) return null;
        var docId = ReadId(message!, "docId", MaxDocIdLength);
        var index = ReadDiagramIndex(message!);
        var from = ReadId(message!, "fromId", MaxIdLength);
        var to = ReadId(message!, "toId", MaxIdLength);
        var style = ReadChoice(message!, "edgeStyle", EdgeStyles);
        if (docId == null || index == null || from == null || to == null || style == null) return null;
        return new CanvasConnectNodesMessage(docId, index.Value, from, to, style, ReadLabel(message!, "label"));
    }

    public static CanvasChangeNodeShapeMessage? ReadChangeNodeShape(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.CanvasChangeNodeShape)) return null;
        var docId = ReadId(message!, "docId", MaxDocIdLength);
        var index = ReadDiagramIndex(message!);
        var nodeId = ReadId(message!, "nodeId", MaxIdLength);
        var shape = ReadChoice(message!, "shape", Shapes);
        if (docId == null || index == null || nodeId == null || shape == null) return null;
        return new CanvasChangeNodeShapeMessage(docId, index.Value, nodeId, shape);
    }

    public static CanvasDeleteNodeMessage? ReadDeleteNode(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.CanvasDeleteNode)) return null;
        var docId = ReadId(message!, "docId", MaxDocIdLength);
        var index = ReadDiagramIndex(message!);
        var nodeId = ReadId(message!, "nodeId", MaxIdLength);
        if (docId == null || index == null || nodeId == null) return null;
        return new CanvasDeleteNodeMessage(docId, index.Value, nodeId);
    }

    /// <summary>canvasDeleteEdge. <c>occurrence</c> is required and must be 0..10000.</summary>
    public static CanvasDeleteEdgeMessage? ReadDeleteEdge(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.CanvasDeleteEdge)) return null;
        var docId = ReadId(message!, "docId", MaxDocIdLength);
        var index = ReadDiagramIndex(message!);
        var from = ReadId(message!, "fromId", MaxIdLength);
        var to = ReadId(message!, "toId", MaxIdLength);
        var occurrence = message!.GetInt32("occurrence");
        if (docId == null || index == null || from == null || to == null) return null;
        if (occurrence is not (>= 0 and <= MaxEdgeOccurrence)) return null;
        return new CanvasDeleteEdgeMessage(docId, index.Value, from, to, occurrence.Value);
    }

    /// <summary>canvasPreferences. Unknown values become null; null when neither value is usable.</summary>
    public static CanvasPreferencesMessage? ReadPreferences(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.CanvasPreferences)) return null;
        var shape = ReadChoice(message!, "shape", Shapes);
        var style = ReadChoice(message!, "edgeStyle", EdgeStyles);
        return shape == null && style == null ? null : new CanvasPreferencesMessage(shape, style);
    }

    /// <summary>diagramDiffPreferences. <c>dimUnchanged</c> must be a JSON bool (or "true"/"false").</summary>
    public static DiagramDiffPreferencesMessage? ReadDiagramDiffPreferences(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.DiagramDiffPreferences) || !message!.HasProperty("dimUnchanged")) return null;
        var whenFalse = message.GetBoolean("dimUnchanged", false);
        var whenTrue = message.GetBoolean("dimUnchanged", true);
        return whenFalse == whenTrue ? new DiagramDiffPreferencesMessage(whenTrue) : null; // differs only for junk
    }

    private static bool Is(WebMessage? message, string type) =>
        message != null && string.Equals(message.Type, type, StringComparison.Ordinal);

    /// <summary>Non-blank string (numbers allowed, as Mermaid ids may be numeric), trimmed and cut to <paramref name="maxLength"/>.</summary>
    private static string? ReadId(WebMessage message, string name, int maxLength)
    {
        var value = message.GetString(name)?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (value.Length > maxLength)
        {
            var length = char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
            value = value.Substring(0, length);
        }
        return value;
    }

    /// <summary>Non-blank label cut to <see cref="MaxLabelLength"/>; null otherwise.</summary>
    private static string? ReadLabel(WebMessage message, string name)
    {
        var value = message.GetString(name, MaxLabelLength);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static int? ReadDiagramIndex(WebMessage message) =>
        message.GetInt32("diagramIndex") is int index and >= 0 ? index : null;

    private static string? ReadChoice(WebMessage message, string name, IReadOnlyList<string> allowed)
    {
        var value = message.GetString(name, 32)?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        foreach (var candidate in allowed)
        {
            if (string.Equals(candidate, value, StringComparison.OrdinalIgnoreCase)) return candidate;
        }
        return null;
    }
}
