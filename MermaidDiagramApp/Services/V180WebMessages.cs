using System;
using System.Collections.Generic;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>drillRequest: drill into the sub-diagram linked from <paramref name="NodeId"/> of diagram <paramref name="DiagramIndex"/>.</summary>
public sealed record DrillRequestMessage(string DocId, int DiagramIndex, string NodeId);

/// <summary>drillNavigate: Back / Forward / Up, or a breadcrumb jump (<paramref name="Index"/> set only for <see cref="DrillAction.JumpTo"/>).</summary>
public sealed record DrillNavigateMessage(string DocId, DrillAction Action, int? Index);

/// <summary>The kind of element the page picked as the Style Inspector target (<c>None</c> clears it).</summary>
public enum StyleTargetMessageKind { None, Node, Edge, Subgraph }

/// <summary>
/// styleTargetSelected. <paramref name="Id"/> is set for nodes and subgraphs; <paramref name="FromId"/>,
/// <paramref name="ToId"/> and <paramref name="Occurrence"/> (0-based) for edges.
/// </summary>
public sealed record StyleTargetMessage(string DocId, int DiagramIndex, StyleTargetMessageKind Kind,
    string? Id, string? FromId, string? ToId, int Occurrence);

/// <summary>layoutPresetRequest: <paramref name="PresetId"/> is a Smart Layout preset id or <c>remove</c>.</summary>
public sealed record LayoutPresetRequestMessage(string DocId, int DiagramIndex, string PresetId)
{
    public bool IsRemove => string.Equals(PresetId, V180WebMessages.RemovePresetId, StringComparison.Ordinal);
}

/// <summary>createSubDiagramRequest: open Create &amp; Link Sub-Diagram for one node.</summary>
public sealed record CreateSubDiagramRequestMessage(string DocId, int DiagramIndex, string NodeId);

/// <summary>
/// Typed, capped readers for the v1.8 page → host messages (spec §5.3). Every reader returns null
/// when the message has another type or a required field is missing, blank, of the wrong type or
/// out of range. Never throws. Node ids are rejected (not cut) above 200 characters, since a cut id
/// would name another node.
/// </summary>
public static class V180WebMessages
{
    public const int MaxDocIdLength = 200;
    public const int MaxIdLength = 200;

    /// <summary>Highest breadcrumb index a jump may name (trails nest up to 12 levels).</summary>
    public const int MaxJumpIndex = 11;

    /// <summary>Highest accepted edge occurrence (same bound as the v1.6 canvas edge delete).</summary>
    public const int MaxOccurrence = 10000;

    /// <summary>The layout pill's "Remove layout settings" entry.</summary>
    public const string RemovePresetId = "remove";

    /// <summary>
    /// Accepted layout preset ids; must equal the ids of <c>MermaidLayoutPresetService.GetPresets()</c>
    /// (pinned by a test).
    /// </summary>
    public static IReadOnlyList<string> LayoutPresetIds { get; } = new[]
    {
        "compact", "balanced", "spacious", "swimlane", "elk-hierarchical", "dagre-tb", "dagre-lr"
    };

