using System;
using System.Collections.Generic;

namespace MermaidDiagramApp.Services;

/// <summary>canvasSeqAddParticipant: <paramref name="Alias"/> is null when none was typed.</summary>
public sealed record CanvasSeqAddParticipantMessage(string DocId, int DiagramIndex, string Id, string? Alias, SequenceParticipantKind Kind);

/// <summary>canvasSeqAddMessage: <paramref name="Arrow"/> is one of <see cref="ExtendedCanvasWebMessages.AllowedSequenceArrows"/>.</summary>
public sealed record CanvasSeqAddMessageMessage(string DocId, int DiagramIndex, string FromId, string ToId, string Arrow, string? Label);

/// <summary>canvasSeqEditMessage: <paramref name="Label"/> may be empty (clears the text).</summary>
public sealed record CanvasSeqEditMessageMessage(string DocId, int DiagramIndex, int MessageIndex, string Label);

/// <summary>canvasSeqDeleteParticipant.</summary>
public sealed record CanvasSeqDeleteParticipantMessage(string DocId, int DiagramIndex, string Id);

/// <summary>canvasSeqDeleteMessage: <paramref name="MessageIndex"/> is the 0-based document order of message lines.</summary>
public sealed record CanvasSeqDeleteMessageMessage(string DocId, int DiagramIndex, int MessageIndex);

/// <summary>canvasErAddEntity.</summary>
public sealed record CanvasErAddEntityMessage(string DocId, int DiagramIndex, string Name);

/// <summary>canvasErAddAttribute: <paramref name="KeyType"/> (e.g. <c>PK</c>, <c>PK, FK</c>) and <paramref name="Comment"/> are optional.</summary>
public sealed record CanvasErAddAttributeMessage(string DocId, int DiagramIndex, string Entity, string DataType, string Name, string? KeyType, string? Comment);

/// <summary>canvasErConnect.</summary>
public sealed record CanvasErConnectMessage(string DocId, int DiagramIndex, string Left, string Right, ErCardinality LeftCardinality,
                                            ErCardinality RightCardinality, bool Identifying, string? Label);

/// <summary>canvasErDeleteEntity.</summary>
public sealed record CanvasErDeleteEntityMessage(string DocId, int DiagramIndex, string Name);

/// <summary>canvasErDeleteRelationship: <paramref name="Occurrence"/> is the 0-based index among left → right lines.</summary>
public sealed record CanvasErDeleteRelationshipMessage(string DocId, int DiagramIndex, string Left, string Right, int Occurrence);

/// <summary>canvasClassAdd: <paramref name="Stereotype"/> is null when none was picked.</summary>
public sealed record CanvasClassAddMessage(string DocId, int DiagramIndex, string Name, string? Stereotype);

/// <summary>canvasClassAddMember: <paramref name="Visibility"/> is <c>+</c>, <c>-</c>, <c>#</c> or <c>~</c>.</summary>
public sealed record CanvasClassAddMemberMessage(string DocId, int DiagramIndex, string ClassName, string Visibility, string Signature, bool IsMethod);

/// <summary>canvasClassConnect.</summary>
public sealed record CanvasClassConnectMessage(string DocId, int DiagramIndex, string FromClass, string ToClass, ClassRelationType Relation, string? Label);

/// <summary>canvasClassDelete.</summary>
public sealed record CanvasClassDeleteMessage(string DocId, int DiagramIndex, string Name);

/// <summary>canvasClassDeleteRelationship: the left/right tokens as written, 0-based occurrence.</summary>
public sealed record CanvasClassDeleteRelationshipMessage(string DocId, int DiagramIndex, string FromClass, string ToClass, int Occurrence);

/// <summary>The v1.7 fields of canvasPreferences; each is null when not sent or not recognised.</summary>
public sealed record ExtendedCanvasPreferencesMessage(string? SeqArrow, ErCardinality? ErLeft, ErCardinality? ErRight, bool? ErIdentifying,
                                                      ClassRelationType? ClassRelation);

/// <summary>
/// Typed, capped readers for the v1.7 sequence / ER / class Canvas Edit messages (§3.3.3),
/// following <see cref="CanvasWebMessages"/>: null when the type differs or a required field is
/// missing, blank, of the wrong type, out of range or not in its whitelist. References to
/// existing elements (≤ 200) and free text (labels, aliases, comments) are trimmed / cut to their
/// cap; names the user types for a new element (≤ 64), key types, stereotypes and member
/// signatures are rejected when too long, since a cut name would silently differ from what was
/// typed. Numbers may arrive as numeric strings; bools must be JSON bools or "true"/"false".
/// Never throws.
/// </summary>
public static class ExtendedCanvasWebMessages
{
    public const int MaxDocIdLength = 200;
    public const int MaxRefLength = 200;
    public const int MaxNewNameLength = 64;
    public const int MaxLabelLength = 500;
    public const int MaxShortTextLength = 200;
    public const int MaxKeyTypeLength = 16;
    public const int MaxStereotypeLength = 32;
    public const int MaxSignatureLength = 200;
    public const int MaxMessageIndex = 100000;
    public const int MaxOccurrence = 10000;

