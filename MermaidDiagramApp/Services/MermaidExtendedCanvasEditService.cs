using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Canvas Edit source operations for sequence, ER and class diagrams (v1.7). Every operation is
    /// a pure function of the text that returns the updated text and exactly one
    /// <see cref="SourceEdit"/> (one contiguous line range, so one undo step in the editor). Bad input
    /// gives a failed result with the input text unchanged, never an exception. Line numbers in
    /// results are 1-based document lines; <c>diagramIndex</c> and <c>messageIndex</c> are 0-based.
    /// </summary>
    public static class MermaidExtendedCanvasEditService
    {
        /// <summary>Hint shown for diagram families the canvas can't edit (C13).</summary>
        public const string UnsupportedDiagramMessage = "Canvas editing supports flowchart, sequence, ER and class diagrams";

        private const int MaxIdLength = 64;
        private const int MaxAliasLength = 200;
        private const int MaxShortLabelLength = 200;
        private const int MaxSignatureLength = 200;
        private const int MaxCommentLength = 200;
        private const string RelationshipGoneMessage = "That relationship no longer exists. Click it again.";

        private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;
        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(200);

        private static readonly string[] Arrows = { "->>", "-->>", "->", "-->", "-x", "--x" };

        /// <summary>The sequence arrows the canvas can write: <c>->></c>, <c>-->></c>, <c>-></c>, <c>--></c>, <c>-x</c>, <c>--x</c>.</summary>
        public static IReadOnlyList<string> SequenceArrows { get; } = Array.AsReadOnly(Arrows);

        /// <summary>
        /// True (default): <see cref="AddEntity"/> writes an empty block <c>Name {</c> / <c>}</c>.
        /// False: a bare <c>Name</c> line (fallback if Mermaid rejects empty blocks, risk R3).
        /// </summary>
        internal static bool ErEmptyBlockStyle { get; set; } = true;

        private static readonly string[] SequenceReserved =
        {
            "end", "participant", "actor", "as", "loop", "alt", "else", "opt", "par", "and", "rect", "note", "over", "left", "right",
            "of", "activate", "deactivate", "box", "critical", "break", "option", "create", "destroy", "autonumber", "title"
        };

        private static readonly string[] ErReserved = { "erDiagram", "style", "classDef", "class", "direction", "title", "accTitle", "accDescr" };

        private static readonly string[] ClassReserved =
        {
            "classDiagram", "class", "namespace", "note", "click", "link", "callback", "style", "cssClass", "classDef", "direction", "title", "accTitle", "accDescr"
        };

        private static readonly string[] KnownStereotypes = { "interface", "abstract", "enumeration", "service" };

        private static readonly string[] Visibilities = { "+", "-", "#", "~", "" };

        private static readonly Regex ValidId = new(@"^[A-Za-z_][A-Za-z0-9_]*$", Options, Timeout);
        private static readonly Regex ValidEntityName = new(@"^[A-Za-z_][A-Za-z0-9_-]*$", Options, Timeout);
        private static readonly Regex ValidAttributeType = new(@"^[A-Za-z][A-Za-z0-9_()\[\],.-]*$", Options, Timeout);
        private static readonly Regex ValidAttributeName = new(@"^[A-Za-z_*][A-Za-z0-9_-]*$", Options, Timeout);
        private static readonly Regex ValidClassName = new(@"^[A-Za-z_][A-Za-z0-9_]*(~[A-Za-z0-9_, <>]+~)?$", Options, Timeout);
        private static readonly Regex CustomStereotype = new(@"^[A-Za-z][A-Za-z0-9 _-]{0,30}$", Options, Timeout);
        private static readonly Regex SingleWord = new(@"^[A-Za-z0-9_]+$", Options, Timeout);

        private static readonly Regex StyleLine = new(@"^\s*style\s+(?<name>[^\s,]+)", Options, Timeout);
        private static readonly Regex ErClassLine = new(@"^(?<lead>\s*class\s+)(?<list>[^\s]+)(?<rest>\s+.*)$", Options, Timeout);
        private static readonly Regex CssClassLine = new(@"^(?<lead>\s*cssClass\s+"")(?<list>[^""]*)(?<rest>"".*)$", Options, Timeout);

        #region Parsing helpers

        /// <summary>
        /// Parses a cardinality name (<c>exactlyOne|zeroOrOne|oneOrMore|zeroOrMore</c>, any case) or
        /// symbol of either side (<c>||</c>, <c>|o</c>, <c>o|</c>, <c>}|</c>, <c>|{</c>, <c>}o</c>, <c>o{</c>).
        /// </summary>
        public static bool TryParseErCardinality(string? token, out ErCardinality value)
        {
            value = ErCardinality.ExactlyOne;
            switch (token?.Trim())
            {
                case "||": value = ErCardinality.ExactlyOne; return true;
                case "|o": case "o|": value = ErCardinality.ZeroOrOne; return true;
                case "}|": case "|{": value = ErCardinality.OneOrMore; return true;
                case "}o": case "o{": value = ErCardinality.ZeroOrMore; return true;
            }
            switch (token?.Trim().ToLowerInvariant())
            {
                case "exactlyone": value = ErCardinality.ExactlyOne; return true;
                case "zeroorone": value = ErCardinality.ZeroOrOne; return true;
                case "oneormore": value = ErCardinality.OneOrMore; return true;
                case "zeroormore": value = ErCardinality.ZeroOrMore; return true;
                default: return false;
            }
        }

        /// <summary>Parses <c>inheritance|composition|aggregation|association|dependency|realization</c> (any case, trimmed).</summary>
        public static bool TryParseClassRelation(string? value, out ClassRelationType type)
        {
            type = ClassRelationType.Association;
            switch (value?.Trim().ToLowerInvariant())
            {
                case "inheritance": type = ClassRelationType.Inheritance; return true;
                case "composition": type = ClassRelationType.Composition; return true;
                case "aggregation": type = ClassRelationType.Aggregation; return true;
                case "association": type = ClassRelationType.Association; return true;
                case "dependency": type = ClassRelationType.Dependency; return true;
                case "realization": type = ClassRelationType.Realization; return true;
                default: return false;
            }
        }

        /// <summary>The left-side symbol of a cardinality (<c>||</c>, <c>|o</c>, <c>}|</c>, <c>}o</c>).</summary>
        internal static string LeftSymbol(ErCardinality value) => value switch
        {
            ErCardinality.ExactlyOne => "||",
            ErCardinality.ZeroOrOne => "|o",
            ErCardinality.OneOrMore => "}|",
            _ => "}o"
        };

        /// <summary>The right-side symbol of a cardinality (<c>||</c>, <c>o|</c>, <c>|{</c>, <c>o{</c>).</summary>
        internal static string RightSymbol(ErCardinality value) => value switch
        {
            ErCardinality.ExactlyOne => "||",
            ErCardinality.ZeroOrOne => "o|",
            ErCardinality.OneOrMore => "|{",
            _ => "o{"
        };

        /// <summary>Escapes sequence text: <c>#</c> → <c>#35;</c>, <c>;</c> → <c>#59;</c>, line breaks → <c>&lt;br/&gt;</c>.</summary>
        internal static string EscapeSequenceText(string text)
        {
            var builder = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                switch (c)
                {
                    case '#': builder.Append("#35;"); break;
                    case ';': builder.Append("#59;"); break;
                    case '\r':
                        if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                        builder.Append("<br/>");
                        break;
                    case '\n': builder.Append("<br/>"); break;
                    default: builder.Append(c); break;
                }
            }
            return builder.ToString();
        }

        private static string FlattenLineBreaks(string text) => text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');

        #endregion

        #region Sequence

        /// <summary>
        /// Adds <c>participant Id [as alias]</c> / <c>actor Id [as alias]</c> after the last top-level
        /// declaration (else after the header and its <c>title|accTitle|accDescr|autonumber</c> lines).
        /// </summary>
        public static CanvasEditResult AddParticipant(string? source, int diagramIndex, string id, string? alias = null, SequenceParticipantKind kind = SequenceParticipantKind.Participant, bool? isMarkdown = null) =>
            Guard(source, () =>
            {
                if (!TryPrepare(source, diagramIndex, isMarkdown, "sequence", out var context, out var failure)) return failure!;
                var model = SequenceStatementParser.Parse(context.Lines, context.Block);
                if (model == null) return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                if (!Enum.IsDefined(kind)) return CanvasEditResult.Fail(source, "Pick participant or actor");

                var error = ValidateIdentifier(id, SequenceReserved, "Participant");
                if (error != null) return CanvasEditResult.Fail(source, error);
                if (model.HasParticipant(id)) return CanvasEditResult.Fail(source, $"Participant '{id}' already exists");

                var aliasText = alias?.Trim() ?? string.Empty;
                if (aliasText.Length > MaxAliasLength) return CanvasEditResult.Fail(source, $"Aliases are limited to {MaxAliasLength} characters");

                int anchor;
                string indent;
                var lastDeclaration = model.Declarations.LastOrDefault(d => d.Depth == 0 && !d.IsCreate);
                if (lastDeclaration != null)
                {
                    anchor = lastDeclaration.Line;
                    indent = MermaidSourceEditService.LeadingWhitespace(context.Lines[anchor - 1]);
                }
                else
                {
                    anchor = context.Block.HeaderLine;
                    foreach (var line in model.Lines.Where(l => l.Line > context.Block.HeaderLine))
                    {
                        if (line.Kind == SequenceLineKind.Directive) anchor = line.Line;
                        else if (line.Kind is not (SequenceLineKind.Blank or SequenceLineKind.Comment)) break;
                    }
                    indent = BodyIndent(context);
                }

                var keyword = kind == SequenceParticipantKind.Actor ? "actor" : "participant";
                var newLine = indent + keyword + " " + id + (aliasText.Length > 0 ? " as " + EscapeSequenceText(aliasText) : string.Empty);
                return InsertAfter(context, anchor, new[] { newLine }, $"Added {keyword} {id}") with { NodeId = id };
            });

        /// <summary>
        /// Appends <c>From{arrow}To: label</c> at the end of the diagram body, at top level. The arrow
        /// must be one of <see cref="SequenceArrows"/>; both participants must exist (declared or implicit).
        /// </summary>
        public static CanvasEditResult AddSequenceMessage(string? source, int diagramIndex, string fromId, string toId, string arrowStyle, string? label, bool? isMarkdown = null) =>
            Guard(source, () =>
            {
                if (!TryPrepare(source, diagramIndex, isMarkdown, "sequence", out var context, out var failure)) return failure!;
                var model = SequenceStatementParser.Parse(context.Lines, context.Block);
                if (model == null) return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);

                if (arrowStyle == null || !Arrows.Contains(arrowStyle, StringComparer.Ordinal)) return CanvasEditResult.Fail(source, "Pick an arrow style");
                foreach (var endpoint in new[] { fromId, toId })
                {
                    if (!model.HasParticipant(endpoint)) return CanvasEditResult.Fail(source, $"Unknown participant '{endpoint}'");
                }

                var text = label?.Trim() ?? string.Empty;
                if (text.Length > MermaidSourceEditService.MaxLabelLength) return CanvasEditResult.Fail(source, $"Labels are limited to {MermaidSourceEditService.MaxLabelLength} characters");

                var open = model.Blocks.LastOrDefault(b => b.EndLine == 0);
                if (open != null) return CanvasEditResult.Fail(source, $"Close the open '{open.Keyword}' block first");

                var newLine = BodyIndent(context) + fromId + arrowStyle + toId + ": " + EscapeSequenceText(text);
                return InsertAfter(context, LastBodyLine(context), new[] { newLine }, $"Added message {fromId} {arrowStyle} {toId}") with { NodeId = fromId };
            });

        /// <summary>
        /// Replaces the text after the first <c>:</c> of message <paramref name="messageIndex"/> (0-based
        /// document order of message lines), keeping the arrow and activation markers.
        /// </summary>
        public static CanvasEditResult EditSequenceMessageLabel(string? source, int diagramIndex, int messageIndex, string? newLabel, bool? isMarkdown = null) =>
            Guard(source, () =>
            {
                if (!TryPrepare(source, diagramIndex, isMarkdown, "sequence", out var context, out var failure)) return failure!;
                var model = SequenceStatementParser.Parse(context.Lines, context.Block);
                if (model == null || messageIndex < 0 || messageIndex >= model.Messages.Count)
                {
                    return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                }

                var text = newLabel?.Trim() ?? string.Empty;
                if (text.Length > MermaidSourceEditService.MaxLabelLength) return CanvasEditResult.Fail(source, $"Labels are limited to {MermaidSourceEditService.MaxLabelLength} characters");

                var message = model.Messages[messageIndex];
                var lineText = context.Lines[message.Line - 1];
                if (message.ColonIndex < 0 || message.ColonIndex >= lineText.Length || lineText[message.ColonIndex] != ':')
                {
                    return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                }
                var newText = lineText.Substring(0, message.ColonIndex + 1) + " " + EscapeSequenceText(text);
                var edit = new SourceEdit(message.Line, 1, new[] { newText }, new[] { lineText });
                return Succeed(context, edit, message.Line, $"Edited message {message.From} {message.Arrow} {message.To}") with { NodeId = message.From };
            });

        /// <summary>
        /// Deletes participant <paramref name="id"/>: its declarations, <c>destroy</c>, <c>activate</c>/<c>deactivate</c>
        /// and <c>link(s)</c> lines, every message from or to it and every note that references it, in one
        /// range edit. <see cref="CanvasEditResult.RemovedEdgeCount"/> is the number of removed messages.
        /// </summary>
        public static CanvasEditResult DeleteParticipant(string? source, int diagramIndex, string id, bool? isMarkdown = null) =>
            Guard(source, () =>
            {
                if (!TryPrepare(source, diagramIndex, isMarkdown, "sequence", out var context, out var failure)) return failure!;
                var model = SequenceStatementParser.Parse(context.Lines, context.Block);
                if (model == null) return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                if (!model.HasParticipant(id)) return CanvasEditResult.Fail(source, $"Participant '{id}' not found");

                var removed = new HashSet<int>();
                foreach (var declaration in model.Declarations.Where(d => d.Id == id)) removed.Add(declaration.Line);
                foreach (var line in model.Lines.Where(l => l.Target == id && l.Kind is SequenceLineKind.Activation or SequenceLineKind.Destroy or SequenceLineKind.Link))
                {
                    removed.Add(line.Line);
                }
                var messages = model.Messages.Where(m => m.From == id || m.To == id).ToList();
                foreach (var message in messages) removed.Add(message.Line);
                foreach (var note in model.Notes.Where(n => n.Participants.Contains(id, StringComparer.Ordinal))) removed.Add(note.Line);

                var count = messages.Count;
                var summary = $"Deleted {id}" + (count == 0 ? string.Empty : $" and {count} message{(count == 1 ? string.Empty : "s")}");
                return BuildSpanResult(context, removed.ToDictionary(l => l, _ => new List<string>()), summary, EmptySequenceBlocks(model, removed))
                    with { NodeId = id, RemovedEdgeCount = count };
            });

        /// <summary>Deletes message <paramref name="messageIndex"/> (0-based document order of message lines).</summary>
        public static CanvasEditResult DeleteSequenceMessage(string? source, int diagramIndex, int messageIndex, bool? isMarkdown = null) =>
            Guard(source, () =>
            {
                if (!TryPrepare(source, diagramIndex, isMarkdown, "sequence", out var context, out var failure)) return failure!;
                var model = SequenceStatementParser.Parse(context.Lines, context.Block);
                if (model == null || messageIndex < 0 || messageIndex >= model.Messages.Count)
                {
                    return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                }

                var message = model.Messages[messageIndex];
                var removed = new HashSet<int> { message.Line };
                return BuildSpanResult(context, new Dictionary<int, List<string>> { [message.Line] = new() },
                        $"Deleted message {message.From} {message.Arrow} {message.To}", EmptySequenceBlocks(model, removed))
                    with { NodeId = message.From, RemovedEdgeCount = 1 };
            });

        /// <summary>"An empty '{block}' block remains" for every block whose statements were all removed.</summary>
        private static IReadOnlyList<string> EmptySequenceBlocks(SequenceModel model, ISet<int> removed)
        {
            var warnings = new List<string>();
            foreach (var span in model.Blocks.Where(b => b.EndLine > 0))
            {
                var statements = model.Lines
                    .Where(l => l.Line > span.StartLine && l.Line < span.EndLine
                                && l.Kind is not (SequenceLineKind.Blank or SequenceLineKind.Comment or SequenceLineKind.BlockContinuation))
                    .ToList();
                if (statements.Count > 0 && statements.All(l => removed.Contains(l.Line)))
                {
                    var warning = $"An empty '{span.Keyword}' block remains";
                    if (!warnings.Contains(warning)) warnings.Add(warning);
                }
            }
            return warnings;
        }

        #endregion

        #region ER

        /// <summary>Appends an empty entity block <c>Name {</c> / <c>}</c> (or a bare line, see <see cref="ErEmptyBlockStyle"/>) at the end of the body.</summary>
        public static CanvasEditResult AddEntity(string? source, int diagramIndex, string entityName, bool? isMarkdown = null) =>
            Guard(source, () =>
            {
                if (!TryPrepareEr(source, diagramIndex, isMarkdown, out var context, out var model, out var failure)) return failure!;

                var error = ValidateEntityName(entityName);
                if (error != null) return CanvasEditResult.Fail(source, error);
                if (model.Find(entityName) != null) return CanvasEditResult.Fail(source, $"Entity '{entityName}' already exists");

                var indent = BodyIndent(context);
                var newLines = ErEmptyBlockStyle
                    ? new[] { indent + entityName + " {", indent + "}" }
                    : new[] { indent + entityName };
                return InsertAfter(context, LastBodyLine(context), newLines, $"Added entity {entityName}") with { NodeId = entityName };
            });

        /// <summary>
        /// Adds <c>type name [PK, FK, UK] ["comment"]</c> to the entity: before the <c>}</c> of its last block,
        /// or in a new block at the end of the body when the entity has none.
        /// </summary>
        public static CanvasEditResult AddEntityAttribute(string? source, int diagramIndex, string entityName, string dataType, string attributeName, string? keyType = null, string? comment = null, bool? isMarkdown = null) =>
            Guard(source, () =>
            {
                if (!TryPrepareEr(source, diagramIndex, isMarkdown, out var context, out var model, out var failure)) return failure!;
                var entity = model.Find(entityName);
                if (entity == null) return CanvasEditResult.Fail(source, $"Entity '{entityName}' not found");

                var type = dataType?.Trim() ?? string.Empty;
                if (type.Length == 0 || type.Length > MaxIdLength || !ValidAttributeType.IsMatch(type))
                {
                    return CanvasEditResult.Fail(source, $"Attribute types use letters, digits and _()[],.- (up to {MaxIdLength} characters)");
                }
                var name = attributeName?.Trim() ?? string.Empty;
                if (name.Length == 0 || name.Length > MaxIdLength || !ValidAttributeName.IsMatch(name))
                {
                    return CanvasEditResult.Fail(source, $"Attribute names use letters, digits, _ and - (up to {MaxIdLength} characters)");
                }
                if (!TryNormalizeKeys(keyType, out var keys)) return CanvasEditResult.Fail(source, "Key types are PK, FK and UK");
                if (entity.Attributes.Any(a => a.Name == name)) return CanvasEditResult.Fail(source, $"Attribute '{name}' already exists");

                var note = FlattenLineBreaks(comment ?? string.Empty).Replace('"', '\'').Trim();
                if (note.Length > MaxCommentLength) note = note.Substring(0, MaxCommentLength).TrimEnd();

                var attribute = type + " " + name + (keys.Length > 0 ? " " + keys : string.Empty) + (note.Length > 0 ? " \"" + note + "\"" : string.Empty);
                var summary = $"Added attribute {name} to {entity.Name}";
                var block = entity.Blocks.LastOrDefault(b => b.EndLine > 0);
                if (block == null)
                {
                    var indent = BodyIndent(context);
                    var anchor = LastBodyLine(context);
                    var newLines = new[] { indent + entity.Name + " {", indent + IndentUnit(indent) + attribute, indent + "}" };
                    var edit = new SourceEdit(anchor, 1, new[] { context.Lines[anchor - 1] }.Concat(newLines).ToArray(), new[] { context.Lines[anchor - 1] });
                    return Succeed(context, edit, anchor + 2, summary) with { NodeId = entity.Name };
                }

                var startText = context.Lines[block.StartLine - 1];
                var blockIndent = MermaidSourceEditService.LeadingWhitespace(startText);
                if (block.StartLine == block.EndLine)
                {
                    // One-line "Name { }": open it up
                    var head = startText.Substring(0, startText.IndexOf('{')).TrimEnd();
                    var lines = new[] { head + " {", blockIndent + IndentUnit(blockIndent) + attribute, blockIndent + "}" };
                    return Succeed(context, new SourceEdit(block.StartLine, 1, lines, new[] { startText }), block.StartLine + 1, summary) with { NodeId = entity.Name };
                }

                var existing = model.Lines.FirstOrDefault(l => l.Line > block.StartLine && l.Line < block.EndLine && l.Kind == ErDiagramLineKind.Attribute);
                var attributeIndent = existing != null ? MermaidSourceEditService.LeadingWhitespace(existing.Text) : blockIndent + IndentUnit(blockIndent);
                return InsertBefore(context, block.EndLine, new[] { attributeIndent + attribute }, summary) with { NodeId = entity.Name };
            });

        /// <summary>
        /// Appends <c>Left {lc}{--|..}{rc} Right : label</c> at the end of the body. Both entities must
        /// exist (declared or implicit); self-relationships are allowed.
        /// </summary>
        public static CanvasEditResult ConnectEntities(string? source, int diagramIndex, string leftEntity, string rightEntity, ErCardinality leftCardinality, ErCardinality rightCardinality, bool identifying, string? label, bool? isMarkdown = null) =>
            Guard(source, () =>
            {
                if (!TryPrepareEr(source, diagramIndex, isMarkdown, out var context, out var model, out var failure)) return failure!;
                if (!Enum.IsDefined(leftCardinality) || !Enum.IsDefined(rightCardinality)) return CanvasEditResult.Fail(source, "Pick a cardinality");
                foreach (var endpoint in new[] { leftEntity, rightEntity })
                {
                    if (model.Find(endpoint) == null) return CanvasEditResult.Fail(source, $"Entity '{endpoint}' not found");
                }

                var text = FlattenLineBreaks(label ?? string.Empty).Trim();
                if (text.Length > MaxShortLabelLength) return CanvasEditResult.Fail(source, $"Labels are limited to {MaxShortLabelLength} characters");
                var written = SingleWord.IsMatch(text) ? text : "\"" + text.Replace('"', '\'') + "\"";

                var newLine = BodyIndent(context) + leftEntity + " " + LeftSymbol(leftCardinality) + (identifying ? "--" : "..")
                              + RightSymbol(rightCardinality) + " " + rightEntity + " : " + written;
                return InsertAfter(context, LastBodyLine(context), new[] { newLine }, $"Connected {leftEntity} → {rightEntity}") with { NodeId = leftEntity };
            });

        /// <summary>
        /// Deletes the entity's blocks and bare lines, every relationship on either side, its <c>style</c>
        /// lines and its <c>class</c> assignments, in one range edit.
        /// </summary>
        public static CanvasEditResult DeleteEntity(string? source, int diagramIndex, string entityName, bool? isMarkdown = null) =>
            Guard(source, () =>
            {
                if (!TryPrepareEr(source, diagramIndex, isMarkdown, out var context, out var model, out var failure)) return failure!;
                var entity = model.Find(entityName);
                if (entity == null) return CanvasEditResult.Fail(source, $"Entity '{entityName}' not found");

                var edits = new Dictionary<int, List<string>>();
                foreach (var block in entity.Blocks)
                {
                    for (var line = block.StartLine; line <= block.EndLine; line++) edits[line] = new List<string>();
                }
                foreach (var line in entity.BareLines) edits[line] = new List<string>();
                var relationships = model.Relationships.Where(r => r.Left == entity.Name || r.Right == entity.Name).ToList();
                foreach (var relationship in relationships) edits[relationship.Line] = new List<string>();

                foreach (var line in model.Lines.Where(l => l.Kind == ErDiagramLineKind.Directive))
                {
                    var style = StyleLine.Match(line.Text);
                    if (style.Success)
                    {
                        if (style.Groups["name"].Value == entity.Name) edits[line.Line] = new List<string>();
                        continue;
                    }
                    var classLine = ErClassLine.Match(line.Text);
                    if (classLine.Success) RemoveFromList(classLine, ',', entity.Name, line.Line, edits);
                }

                var count = relationships.Count;
                var summary = $"Deleted {entity.Name}" + (count == 0 ? string.Empty : $" and {count} relationship{(count == 1 ? string.Empty : "s")}");
                return BuildSpanResult(context, edits, summary, Array.Empty<string>()) with { NodeId = entity.Name, RemovedEdgeCount = count };
            });

        /// <summary>
        /// Deletes the <paramref name="occurrenceIndex"/>-th (0-based) relationship written exactly as
        /// <paramref name="leftEntity"/> … <paramref name="rightEntity"/>.
        /// </summary>
        public static CanvasEditResult DeleteErRelationship(string? source, int diagramIndex, string leftEntity, string rightEntity, int occurrenceIndex, bool? isMarkdown = null) =>
            Guard(source, () =>
            {
                if (!TryPrepareEr(source, diagramIndex, isMarkdown, out var context, out var model, out var failure)) return failure!;
                var relationship = model.Relationships.FirstOrDefault(r => r.Left == leftEntity && r.Right == rightEntity && r.Occurrence == occurrenceIndex);
                if (relationship == null) return CanvasEditResult.Fail(source, RelationshipGoneMessage);
                return BuildSpanResult(context, new Dictionary<int, List<string>> { [relationship.Line] = new() },
                    $"Deleted relationship {leftEntity} → {rightEntity}", Array.Empty<string>()) with { NodeId = leftEntity, RemovedEdgeCount = 1 };
            });

        private static bool TryPrepareEr(string? source, int diagramIndex, bool? isMarkdown, out Context context, out ErDiagramModel model, out CanvasEditResult? failure)
        {
            model = null!;
            if (!TryPrepare(source, diagramIndex, isMarkdown, "er", out context, out failure)) return false;
            var parsed = ErStatementParser.Parse(context.Lines, context.Block);
            if (parsed == null)
            {
                failure = CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                return false;
            }
            if (parsed.HasOpenBlock)
            {
                failure = CanvasEditResult.Fail(source, "Close the open entity block first");
                return false;
            }
            model = parsed;
            return true;
        }

        private static string? ValidateEntityName(string? name)
        {
            if (string.IsNullOrEmpty(name) || !ValidEntityName.IsMatch(name)) return "Use letters, digits, _ and - (start with a letter)";
            if (name.Length > MaxIdLength) return $"Entity names are limited to {MaxIdLength} characters";
            if (ErReserved.Contains(name, StringComparer.OrdinalIgnoreCase)) return $"'{name}' is a reserved word in Mermaid";
            return null;
        }

        /// <summary><c>null</c>/empty or a comma list of PK/FK/UK (any case) → deduplicated, ordered "PK, FK, UK".</summary>
        private static bool TryNormalizeKeys(string? keyType, out string keys)
        {
            keys = string.Empty;
            if (string.IsNullOrWhiteSpace(keyType)) return true;
            var parts = keyType.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.ToUpperInvariant()).ToList();
            if (parts.Count == 0 || parts.Any(p => p is not ("PK" or "FK" or "UK"))) return false;
            keys = string.Join(", ", new[] { "PK", "FK", "UK" }.Where(parts.Contains));
            return true;
        }

        #endregion

        #region Class

        /// <summary>
        /// Appends <c>class Name</c> (or, with a stereotype, a block <c>class Name {</c> + <c>&lt;&lt;stereotype&gt;&gt;</c> + <c>}</c>)
        /// at the end of the top-level body.
        /// </summary>
        public static CanvasEditResult AddClass(string? source, int diagramIndex, string className, string? stereotype = null, bool? isMarkdown = null) =>
            Guard(source, () =>
            {
                if (!TryPrepareClass(source, diagramIndex, isMarkdown, out var context, out var model, out var failure)) return failure!;

                var name = className?.Trim() ?? string.Empty;
                if (name.Length == 0 || !ValidClassName.IsMatch(name)) return CanvasEditResult.Fail(source, "Use letters, digits and _ (start with a letter); generics as Name~T~");
                if (name.Length > MaxIdLength) return CanvasEditResult.Fail(source, $"Class names are limited to {MaxIdLength} characters");
                var bare = ClassStatementParser.BareName(name);
                if (ClassReserved.Contains(bare, StringComparer.OrdinalIgnoreCase)) return CanvasEditResult.Fail(source, $"'{bare}' is a reserved word in Mermaid");
                if (model.Find(bare) != null) return CanvasEditResult.Fail(source, $"Class '{bare}' already exists");

                var st = stereotype?.Trim() ?? string.Empty;
                if (st.StartsWith("<<", StringComparison.Ordinal) && st.EndsWith(">>", StringComparison.Ordinal) && st.Length >= 4) st = st.Substring(2, st.Length - 4).Trim();
                if (st.Length > 0)
                {
                    var known = KnownStereotypes.FirstOrDefault(k => string.Equals(k, st, StringComparison.OrdinalIgnoreCase));
                    if (known != null) st = known;
                    else if (!CustomStereotype.IsMatch(st)) return CanvasEditResult.Fail(source, "Stereotypes use letters, digits, spaces, _ and - (up to 31 characters)");
                }

                var indent = BodyIndent(context);
                var newLines = st.Length > 0
                    ? new[] { indent + "class " + name + " {", indent + IndentUnit(indent) + "<<" + st + ">>", indent + "}" }
                    : new[] { indent + "class " + name };
                return InsertAfter(context, LastBodyLine(context), newLines, $"Added class {bare}") with { NodeId = bare };
            });

        /// <summary>
        /// Adds a member <c>{visibility}{signature}</c> to the class: before the <c>}</c> of its body, or as a
        /// one-liner <c>Name : {visibility}{signature}</c> after the class's last declaration or member line.
        /// Methods without <c>(</c> get <c>()</c>; fields can't contain parentheses.
        /// </summary>
        public static CanvasEditResult AddClassMember(string? source, int diagramIndex, string className, string visibility, string memberSignature, bool isMethod, bool? isMarkdown = null) =>
            Guard(source, () =>
            {
                if (!TryPrepareClass(source, diagramIndex, isMarkdown, out var context, out var model, out var failure)) return failure!;
                var info = model.Find(className);
                if (info == null) return CanvasEditResult.Fail(source, $"Class '{className}' not found");

                var vis = visibility ?? string.Empty;
                if (!Visibilities.Contains(vis, StringComparer.Ordinal)) return CanvasEditResult.Fail(source, "Pick a visibility (+ - # ~)");

                var signature = memberSignature?.Trim() ?? string.Empty;
                if (signature.Length == 0) return CanvasEditResult.Fail(source, "Enter a member signature");
                if (signature.Length > MaxSignatureLength) return CanvasEditResult.Fail(source, $"Members are limited to {MaxSignatureLength} characters");
                if (signature.IndexOfAny(new[] { '{', '}', '\n', '\r' }) >= 0) return CanvasEditResult.Fail(source, "Members can't contain { } or line breaks");
                if (isMethod && !signature.Contains('(')) signature += "()";
                if (!isMethod && signature.Contains('(')) return CanvasEditResult.Fail(source, "Fields can't contain parentheses");

                var member = vis + signature;
                var summary = $"Added {(isMethod ? "method" : "field")} {member} to {info.Name}";
                var body = info.Declarations.LastOrDefault(d => d.HasBody && d.EndLine > d.StartLine);
                if (body != null)
                {
                    var existing = model.Lines.FirstOrDefault(l => l.Line > body.StartLine && l.Line < body.EndLine && l.Kind == ClassLineKind.ClassBodyLine);
                    var declIndent = MermaidSourceEditService.LeadingWhitespace(context.Lines[body.StartLine - 1]);
                    var memberIndent = existing != null ? MermaidSourceEditService.LeadingWhitespace(existing.Text) : declIndent + IndentUnit(declIndent);
                    return InsertBefore(context, body.EndLine, new[] { memberIndent + member }, summary) with { NodeId = info.Name };
                }

                var candidates = info.Declarations.Where(d => d.Namespace == null).Select(d => d.StartLine)
                    .Concat(info.Members.Where(m => !m.InBody && model.Lines.Any(l => l.Line == m.Line && l.Namespace == null)).Select(m => m.Line))
                    .ToList();
                int anchor;
                string indent;
                if (candidates.Count > 0)
                {
                    anchor = candidates.Max();
                    indent = MermaidSourceEditService.LeadingWhitespace(context.Lines[anchor - 1]);
                }
                else
                {
                    anchor = LastBodyLine(context);
                    indent = BodyIndent(context);
                }
                return InsertAfter(context, anchor, new[] { indent + info.Name + " : " + member }, summary) with { NodeId = info.Name };
            });

        /// <summary>
        /// Appends a relationship at the end of the body, written per the relation table
        /// (<c>To &lt;|-- From</c>, <c>From *-- To</c>, <c>From o-- To</c>, <c>From --> To</c>, <c>From ..> To</c>, <c>To &lt;|.. From</c>),
        /// with an optional <c> : label</c>.
        /// </summary>
        public static CanvasEditResult ConnectClasses(string? source, int diagramIndex, string fromClass, string toClass, ClassRelationType relationType, string? label = null, bool? isMarkdown = null) =>
            Guard(source, () =>
            {
                if (!TryPrepareClass(source, diagramIndex, isMarkdown, out var context, out var model, out var failure)) return failure!;
                if (!Enum.IsDefined(relationType)) return CanvasEditResult.Fail(source, "Pick a relationship type");
                var from = model.Find(fromClass);
                if (from == null) return CanvasEditResult.Fail(source, $"Class '{fromClass}' not found");
                var to = model.Find(toClass);
                if (to == null) return CanvasEditResult.Fail(source, $"Class '{toClass}' not found");

                var text = FlattenLineBreaks(label ?? string.Empty).Trim();
                if (text.Length > MaxShortLabelLength) return CanvasEditResult.Fail(source, $"Labels are limited to {MaxShortLabelLength} characters");
                text = text.Replace(":", "#58;", StringComparison.Ordinal);

                var relation = relationType switch
                {
                    ClassRelationType.Inheritance => to.Name + " <|-- " + from.Name,
                    ClassRelationType.Composition => from.Name + " *-- " + to.Name,
                    ClassRelationType.Aggregation => from.Name + " o-- " + to.Name,
                    ClassRelationType.Association => from.Name + " --> " + to.Name,
                    ClassRelationType.Dependency => from.Name + " ..> " + to.Name,
                    _ => to.Name + " <|.. " + from.Name
                };
                var newLine = BodyIndent(context) + relation + (text.Length > 0 ? " : " + text : string.Empty);
                return InsertAfter(context, LastBodyLine(context), new[] { newLine },
                    $"Connected {from.Name} → {to.Name} ({relationType.ToString().ToLowerInvariant()})") with { NodeId = from.Name };
            });

        /// <summary>
        /// Deletes the class: declaration lines and bodies, one-liner members, <c>&lt;&lt;…&gt;&gt; Name</c> lines,
        /// every relationship touching it, <c>note for</c>, <c>click</c>, <c>link</c>, <c>callback</c>,
        /// <c>style</c> lines and its <c>cssClass</c> assignments, in one range edit.
        /// </summary>
        public static CanvasEditResult DeleteClass(string? source, int diagramIndex, string className, bool? isMarkdown = null) =>
            Guard(source, () =>
            {
                if (!TryPrepareClass(source, diagramIndex, isMarkdown, out var context, out var model, out var failure)) return failure!;
                var info = model.Find(className);
                if (info == null) return CanvasEditResult.Fail(source, $"Class '{className}' not found");
                var name = info.Name;

                var edits = new Dictionary<int, List<string>>();
                foreach (var declaration in info.Declarations)
                {
                    for (var line = declaration.StartLine; line <= declaration.EndLine; line++) edits[line] = new List<string>();
                }
                foreach (var member in info.Members.Where(m => !m.InBody)) edits[member.Line] = new List<string>();
                foreach (var line in info.StereotypeLines) edits[line] = new List<string>();
                var relationships = model.Relationships.Where(r => r.Left == name || r.Right == name).ToList();
                foreach (var relationship in relationships) edits[relationship.Line] = new List<string>();

                foreach (var line in model.Lines)
                {
                    if (line.Kind is (ClassLineKind.Note or ClassLineKind.Directive) && line.Target == name)
                    {
                        edits[line.Line] = new List<string>();
                        continue;
                    }
                    if (line.Kind != ClassLineKind.Directive) continue;
                    var css = CssClassLine.Match(line.Text);
                    if (css.Success) RemoveFromList(css, ',', name, line.Line, edits);
                }

                var removed = edits.Where(e => e.Value.Count == 0).Select(e => e.Key).ToHashSet();
                var warnings = new List<string>();
                foreach (var ns in model.Namespaces.Where(n => n.EndLine > 0))
                {
                    var statements = model.Lines
                        .Where(l => l.Line > ns.StartLine && l.Line < ns.EndLine && l.Kind is not (ClassLineKind.Blank or ClassLineKind.Comment))
                        .ToList();
                    if (statements.Count > 0 && statements.All(l => removed.Contains(l.Line))) warnings.Add($"An empty namespace '{ns.Name}' remains");
                }

                var count = relationships.Count;
                var summary = $"Deleted {name}" + (count == 0 ? string.Empty : $" and {count} relationship{(count == 1 ? string.Empty : "s")}");
                return BuildSpanResult(context, edits, summary, warnings) with { NodeId = name, RemovedEdgeCount = count };
            });

        /// <summary>
        /// Deletes the <paramref name="occurrenceIndex"/>-th (0-based) relationship whose left/right tokens
        /// as written in the source are <paramref name="fromClass"/>/<paramref name="toClass"/> (generics ignored).
        /// </summary>
        public static CanvasEditResult DeleteClassRelationship(string? source, int diagramIndex, string fromClass, string toClass, int occurrenceIndex, bool? isMarkdown = null) =>
            Guard(source, () =>
            {
                if (!TryPrepareClass(source, diagramIndex, isMarkdown, out var context, out var model, out var failure)) return failure!;
                var left = ClassStatementParser.BareName(fromClass ?? string.Empty);
                var right = ClassStatementParser.BareName(toClass ?? string.Empty);
                var relationship = model.Relationships.FirstOrDefault(r => r.Left == left && r.Right == right && r.Occurrence == occurrenceIndex);
                if (relationship == null) return CanvasEditResult.Fail(source, RelationshipGoneMessage);
                return BuildSpanResult(context, new Dictionary<int, List<string>> { [relationship.Line] = new() },
                    $"Deleted relationship {left} {relationship.Arrow} {right}", Array.Empty<string>()) with { NodeId = left, RemovedEdgeCount = 1 };
            });

        private static bool TryPrepareClass(string? source, int diagramIndex, bool? isMarkdown, out Context context, out ClassModel model, out CanvasEditResult? failure)
        {
            model = null!;
            if (!TryPrepare(source, diagramIndex, isMarkdown, "class", out context, out failure)) return false;
            var parsed = ClassStatementParser.Parse(context.Lines, context.Block);
            if (parsed == null)
            {
                failure = CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                return false;
            }
            if (parsed.HasOpenBlock)
            {
                failure = CanvasEditResult.Fail(source, "Close the open block first");
                return false;
            }
            model = parsed;
            return true;
        }

        #endregion

        #region Canvas map

        /// <summary>
        /// The render payload's <c>canvasMap</c>: one item per sequence, ER or class diagram of the document
        /// (§3.3.4), with 1-based document lines. Default System.Text.Json encoder, safe to splice into a
        /// script. <c>"[]"</c> when there is nothing to map or the text can't be parsed.
        /// </summary>
        public static string SerializeCanvasMap(string? text, bool isMarkdown)
        {
            try
            {
                var lines = MarkdownFenceScanner.SplitLines(text);
                var items = new List<object>();
                foreach (var block in MermaidElementLocator.EnumerateBlocks(text, isMarkdown))
                {
                    switch (block.Type)
                    {
                        case "sequence":
                        {
                            var model = SequenceStatementParser.Parse(lines, block);
                            if (model == null) break;
                            var participants = model.ParticipantIds.Select(id =>
                            {
                                var declaration = model.Declarations.FirstOrDefault(d => d.Id == id);
                                var line = declaration?.Line ?? model.Messages.First(m => m.From == id || m.To == id).Line;
                                var kind = declaration?.Kind == SequenceParticipantKind.Actor ? "actor" : "participant";
                                return new ParticipantMapItem(id, declaration?.Alias, kind, line);
                            }).ToList();
                            var messages = model.Messages.Select(m => new MessageMapItem(m.Index, m.From, m.To, m.Arrow, m.Label, m.Line)).ToList();
                            items.Add(new SequenceMapItem(block.Index, "sequence", participants, messages));
                            break;
                        }
                        case "er":
                        {
                            var model = ErStatementParser.Parse(lines, block);
                            if (model == null) break;
                            var entities = model.Entities.Select(e => new EntityMapItem(
                                e.Name,
                                e.Blocks.Select(b => b.StartLine).Concat(e.BareLines).DefaultIfEmpty(e.FirstLine).Min(),
                                e.Attributes.Select(a => a.Type + " " + a.Name).ToList())).ToList();
                            var relationships = model.Relationships.Select(r => new ErRelationshipMapItem(r.Left, r.Right, r.Occurrence, r.Line)).ToList();
                            items.Add(new ErMapItem(block.Index, "er", entities, relationships));
                            break;
                        }
                        case "class":
                        {
                            var model = ClassStatementParser.Parse(lines, block);
                            if (model == null) break;
                            var classes = model.Classes.Select(c => new ClassMapItem(
                                c.Name, c.Declarations.Select(d => d.StartLine).DefaultIfEmpty(c.FirstLine).Min())).ToList();
                            var relations = model.Relationships.Select(r => new ClassRelationMapItem(r.Left, r.Right, r.Arrow, r.Occurrence, r.Line)).ToList();
                            items.Add(new ClassDiagramMapItem(block.Index, "class", classes, relations));
                            break;
                        }
                    }
                }
                return JsonSerializer.Serialize(items);
            }
            catch (Exception)
            {
                return "[]";
            }
        }

        private sealed record SequenceMapItem(
            [property: JsonPropertyName("d")] int D,
            [property: JsonPropertyName("family")] string Family,
            [property: JsonPropertyName("participants")] IReadOnlyList<ParticipantMapItem> Participants,
            [property: JsonPropertyName("messages")] IReadOnlyList<MessageMapItem> Messages);

        private sealed record ParticipantMapItem(
            [property: JsonPropertyName("id")] string Id,
            [property: JsonPropertyName("alias")] string? Alias,
            [property: JsonPropertyName("kind")] string Kind,
            [property: JsonPropertyName("line")] int Line);

        private sealed record MessageMapItem(
            [property: JsonPropertyName("i")] int I,
            [property: JsonPropertyName("from")] string From,
            [property: JsonPropertyName("to")] string To,
            [property: JsonPropertyName("arrow")] string Arrow,
            [property: JsonPropertyName("label")] string Label,
            [property: JsonPropertyName("line")] int Line);

        private sealed record ErMapItem(
            [property: JsonPropertyName("d")] int D,
            [property: JsonPropertyName("family")] string Family,
            [property: JsonPropertyName("entities")] IReadOnlyList<EntityMapItem> Entities,
            [property: JsonPropertyName("relationships")] IReadOnlyList<ErRelationshipMapItem> Relationships);

        private sealed record EntityMapItem(
            [property: JsonPropertyName("name")] string Name,
            [property: JsonPropertyName("line")] int Line,
            [property: JsonPropertyName("attributes")] IReadOnlyList<string> Attributes);

        private sealed record ErRelationshipMapItem(
            [property: JsonPropertyName("left")] string Left,
            [property: JsonPropertyName("right")] string Right,
            [property: JsonPropertyName("occ")] int Occ,
            [property: JsonPropertyName("line")] int Line);

        private sealed record ClassDiagramMapItem(
            [property: JsonPropertyName("d")] int D,
            [property: JsonPropertyName("family")] string Family,
            [property: JsonPropertyName("classes")] IReadOnlyList<ClassMapItem> Classes,
            [property: JsonPropertyName("relations")] IReadOnlyList<ClassRelationMapItem> Relations);

        private sealed record ClassMapItem(
            [property: JsonPropertyName("name")] string Name,
            [property: JsonPropertyName("line")] int Line);

        private sealed record ClassRelationMapItem(
            [property: JsonPropertyName("left")] string Left,
            [property: JsonPropertyName("right")] string Right,
            [property: JsonPropertyName("arrow")] string Arrow,
            [property: JsonPropertyName("occ")] int Occ,
            [property: JsonPropertyName("line")] int Line);

        #endregion

        #region Building edits

        private sealed record Context(string Source, string[] Lines, DiagramBlock Block);

        private static CanvasEditResult Guard(string? source, Func<CanvasEditResult> operation)
        {
            try
            {
                return operation();
            }
            catch (Exception)
            {
                return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
            }
        }

        /// <summary>
        /// Finds diagram <paramref name="diagramIndex"/> (0-based) and checks its family. A wrong family fails
        /// with "Diagram {n} is a {type} diagram" where n is the 1-based diagram number.
        /// </summary>
        private static bool TryPrepare(string? source, int diagramIndex, bool? isMarkdown, string family, out Context context, out CanvasEditResult? failure)
        {
            context = null!;
            failure = null;
            var text = source ?? string.Empty;
            var lines = MarkdownFenceScanner.SplitLines(text);
            var markdown = isMarkdown ?? MarkdownFenceScanner.Scan(lines).Any(f => f.IsMermaid);

            var blocks = MermaidElementLocator.EnumerateBlocks(text, markdown);
            if (diagramIndex < 0 || diagramIndex >= blocks.Count)
            {
                failure = CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                return false;
            }

            var block = blocks[diagramIndex];
            if (block.Type != family)
            {
                failure = CanvasEditResult.Fail(source, block.Type == "diagram" ? UnsupportedDiagramMessage : $"Diagram {diagramIndex + 1} is {(StartsWithVowel(block.Type) ? "an" : "a")} {block.Type} diagram");
                return false;
            }
            if (block.HeaderLine <= 0 || block.HeaderLine > lines.Length)
            {
                failure = CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                return false;
            }
            context = new Context(text, lines, block);
            return true;
        }

        private static string? ValidateIdentifier(string? id, string[] reserved, string noun)
        {
            if (string.IsNullOrEmpty(id) || !ValidId.IsMatch(id)) return "Use letters, digits and _ (start with a letter)";
            if (id.Length > MaxIdLength) return $"{noun} IDs are limited to {MaxIdLength} characters";
            if (reserved.Contains(id, StringComparer.OrdinalIgnoreCase)) return $"'{id}' is a reserved word in Mermaid";
            return null;
        }

        private static string BodyIndent(Context context) => MermaidSourceEditService.BodyIndent(context.Lines, context.Block);

        /// <summary>One more indentation level: a tab for tab-only indentation, else 4 spaces.</summary>
        private static string IndentUnit(string indent) => indent.Length > 0 && indent.All(c => c == '\t') ? "\t" : "    ";

        /// <summary>The last non-blank line of the diagram body; the header when the body is empty. Never past the closing fence.</summary>
        private static int LastBodyLine(Context context)
        {
            var end = System.Math.Min(context.Block.ContentEndLine, context.Lines.Length);
            for (var line = end; line > context.Block.HeaderLine; line--)
            {
                if (!string.IsNullOrWhiteSpace(context.Lines[line - 1])) return line;
            }
            return context.Block.HeaderLine;
        }

        private static CanvasEditResult Succeed(Context context, SourceEdit edit, int modifiedLine, string summary, IReadOnlyList<string>? warnings = null)
        {
            if (!MermaidSourceEditService.TryApply(context.Source, edit, out var updated)) return CanvasEditResult.Fail(context.Source, MermaidCanvasEditService.StaleDiagramMessage);
            return new CanvasEditResult(true, updated, modifiedLine, summary, null) { Edit = edit, Warnings = warnings ?? Array.Empty<string>() };
        }

        private static CanvasEditResult InsertAfter(Context context, int anchor, IReadOnlyList<string> newLines, string summary)
        {
            var anchorText = context.Lines[anchor - 1];
            var edit = new SourceEdit(anchor, 1, new[] { anchorText }.Concat(newLines).ToArray(), new[] { anchorText });
            return Succeed(context, edit, anchor + 1, summary);
        }

        private static CanvasEditResult InsertBefore(Context context, int line, IReadOnlyList<string> newLines, string summary)
        {
            var lineText = context.Lines[line - 1];
            var edit = new SourceEdit(line, 1, newLines.Concat(new[] { lineText }).ToArray(), new[] { lineText });
            return Succeed(context, edit, line, summary);
        }

        /// <summary>One edit from the first to the last touched line; untouched lines in between are copied.</summary>
        private static CanvasEditResult BuildSpanResult(Context context, Dictionary<int, List<string>> lineEdits, string summary, IReadOnlyList<string> warnings)
        {
            if (lineEdits.Count == 0) return CanvasEditResult.Fail(context.Source, MermaidCanvasEditService.StaleDiagramMessage);
            var first = lineEdits.Keys.Min();
            var last = lineEdits.Keys.Max();
            var oldLines = new List<string>();
            var newLines = new List<string>();
            for (var line = first; line <= last; line++)
            {
                oldLines.Add(context.Lines[line - 1]);
                if (lineEdits.TryGetValue(line, out var replacement)) newLines.AddRange(replacement);
                else newLines.Add(context.Lines[line - 1]);
            }
            return Succeed(context, new SourceEdit(first, oldLines.Count, newLines, oldLines), first, summary, warnings);
        }

        /// <summary>Removes <paramref name="name"/> from the comma list of a <c>class</c> / <c>cssClass</c> line (the line goes when it empties).</summary>
        private static void RemoveFromList(Match match, char separator, string name, int line, Dictionary<int, List<string>> edits)
        {
            var items = match.Groups["list"].Value.Split(separator);
            if (!items.Any(i => i.Trim() == name)) return;
            var kept = items.Where(i => i.Trim() != name).ToList();
            edits[line] = kept.Count == 0
                ? new List<string>()
                : new List<string> { match.Groups["lead"].Value + string.Join(separator, kept) + match.Groups["rest"].Value };
        }

        #endregion

        private static bool StartsWithVowel(string word) =>
            word.Length > 0 && "aeiou".IndexOf(char.ToLowerInvariant(word[0])) >= 0;
    }
}
