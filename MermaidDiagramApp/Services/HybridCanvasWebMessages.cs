using System;
using System.Collections.Generic;
using System.Text.Json;

namespace MermaidDiagramApp.Services;

/// <summary>Fields every v2.0 hybrid canvas message carries: the document, the 0-based diagram index and the diagram family.</summary>
public abstract record HybridCanvasMessage(string DocId, int DiagramIndex, string Family);

/// <summary>canvasRenameLabel: <paramref name="Label"/> may be empty only for edges and sequence messages (removes the label).</summary>
public sealed record CanvasRenameLabelMessage(string DocId, int DiagramIndex, string Family, CanvasLabelTarget Target, string Label)
    : HybridCanvasMessage(DocId, DiagramIndex, Family);

/// <summary>canvasAddConnectedNode: <paramref name="Shape"/> / <paramref name="EdgeStyle"/> are lower-case whitelist names; <paramref name="EdgeLabel"/> null when none.</summary>
public sealed record CanvasAddConnectedNodeMessage(string DocId, int DiagramIndex, string Family, string FromId, string Label, string Shape,
                                                   string EdgeStyle, string? EdgeLabel)
    : HybridCanvasMessage(DocId, DiagramIndex, Family);

/// <summary>canvasMoveToSubgraph: <paramref name="SubgraphId"/> null moves to the top level (state family: the composite id).</summary>
public sealed record CanvasMoveToSubgraphMessage(string DocId, int DiagramIndex, string Family, string NodeId, string? SubgraphId)
    : HybridCanvasMessage(DocId, DiagramIndex, Family);

/// <summary>canvasAddSubgraph: <paramref name="NodeIds"/> has 1–200 distinct ids in page order.</summary>
public sealed record CanvasAddSubgraphMessage(string DocId, int DiagramIndex, string Family, string Title, IReadOnlyList<string> NodeIds)
    : HybridCanvasMessage(DocId, DiagramIndex, Family);

/// <summary>canvasSetEdgeStyle.</summary>
public sealed record CanvasSetEdgeStyleMessage(string DocId, int DiagramIndex, string Family, string From, string To, int Occurrence, string EdgeStyle)
    : HybridCanvasMessage(DocId, DiagramIndex, Family);

/// <summary>canvasStateAdd: <paramref name="ParentId"/> null adds at the top level.</summary>
public sealed record CanvasStateAddMessage(string DocId, int DiagramIndex, string Family, string Label, string? ParentId)
    : HybridCanvasMessage(DocId, DiagramIndex, Family);

/// <summary>canvasStateConnect: either end may be <c>[*]</c>; <paramref name="Label"/> null when none.</summary>
public sealed record CanvasStateConnectMessage(string DocId, int DiagramIndex, string Family, string FromId, string ToId, string? Label)
    : HybridCanvasMessage(DocId, DiagramIndex, Family);

/// <summary>canvasStateDelete.</summary>
public sealed record CanvasStateDeleteMessage(string DocId, int DiagramIndex, string Family, string StateId)
    : HybridCanvasMessage(DocId, DiagramIndex, Family);

/// <summary>canvasStateDeleteTransition: parser ids (e.g. <c>__start</c>) and the 0-based occurrence.</summary>
public sealed record CanvasStateDeleteTransitionMessage(string DocId, int DiagramIndex, string Family, string From, string To, int Occurrence)
    : HybridCanvasMessage(DocId, DiagramIndex, Family);