    /// <summary>Sequence message arrows the canvas writes (same list as <c>MermaidExtendedCanvasEditService.SequenceArrows</c>).</summary>
    public static IReadOnlyList<string> AllowedSequenceArrows { get; } = Array.AsReadOnly(new[] { "->>", "-->>", "->", "-->", "-x", "--x" });

    /// <summary>Participant kinds as sent by the page.</summary>
    public static IReadOnlyList<string> ParticipantKinds { get; } = Array.AsReadOnly(new[] { "participant", "actor" });

    /// <summary>ER cardinality names as sent by the page (in <see cref="ErCardinality"/> order).</summary>
    public static IReadOnlyList<string> ErCardinalityNames { get; } = Array.AsReadOnly(new[] { "exactlyOne", "zeroOrOne", "oneOrMore", "zeroOrMore" });

    /// <summary>Class relation names as sent by the page (in <see cref="ClassRelationType"/> order).</summary>
    public static IReadOnlyList<string> ClassRelationNames { get; } =
        Array.AsReadOnly(new[] { "inheritance", "composition", "aggregation", "association", "dependency", "realization" });

    /// <summary>Class member visibilities.</summary>
    public static IReadOnlyList<string> Visibilities { get; } = Array.AsReadOnly(new[] { "+", "-", "#", "~" });

    #region Name helpers

    /// <summary>Case-insensitive <see cref="ErCardinalityNames"/> lookup.</summary>
    public static bool TryParseErCardinalityName(string? name, out ErCardinality value)
    {
        var index = IndexOf(ErCardinalityNames, name?.Trim(), StringComparison.OrdinalIgnoreCase);
        value = index >= 0 ? (ErCardinality)index : default;
        return index >= 0;
    }

    /// <summary>The page / settings name of <paramref name="value"/> (<c>exactlyOne</c>, …).</summary>
    public static string GetErCardinalityName(ErCardinality value) =>
        (int)value >= 0 && (int)value < ErCardinalityNames.Count ? ErCardinalityNames[(int)value] : ErCardinalityNames[0];

    /// <summary>Case-insensitive <see cref="ClassRelationNames"/> lookup.</summary>
    public static bool TryParseClassRelationName(string? name, out ClassRelationType value)
    {
        var index = IndexOf(ClassRelationNames, name?.Trim(), StringComparison.OrdinalIgnoreCase);
        value = index >= 0 ? (ClassRelationType)index : default;
        return index >= 0;
    }

    /// <summary>The page / settings name of <paramref name="value"/> (<c>association</c>, …).</summary>
    public static string GetClassRelationName(ClassRelationType value) =>
        (int)value >= 0 && (int)value < ClassRelationNames.Count ? ClassRelationNames[(int)value] : "association";

    /// <summary>Exact (ordinal) match against <see cref="AllowedSequenceArrows"/>; returns the canonical instance.</summary>
    public static string? NormalizeSequenceArrow(string? arrow)
    {
        var index = IndexOf(AllowedSequenceArrows, arrow?.Trim(), StringComparison.Ordinal);
        return index >= 0 ? AllowedSequenceArrows[index] : null;
    }

    #endregion

    #region Sequence

    /// <summary>canvasSeqAddParticipant: <c>id</c> ≤ 64 (rejected when longer), <c>alias?</c> cut to 200, <c>kind</c> participant|actor.</summary>
    public static CanvasSeqAddParticipantMessage? ReadSeqAddParticipant(WebMessage? message)
    {
        if (!Begin(message, WebMessageTypes.CanvasSeqAddParticipant, out var docId, out var index)) return null;
        var id = ReadNewName(message!, "id", MaxNewNameLength);
        var kindIndex = IndexOf(ParticipantKinds, ReadToken(message!, "kind"), StringComparison.OrdinalIgnoreCase);
        if (id == null || kindIndex < 0) return null;
        return new CanvasSeqAddParticipantMessage(docId!, index, id, ReadText(message!, "alias", MaxShortTextLength), (SequenceParticipantKind)kindIndex);
    }