    /// <summary>drillRequest: docId (cut to 200), diagramIndex ≥ 0, nodeId non-blank and ≤ 200.</summary>
    public static DrillRequestMessage? ReadDrillRequest(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.DrillRequest)) return null;
        return ReadDocNode(message!, out var docId, out var index, out var nodeId)
            ? new DrillRequestMessage(docId, index, nodeId)
            : null;
    }

    /// <summary>
    /// drillNavigate: action is <c>back</c>, <c>forward</c>, <c>up</c> or <c>jump</c> (case-insensitive).
    /// <c>jump</c> requires <c>index</c> in 0..11; other actions ignore it (Index null).
    /// </summary>
    public static DrillNavigateMessage? ReadDrillNavigate(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.DrillNavigate)) return null;
        var docId = ReadCutId(message!, "docId", MaxDocIdLength);
        if (docId == null) return null;

        DrillAction action;
        switch (message!.GetString("action", 16)?.Trim().ToLowerInvariant())
        {
            case "back": action = DrillAction.Back; break;
            case "forward": action = DrillAction.Forward; break;
            case "up": action = DrillAction.Up; break;
            case "jump": action = DrillAction.JumpTo; break;
            default: return null;
        }

        if (action != DrillAction.JumpTo) return new DrillNavigateMessage(docId, action, null);
        return message.GetInt32("index") is int index and >= 0 and <= MaxJumpIndex
            ? new DrillNavigateMessage(docId, action, index)
            : null;
    }

    /// <summary>drillBadgesVisibility: <c>visible</c> is true or false (a JSON boolean or "true"/"false"); anything else returns null.</summary>
    public static bool? ReadDrillBadgesVisibility(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.DrillBadgesVisibility) || !message!.HasProperty("visible")) return null;
        // a value GetBoolean can't read falls back to its default, so the two defaults disagree
        var visible = message.GetBoolean("visible");
        return visible == message.GetBoolean("visible", defaultValue: true) ? visible : null;
    }

    /// <summary>
    /// styleTargetSelected: kind <c>node</c>/<c>subgraph</c> need <c>id</c>; <c>edge</c> needs
    /// <c>from</c> and <c>to</c> (<c>occurrence</c> optional, default 0, 0..10000); <c>none</c> needs nothing else.
    /// </summary>
    public static StyleTargetMessage? ReadStyleTarget(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.StyleTargetSelected)) return null;
        var docId = ReadCutId(message!, "docId", MaxDocIdLength);
        var index = message!.GetInt32("diagramIndex");
        if (docId == null || index is not >= 0) return null;

        switch (message.GetString("kind", 16)?.Trim().ToLowerInvariant())
        {
            case "none":
                return new StyleTargetMessage(docId, index.Value, StyleTargetMessageKind.None, null, null, null, 0);
            case "node":
            case "subgraph":
            {
                var id = ReadStrictId(message, "id");
                if (id == null) return null;
                var kind = string.Equals(message.GetString("kind", 16)?.Trim(), "node", StringComparison.OrdinalIgnoreCase)
                    ? StyleTargetMessageKind.Node
                    : StyleTargetMessageKind.Subgraph;
                return new StyleTargetMessage(docId, index.Value, kind, id, null, null, 0);
            }
            case "edge":
            {
                var from = ReadStrictId(message, "from");
                var to = ReadStrictId(message, "to");
                if (from == null || to == null) return null;
                var occurrence = 0;
                if (message.HasProperty("occurrence"))
                {
                    if (message.GetInt32("occurrence") is not (int o and >= 0 and <= MaxOccurrence)) return null;
                    occurrence = o;
                }
                return new StyleTargetMessage(docId, index.Value, StyleTargetMessageKind.Edge, null, from, to, occurrence);
            }
            default:
                return null;
        }
    }

    /// <summary>layoutPresetRequest: presetId must be one of <see cref="LayoutPresetIds"/> or <c>remove</c> (case-insensitive, returned lower-case).</summary>
    public static LayoutPresetRequestMessage? ReadLayoutPresetRequest(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.LayoutPresetRequest)) return null;
        var docId = ReadCutId(message!, "docId", MaxDocIdLength);
        var index = message!.GetInt32("diagramIndex");
        if (docId == null || index is not >= 0) return null;

        var presetId = message.GetString("presetId", 64)?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(presetId)) return null;
        if (presetId != RemovePresetId && !Contains(LayoutPresetIds, presetId)) return null;
        return new LayoutPresetRequestMessage(docId, index.Value, presetId);
    }

    /// <summary>createSubDiagramRequest: docId (cut to 200), diagramIndex ≥ 0, nodeId non-blank and ≤ 200.</summary>
    public static CreateSubDiagramRequestMessage? ReadCreateSubDiagramRequest(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.CreateSubDiagramRequest)) return null;
        return ReadDocNode(message!, out var docId, out var index, out var nodeId)
            ? new CreateSubDiagramRequestMessage(docId, index, nodeId)
            : null;
    }

    private static bool ReadDocNode(WebMessage message, out string docId, out int index, out string nodeId)
    {
        docId = ReadCutId(message, "docId", MaxDocIdLength) ?? string.Empty;
        var rawIndex = message.GetInt32("diagramIndex");
        nodeId = ReadStrictId(message, "nodeId") ?? string.Empty;
        index = rawIndex ?? -1;
        return docId.Length > 0 && index >= 0 && nodeId.Length > 0;
    }

    private static bool Contains(IReadOnlyList<string> values, string value)
    {
        foreach (var candidate in values)
        {
            if (string.Equals(candidate, value, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static bool Is(WebMessage? message, string type) =>
        message != null && string.Equals(message.Type, type, StringComparison.Ordinal);

    /// <summary>A required id: a JSON string, trimmed, non-empty, ≤ 200 characters, no control characters.</summary>
    private static string? ReadStrictId(WebMessage message, string name)
    {
        var value = message.GetString(name)?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > MaxIdLength) return null;
        foreach (var c in value)
        {
            if (char.IsControl(c)) return null;
        }
        return value;
    }

    private static string? ReadCutId(WebMessage message, string name, int maxLength)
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
}