/// <summary>
/// Typed, capped readers for the 9 v2.0 hybrid canvas page → host messages (spec §6.2 / §9.5). They read the raw
/// <c>WebMessageAsJson</c> text (the rename target is a nested object and <c>nodeIds</c> an array, which
/// <see cref="WebMessage"/> does not expose). Every reader returns null when the message is too large, has another
/// type, or a required field is missing, of the wrong JSON type or out of range: doc ids are cut to 200; node ids
/// must be JSON strings, trimmed, non-empty, ≤ 200 characters without control characters (rejected, never cut);
/// labels ≤ 500 characters without CR/LF (rejected, never cut); titles ≤ 200; arrays ≤ 200 items; integers must be
/// whole JSON numbers in range; the family must fit the message. Never throws.
/// </summary>
public static class HybridCanvasWebMessages
{
    public const int MaxMessageLength = 64 * 1024;
    public const int MaxDocIdLength = 200;
    public const int MaxIdLength = 200;
    public const int MaxLabelLength = 500;
    public const int MaxTitleLength = 200;
    public const int MaxNodeIds = 200;
    public const int MaxOccurrence = 10000;
    public const int MaxDiagramIndex = 10000;
    public const int MaxMessageIndex = 100000;

    /// <summary>Accepted <c>family</c> values (lower-case).</summary>
    public static IReadOnlyList<string> Families { get; } = new[] { "flowchart", "sequence", "er", "class", "state" };

    /// <summary>The 9 message types these readers accept.</summary>
    public static IReadOnlyList<string> MessageTypes { get; } = new[]
    {
        WebMessageTypes.CanvasRenameLabel, WebMessageTypes.CanvasAddConnectedNode, WebMessageTypes.CanvasMoveToSubgraph,
        WebMessageTypes.CanvasAddSubgraph, WebMessageTypes.CanvasSetEdgeStyle, WebMessageTypes.CanvasStateAdd,
        WebMessageTypes.CanvasStateConnect, WebMessageTypes.CanvasStateDelete, WebMessageTypes.CanvasStateDeleteTransition
    };