    /// <summary>canvasSeqAddMessage: <c>fromId</c>/<c>toId</c> cut to 200, <c>arrow</c> whitelisted, <c>label?</c> cut to 500.</summary>
    public static CanvasSeqAddMessageMessage? ReadSeqAddMessage(WebMessage? message)
    {
        if (!Begin(message, WebMessageTypes.CanvasSeqAddMessage, out var docId, out var index)) return null;
        var from = ReadRef(message!, "fromId");
        var to = ReadRef(message!, "toId");
        var arrow = NormalizeSequenceArrow(message!.GetString("arrow", 16));
        if (from == null || to == null || arrow == null) return null;
        return new CanvasSeqAddMessageMessage(docId!, index, from, to, arrow, ReadText(message, "label", MaxLabelLength));
    }

    /// <summary>canvasSeqEditMessage: <c>messageIndex</c> 0..100000, <c>label</c> required but may be empty (cut to 500).</summary>
    public static CanvasSeqEditMessageMessage? ReadSeqEditMessage(WebMessage? message)
    {
        if (!Begin(message, WebMessageTypes.CanvasSeqEditMessage, out var docId, out var index)) return null;
        var messageIndex = ReadRange(message!, "messageIndex", MaxMessageIndex);
        var label = message!.GetString("label", MaxLabelLength);
        if (messageIndex == null || label == null) return null;
        return new CanvasSeqEditMessageMessage(docId!, index, messageIndex.Value, label.Trim());
    }

    /// <summary>canvasSeqDeleteParticipant: <c>id</c> cut to 200.</summary>
    public static CanvasSeqDeleteParticipantMessage? ReadSeqDeleteParticipant(WebMessage? message)
    {
        if (!Begin(message, WebMessageTypes.CanvasSeqDeleteParticipant, out var docId, out var index)) return null;
        var id = ReadRef(message!, "id");
        return id == null ? null : new CanvasSeqDeleteParticipantMessage(docId!, index, id);
    }

    /// <summary>canvasSeqDeleteMessage: <c>messageIndex</c> 0..100000.</summary>
    public static CanvasSeqDeleteMessageMessage? ReadSeqDeleteMessage(WebMessage? message)
    {
        if (!Begin(message, WebMessageTypes.CanvasSeqDeleteMessage, out var docId, out var index)) return null;
        var messageIndex = ReadRange(message!, "messageIndex", MaxMessageIndex);
        return messageIndex == null ? null : new CanvasSeqDeleteMessageMessage(docId!, index, messageIndex.Value);
    }

    #endregion

    #region ER

    /// <summary>canvasErAddEntity: <c>name</c> ≤ 64 (rejected when longer).</summary>
    public static CanvasErAddEntityMessage? ReadErAddEntity(WebMessage? message)
    {
        if (!Begin(message, WebMessageTypes.CanvasErAddEntity, out var docId, out var index)) return null;
        var name = ReadNewName(message!, "name", MaxNewNameLength);
        return name == null ? null : new CanvasErAddEntityMessage(docId!, index, name);
    }

    /// <summary>
    /// canvasErAddAttribute: <c>entity</c> cut to 200; <c>dataType</c>, <c>name</c> ≤ 64 and
    /// <c>keyType?</c> ≤ 16 rejected when longer; <c>comment?</c> cut to 200.
    /// </summary>
    public static CanvasErAddAttributeMessage? ReadErAddAttribute(WebMessage? message)
    {
        if (!Begin(message, WebMessageTypes.CanvasErAddAttribute, out var docId, out var index)) return null;
        var entity = ReadRef(message!, "entity");
        var dataType = ReadNewName(message!, "dataType", MaxNewNameLength);
        var name = ReadNewName(message!, "name", MaxNewNameLength);
        if (entity == null || dataType == null || name == null) return null;
        if (!TryReadOptionalName(message!, "keyType", MaxKeyTypeLength, out var keyType)) return null;
        return new CanvasErAddAttributeMessage(docId!, index, entity, dataType, name, keyType, ReadText(message!, "comment", MaxShortTextLength));
    }

    /// <summary>
    /// canvasErConnect: <c>left</c>/<c>right</c> cut to 200, both cardinalities from
    /// <see cref="ErCardinalityNames"/>, <c>identifying</c> a bool (required), <c>label?</c> cut to 200.
    /// </summary>
    public static CanvasErConnectMessage? ReadErConnect(WebMessage? message)
    {
        if (!Begin(message, WebMessageTypes.CanvasErConnect, out var docId, out var index)) return null;
        var left = ReadRef(message!, "left");
        var right = ReadRef(message!, "right");
        var identifying = WorkspaceWebMessages.ReadStrictBool(message!, "identifying");
        if (left == null || right == null || identifying == null) return null;
        if (!TryParseErCardinalityName(ReadToken(message!, "leftCardinality"), out var leftCardinality)) return null;
        if (!TryParseErCardinalityName(ReadToken(message!, "rightCardinality"), out var rightCardinality)) return null;
        return new CanvasErConnectMessage(docId!, index, left, right, leftCardinality, rightCardinality, identifying.Value,
            ReadText(message!, "label", MaxShortTextLength));
    }

    /// <summary>canvasErDeleteEntity: <c>name</c> cut to 200.</summary>
    public static CanvasErDeleteEntityMessage? ReadErDeleteEntity(WebMessage? message)
    {
        if (!Begin(message, WebMessageTypes.CanvasErDeleteEntity, out var docId, out var index)) return null;
        var name = ReadRef(message!, "name");
        return name == null ? null : new CanvasErDeleteEntityMessage(docId!, index, name);
    }

    /// <summary>canvasErDeleteRelationship: <c>left</c>/<c>right</c> cut to 200, <c>occurrence</c> 0..10000.</summary>
    public static CanvasErDeleteRelationshipMessage? ReadErDeleteRelationship(WebMessage? message)
    {
        if (!Begin(message, WebMessageTypes.CanvasErDeleteRelationship, out var docId, out var index)) return null;
        var left = ReadRef(message!, "left");
        var right = ReadRef(message!, "right");
        var occurrence = ReadRange(message!, "occurrence", MaxOccurrence);
        if (left == null || right == null || occurrence == null) return null;
        return new CanvasErDeleteRelationshipMessage(docId!, index, left, right, occurrence.Value);
    }

    #endregion

    #region Class

    /// <summary>canvasClassAdd: <c>name</c> ≤ 64 and <c>stereotype?</c> ≤ 32, both rejected when longer.</summary>
    public static CanvasClassAddMessage? ReadClassAdd(WebMessage? message)
    {
        if (!Begin(message, WebMessageTypes.CanvasClassAdd, out var docId, out var index)) return null;
        var name = ReadNewName(message!, "name", MaxNewNameLength);
        if (name == null) return null;
        if (!TryReadOptionalName(message!, "stereotype", MaxStereotypeLength, out var stereotype)) return null;
        return new CanvasClassAddMessage(docId!, index, name, stereotype);
    }

    /// <summary>
    /// canvasClassAddMember: <c>className</c> cut to 200, <c>visibility</c> one of <c>+ - # ~</c>,
    /// <c>signature</c> ≤ 200 (rejected when longer), <c>isMethod</c> a bool (required).
    /// </summary>
    public static CanvasClassAddMemberMessage? ReadClassAddMember(WebMessage? message)
    {
        if (!Begin(message, WebMessageTypes.CanvasClassAddMember, out var docId, out var index)) return null;
        var className = ReadRef(message!, "className");
        var visibilityIndex = IndexOf(Visibilities, message!.GetString("visibility", 8)?.Trim(), StringComparison.Ordinal);
        var signature = ReadNewName(message, "signature", MaxSignatureLength);
        var isMethod = WorkspaceWebMessages.ReadStrictBool(message, "isMethod");
        if (className == null || visibilityIndex < 0 || signature == null || isMethod == null) return null;
        return new CanvasClassAddMemberMessage(docId!, index, className, Visibilities[visibilityIndex], signature, isMethod.Value);
    }

    /// <summary>canvasClassConnect: <c>fromClass</c>/<c>toClass</c> cut to 200, <c>relation</c> from <see cref="ClassRelationNames"/>, <c>label?</c> cut to 200.</summary>
    public static CanvasClassConnectMessage? ReadClassConnect(WebMessage? message)
    {
        if (!Begin(message, WebMessageTypes.CanvasClassConnect, out var docId, out var index)) return null;
        var from = ReadRef(message!, "fromClass");
        var to = ReadRef(message!, "toClass");
        if (from == null || to == null) return null;
        if (!TryParseClassRelationName(ReadToken(message!, "relation"), out var relation)) return null;
        return new CanvasClassConnectMessage(docId!, index, from, to, relation, ReadText(message!, "label", MaxShortTextLength));
    }

    /// <summary>canvasClassDelete: <c>name</c> cut to 200.</summary>
    public static CanvasClassDeleteMessage? ReadClassDelete(WebMessage? message)
    {
        if (!Begin(message, WebMessageTypes.CanvasClassDelete, out var docId, out var index)) return null;
        var name = ReadRef(message!, "name");
        return name == null ? null : new CanvasClassDeleteMessage(docId!, index, name);
    }