    /// <summary>True when <paramref name="type"/> is one of <see cref="MessageTypes"/>.</summary>
    public static bool IsHybridCanvasType(string? type)
    {
        foreach (var candidate in MessageTypes)
        {
            if (string.Equals(candidate, type, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>Reads any of the 9 messages by its <c>type</c>; null when unknown or invalid.</summary>
    public static HybridCanvasMessage? Read(string? json)
    {
        if (!TryParseRoot(json, null, out var root)) return null;
        return GetString(root, "type") switch
        {
            WebMessageTypes.CanvasRenameLabel => ReadRenameLabel(json),
            WebMessageTypes.CanvasAddConnectedNode => ReadAddConnectedNode(json),
            WebMessageTypes.CanvasMoveToSubgraph => ReadMoveToSubgraph(json),
            WebMessageTypes.CanvasAddSubgraph => ReadAddSubgraph(json),
            WebMessageTypes.CanvasSetEdgeStyle => ReadSetEdgeStyle(json),
            WebMessageTypes.CanvasStateAdd => ReadStateAdd(json),
            WebMessageTypes.CanvasStateConnect => ReadStateConnect(json),
            WebMessageTypes.CanvasStateDelete => ReadStateDelete(json),
            WebMessageTypes.CanvasStateDeleteTransition => ReadStateDeleteTransition(json),
            _ => null
        };
    }

    /// <summary>
    /// canvasRenameLabel: <c>target {kind, id?, from?, to?, occ?, index?}</c>. node / subgraph need a flowchart,
    /// state a state diagram, entity ER, class a class diagram, message a sequence diagram (needs <c>index</c>
    /// 0..100000); edge (flowchart / state / ER / class) needs <c>from</c> and <c>to</c>, <c>occ</c> 0..10000 (default 0).
    /// </summary>
    public static CanvasRenameLabelMessage? ReadRenameLabel(string? json)
    {
        if (!TryReadCommon(json, WebMessageTypes.CanvasRenameLabel, out var root, out var docId, out var index, out var family)) return null;
        if (!root.TryGetProperty("target", out var target) || target.ValueKind != JsonValueKind.Object) return null;
        if (!CanvasLabelTarget.TryParseKind(GetString(target, "kind"), out var kind)) return null;

        CanvasLabelTarget parsed;
        switch (kind)
        {
            case CanvasLabelTargetKind.Edge:
            {
                if (family is not ("flowchart" or "state" or "er" or "class")) return null;
                var from = ReadStrictId(target, "from");
                var to = ReadStrictId(target, "to");
                if (from == null || to == null || !TryReadOptionalInt(target, "occ", 0, MaxOccurrence, 0, out var occ)) return null;
                parsed = CanvasLabelTarget.ForEdge(from, to, occ);
                break;
            }
            case CanvasLabelTargetKind.Message:
            {
                if (family != "sequence") return null;
                if (!TryReadInt(target, "index", 0, MaxMessageIndex, out var messageIndex)) return null;
                parsed = CanvasLabelTarget.ForMessage(messageIndex);
                break;
            }
            default:
            {
                var expected = kind switch
                {
                    CanvasLabelTargetKind.Node or CanvasLabelTargetKind.Subgraph => "flowchart",
                    CanvasLabelTargetKind.State => "state",
                    CanvasLabelTargetKind.Entity => "er",
                    _ => "class"
                };
                if (family != expected) return null;
                var id = ReadStrictId(target, "id");
                if (id == null) return null;
                parsed = new CanvasLabelTarget(kind, id);
                break;
            }
        }

        var label = ReadLabel(root, "label", allowEmpty: kind is CanvasLabelTargetKind.Edge or CanvasLabelTargetKind.Message);
        return label == null ? null : new CanvasRenameLabelMessage(docId, index, family, parsed, label);
    }

    /// <summary>canvasAddConnectedNode (flowchart): fromId, label (non-blank), shape, edgeStyle, edgeLabel? (blank = none).</summary>
    public static CanvasAddConnectedNodeMessage? ReadAddConnectedNode(string? json)
    {
        if (!TryReadCommon(json, WebMessageTypes.CanvasAddConnectedNode, out var root, out var docId, out var index, out var family)) return null;
        if (family != "flowchart") return null;
        var from = ReadStrictId(root, "fromId");
        var label = ReadLabel(root, "label", allowEmpty: false);
        var shape = ReadChoice(root, "shape", CanvasWebMessages.Shapes);
        var style = ReadChoice(root, "edgeStyle", CanvasWebMessages.EdgeStyles);
        if (from == null || label == null || shape == null || style == null) return null;
        if (!TryReadOptionalLabel(root, "edgeLabel", out var edgeLabel)) return null;
        return new CanvasAddConnectedNodeMessage(docId, index, family, from, label, shape, style, edgeLabel);
    }

    /// <summary>canvasMoveToSubgraph (flowchart or state): nodeId; subgraphId missing / null / "" = top level.</summary>
    public static CanvasMoveToSubgraphMessage? ReadMoveToSubgraph(string? json)
    {
        if (!TryReadCommon(json, WebMessageTypes.CanvasMoveToSubgraph, out var root, out var docId, out var index, out var family)) return null;
        if (family is not ("flowchart" or "state")) return null;
        var nodeId = ReadStrictId(root, "nodeId");
        if (nodeId == null || !TryReadOptionalId(root, "subgraphId", out var subgraphId)) return null;
        return new CanvasMoveToSubgraphMessage(docId, index, family, nodeId, subgraphId);
    }

    /// <summary>canvasAddSubgraph (flowchart): title (non-blank, ≤ 200, single line), nodeIds (1–200 ids; duplicates dropped).</summary>
    public static CanvasAddSubgraphMessage? ReadAddSubgraph(string? json)
    {
        if (!TryReadCommon(json, WebMessageTypes.CanvasAddSubgraph, out var root, out var docId, out var index, out var family)) return null;
        if (family != "flowchart") return null;
        var title = GetString(root, "title")?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > MaxTitleLength || title.IndexOf('\n') >= 0 || title.IndexOf('\r') >= 0) return null;
        if (!root.TryGetProperty("nodeIds", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        var count = list.GetArrayLength();
        if (count == 0 || count > MaxNodeIds) return null;

        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in list.EnumerateArray())
        {
            var id = item.ValueKind == JsonValueKind.String ? CleanId(item.GetString()) : null;
            if (id == null) return null;
            if (seen.Add(id)) ids.Add(id);
        }
        return new CanvasAddSubgraphMessage(docId, index, family, title, ids);
    }

    /// <summary>canvasSetEdgeStyle (flowchart): from, to, occ (0..10000, default 0), edgeStyle.</summary>
    public static CanvasSetEdgeStyleMessage? ReadSetEdgeStyle(string? json)
    {
        if (!TryReadCommon(json, WebMessageTypes.CanvasSetEdgeStyle, out var root, out var docId, out var index, out var family)) return null;
        if (family != "flowchart") return null;
        var from = ReadStrictId(root, "from");
        var to = ReadStrictId(root, "to");
        var style = ReadChoice(root, "edgeStyle", CanvasWebMessages.EdgeStyles);
        if (from == null || to == null || style == null || !TryReadOptionalInt(root, "occ", 0, MaxOccurrence, 0, out var occ)) return null;
        return new CanvasSetEdgeStyleMessage(docId, index, family, from, to, occ, style);
    }

    /// <summary>canvasStateAdd (state): label (non-blank), parentId? (missing / null / "" = top level).</summary>
    public static CanvasStateAddMessage? ReadStateAdd(string? json)
    {
        if (!TryReadCommon(json, WebMessageTypes.CanvasStateAdd, out var root, out var docId, out var index, out var family)) return null;
        if (family != "state") return null;
        var label = ReadLabel(root, "label", allowEmpty: false);
        if (label == null || !TryReadOptionalId(root, "parentId", out var parentId)) return null;
        return new CanvasStateAddMessage(docId, index, family, label, parentId);
    }

    /// <summary>canvasStateConnect (state): fromId, toId (either may be <c>[*]</c>), label? (blank = none).</summary>
    public static CanvasStateConnectMessage? ReadStateConnect(string? json)
    {
        if (!TryReadCommon(json, WebMessageTypes.CanvasStateConnect, out var root, out var docId, out var index, out var family)) return null;
        if (family != "state") return null;
        var from = ReadStrictId(root, "fromId");
        var to = ReadStrictId(root, "toId");
        if (from == null || to == null || !TryReadOptionalLabel(root, "label", out var label)) return null;
        return new CanvasStateConnectMessage(docId, index, family, from, to, label);
    }

    /// <summary>canvasStateDelete (state): stateId.</summary>
    public static CanvasStateDeleteMessage? ReadStateDelete(string? json)
    {
        if (!TryReadCommon(json, WebMessageTypes.CanvasStateDelete, out var root, out var docId, out var index, out var family)) return null;
        if (family != "state") return null;
        var stateId = ReadStrictId(root, "stateId");
        return stateId == null ? null : new CanvasStateDeleteMessage(docId, index, family, stateId);
    }

    /// <summary>canvasStateDeleteTransition (state): from, to, occ (0..10000, default 0).</summary>
    public static CanvasStateDeleteTransitionMessage? ReadStateDeleteTransition(string? json)
    {
        if (!TryReadCommon(json, WebMessageTypes.CanvasStateDeleteTransition, out var root, out var docId, out var index, out var family)) return null;
        if (family != "state") return null;
        var from = ReadStrictId(root, "from");
        var to = ReadStrictId(root, "to");
        if (from == null || to == null || !TryReadOptionalInt(root, "occ", 0, MaxOccurrence, 0, out var occ)) return null;
        return new CanvasStateDeleteTransitionMessage(docId, index, family, from, to, occ);
    }

    #region Helpers

    private static bool TryReadCommon(string? json, string type, out JsonElement root, out string docId, out int index, out string family)
    {
        docId = string.Empty;
        index = -1;
        family = string.Empty;
        if (!TryParseRoot(json, type, out root)) return false;

        var rawDoc = GetString(root, "docId")?.Trim();
        if (string.IsNullOrEmpty(rawDoc)) return false;
        if (rawDoc.Length > MaxDocIdLength)
        {
            var length = char.IsHighSurrogate(rawDoc[MaxDocIdLength - 1]) ? MaxDocIdLength - 1 : MaxDocIdLength;
            rawDoc = rawDoc.Substring(0, length);
        }
        docId = rawDoc;

        if (!TryReadInt(root, "diagramIndex", 0, MaxDiagramIndex, out index)) return false;
        var rawFamily = ReadChoice(root, "family", Families);
        if (rawFamily == null) return false;
        family = rawFamily;
        return true;
    }

    /// <summary>Parses an object (or a JSON string holding one) after a length check; <paramref name="type"/> null accepts any type. Never throws.</summary>
    private static bool TryParseRoot(string? json, string? type, out JsonElement root)
    {
        root = default;
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxMessageLength) return false;
        try
        {
            JsonElement parsed;
            using (var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 }))
            {
                parsed = document.RootElement.Clone();
            }
            if (parsed.ValueKind == JsonValueKind.String)
            {
                var inner = parsed.GetString();
                if (string.IsNullOrWhiteSpace(inner) || inner.Length > MaxMessageLength) return false;
                using var innerDocument = JsonDocument.Parse(inner, new JsonDocumentOptions { MaxDepth = 16 });
                parsed = innerDocument.RootElement.Clone();
            }
            if (parsed.ValueKind != JsonValueKind.Object) return false;
            var actual = GetString(parsed, "type");
            if (string.IsNullOrEmpty(actual)) return false;
            if (type != null && !string.Equals(actual, type, StringComparison.Ordinal)) return false;
            root = parsed;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string? GetString(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    private static bool IsAbsent(JsonElement obj, string name) =>
        !obj.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null;

    /// <summary>A trimmed, non-empty id ≤ 200 characters without control characters; null otherwise.</summary>
    private static string? CleanId(string? raw)
    {
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > MaxIdLength) return null;
        foreach (var c in value)
        {
            if (char.IsControl(c)) return null;
        }
        return value;
    }

    private static string? ReadStrictId(JsonElement obj, string name) => CleanId(GetString(obj, name));

    /// <summary>Missing, null or "" → null (true); a valid id string → it (true); anything else false.</summary>
    private static bool TryReadOptionalId(JsonElement obj, string name, out string? id)
    {
        id = null;
        if (IsAbsent(obj, name)) return true;
        if (obj.GetProperty(name).ValueKind != JsonValueKind.String) return false;
        var raw = obj.GetProperty(name).GetString();
        if (string.IsNullOrWhiteSpace(raw)) return true;
        id = CleanId(raw);
        return id != null;
    }

    /// <summary>A JSON string ≤ 500 characters without CR/LF, trimmed; blank only when <paramref name="allowEmpty"/>.</summary>
    private static string? ReadLabel(JsonElement obj, string name, bool allowEmpty)
    {
        var raw = GetString(obj, name);
        if (raw == null || raw.Length > MaxLabelLength || raw.IndexOf('\n') >= 0 || raw.IndexOf('\r') >= 0) return null;
        var value = raw.Trim();
        return value.Length == 0 && !allowEmpty ? null : value;
    }

    /// <summary>Missing / null / blank → null (true); a valid label → it (true); too long, multi-line or not a string → false.</summary>
    private static bool TryReadOptionalLabel(JsonElement obj, string name, out string? label)
    {
        label = null;
        if (IsAbsent(obj, name)) return true;
        var value = ReadLabel(obj, name, allowEmpty: true);
        if (value == null) return false;
        label = value.Length == 0 ? null : value;
        return true;
    }

    private static bool TryReadInt(JsonElement obj, string name, int min, int max, out int value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var parsed)) return false;
        if (parsed < min || parsed > max) return false;
        value = parsed;
        return true;
    }

    private static bool TryReadOptionalInt(JsonElement obj, string name, int min, int max, int fallback, out int value)
    {
        value = fallback;
        return IsAbsent(obj, name) || TryReadInt(obj, name, min, max, out value);
    }

    private static string? ReadChoice(JsonElement obj, string name, IReadOnlyList<string> allowed)
    {
        var value = GetString(obj, name)?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > 32) return null;
        foreach (var candidate in allowed)
        {
            if (string.Equals(candidate, value, StringComparison.OrdinalIgnoreCase)) return candidate;
        }
        return null;
    }

    #endregion
}