    /// <summary>canvasClassDeleteRelationship: <c>fromClass</c>/<c>toClass</c> cut to 200, <c>occurrence</c> 0..10000.</summary>
    public static CanvasClassDeleteRelationshipMessage? ReadClassDeleteRelationship(WebMessage? message)
    {
        if (!Begin(message, WebMessageTypes.CanvasClassDeleteRelationship, out var docId, out var index)) return null;
        var from = ReadRef(message!, "fromClass");
        var to = ReadRef(message!, "toClass");
        var occurrence = ReadRange(message!, "occurrence", MaxOccurrence);
        if (from == null || to == null || occurrence == null) return null;
        return new CanvasClassDeleteRelationshipMessage(docId!, index, from, to, occurrence.Value);
    }

    #endregion

    /// <summary>
    /// The v1.7 fields of a <c>canvasPreferences</c> message (<c>seqArrow</c>, <c>erLeft</c>,
    /// <c>erRight</c>, <c>erIdentifying</c>, <c>classRelation</c>), all optional. Unknown values become
    /// null; null when none is usable. The v1.6 fields stay with <see cref="CanvasWebMessages.ReadPreferences"/>.
    /// </summary>
    public static ExtendedCanvasPreferencesMessage? ReadPreferences(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.CanvasPreferences)) return null;
        var arrow = NormalizeSequenceArrow(message!.GetString("seqArrow", 16));
        ErCardinality? left = TryParseErCardinalityName(ReadToken(message, "erLeft"), out var l) ? l : null;
        ErCardinality? right = TryParseErCardinalityName(ReadToken(message, "erRight"), out var r) ? r : null;
        var identifying = WorkspaceWebMessages.ReadStrictBool(message, "erIdentifying");
        ClassRelationType? relation = TryParseClassRelationName(ReadToken(message, "classRelation"), out var c) ? c : null;
        if (arrow == null && left == null && right == null && identifying == null && relation == null) return null;
        return new ExtendedCanvasPreferencesMessage(arrow, left, right, identifying, relation);
    }

    private static bool Begin(WebMessage? message, string type, out string? docId, out int diagramIndex)
    {
        docId = null;
        diagramIndex = -1;
        if (!Is(message, type)) return false;
        docId = ReadCut(message!, "docId", MaxDocIdLength);
        diagramIndex = message!.GetInt32("diagramIndex") is int index and >= 0 ? index : -1;
        return docId != null && diagramIndex >= 0;
    }

    private static bool Is(WebMessage? message, string type) =>
        message != null && string.Equals(message.Type, type, StringComparison.Ordinal);

    /// <summary>Reference to an existing element: non-blank, trimmed, cut to 200.</summary>
    private static string? ReadRef(WebMessage message, string name) => ReadCut(message, name, MaxRefLength);

    private static string? ReadCut(WebMessage message, string name, int maxLength)
    {
        var value = message.GetString(name)?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        return Cut(value, maxLength);
    }

    /// <summary>A name typed for a new element: non-blank, trimmed, null when longer than <paramref name="maxLength"/>.</summary>
    private static string? ReadNewName(WebMessage message, string name, int maxLength)
    {
        var value = message.GetString(name)?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > maxLength) return null;
        return value;
    }

    /// <summary>Optional short name: absent/blank → true with null; too long or not a string-like value → false.</summary>
    private static bool TryReadOptionalName(WebMessage message, string name, int maxLength, out string? value)
    {
        value = null;
        if (!message.HasProperty(name)) return true;
        var raw = message.GetString(name);
        if (raw == null) return false;
        raw = raw.Trim();
        if (raw.Length == 0) return true;
        if (raw.Length > maxLength) return false;
        value = raw;
        return true;
    }

    /// <summary>Optional free text: blank → null, else cut to <paramref name="maxLength"/>.</summary>
    private static string? ReadText(WebMessage message, string name, int maxLength)
    {
        var value = message.GetString(name, maxLength);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string? ReadToken(WebMessage message, string name) => message.GetString(name, 32)?.Trim();

    private static int? ReadRange(WebMessage message, string name, int max) =>
        message.GetInt32(name) is int value and >= 0 && value <= max ? value : null;

    private static string Cut(string value, int maxLength)
    {
        if (value.Length <= maxLength) return value;
        var length = char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
        return value.Substring(0, length);
    }

    private static int IndexOf(IReadOnlyList<string> values, string? value, StringComparison comparison)
    {
        if (string.IsNullOrEmpty(value)) return -1;
        for (var i = 0; i < values.Count; i++)
        {
            if (string.Equals(values[i], value, comparison)) return i;
        }
        return -1;
    }
}
