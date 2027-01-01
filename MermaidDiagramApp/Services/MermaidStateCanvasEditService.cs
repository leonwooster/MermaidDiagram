using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// State-diagram canvas edits (spec §6.6): add a state (<c>state "Label" as sN</c>, optionally inside a
    /// composite), connect two states, delete a state (with its transitions, notes, <c>style</c> lines and
    /// <c>class</c> list entries), delete one transition, rename (via <see cref="MermaidLabelEditService"/>) and
    /// move into / out of a composite (via <see cref="MermaidSubgraphEditService"/>), plus the render payload's
    /// state <c>canvasMap</c>. Every edit is ONE <see cref="SourceEdit"/> composed by <see cref="MermaidSourcePatcher"/>;
    /// bad input gives a failed result, never an exception.
    /// </summary>
    public static class MermaidStateCanvasEditService
    {
        public const string NotStateMessage = "State canvas editing supports state diagrams";

        /// <summary>The page's id for a start / end pseudo-state end of a transition.</summary>
        public const string PseudoStateToken = "[*]";

        private const RegexOptions Options = RegexOptions.CultureInvariant;
        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);

        private static readonly Regex ValidStateId = new(@"^[A-Za-z_][\w.]*(?:-[\w.]+)*$", Options, Timeout);

        private static readonly Regex ClassListLine = new(@"^(?<lead>\s*class\s+)(?<list>[^\s]+)(?<rest>\s+.*)$", Options, Timeout);

        private static readonly Regex StyleLine = new(@"^\s*style\s+(?<id>[^\s]+)", Options, Timeout);

        private static readonly Regex InlineEmptyBlock = new(@"\{\s*\}\s*$", Options, Timeout);

        /// <summary>The first free id of <c>s1</c>, <c>s2</c>, … (compared case-insensitively).</summary>
        public static string GenerateStateId(IEnumerable<string> existingIds)
        {
            var taken = new HashSet<string>(existingIds ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            for (var n = 1; ; n++)
            {
                var candidate = "s" + n;
                if (!taken.Contains(candidate)) return candidate;
            }
        }

        /// <summary>
        /// Adds <c>state "Label" as sN</c> at the end of the top level (before a trailing run of styling lines) or,
        /// with <paramref name="parentId"/>, as the last line of that composite (an inline <c>state P {}</c> is opened).
        /// <see cref="CanvasEditResult.NodeId"/> is the new id.
        /// </summary>
        public static CanvasEditResult AddState(string? source, int diagramIndex, string label, string? parentId = null, bool? isMarkdown = null) =>
            CanvasDocument.Guard(source, () =>
            {
                if (!TryPrepare(source, diagramIndex, isMarkdown, out var doc, out var model, out var failure)) return failure!;
                var text = label?.Trim();
                var error = MermaidSourceEditService.ValidateLabel(text);
                if (error != null) return CanvasEditResult.Fail(source, error);

                var newId = GenerateStateId(model.States.Select(s => s.Id));
                var declaration = "state \"" + MermaidLabelEditService.EncodeQuotes(text!) + "\" as " + newId;
                var summary = $"Added state {newId} \"{text}\"";
                if (string.IsNullOrEmpty(parentId))
                {
                    var anchor = doc.InsertionAnchor;
                    return doc.Finish(new[] { SourcePatch.After(anchor, doc.BodyIndent + declaration) }, summary, anchor + 1) with { NodeId = newId };
                }

                var parent = model.Find(parentId);
                if (parent == null || parent.Kind != StateNodeKind.Composite || parent.BlockStartLine <= 0)
                {
                    return CanvasEditResult.Fail(source, $"Composite state '{parentId}' not found");
                }
                if (parent.BlockEndLine > parent.BlockStartLine)
                {
                    var indent = MermaidSourcePatcher.IndentFor(doc.Lines, parent.BlockStartLine, true);
                    return doc.Finish(new[] { SourcePatch.Before(parent.BlockEndLine, indent + declaration) }, summary, parent.BlockEndLine) with { NodeId = newId };
                }
                if (parent.BlockEndLine == parent.BlockStartLine)
                {
                    // "state P {}" → "state P {" + new line + "}"
                    var line = parent.BlockStartLine;
                    var lineText = doc.Lines[line - 1];
                    var empty = MermaidLabelEditService.SafeMatch(InlineEmptyBlock, lineText);
                    if (!empty.Success) return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                    var indent = MermaidSourceEditService.LeadingWhitespace(lineText);
                    return doc.Finish(new[]
                    {
                        SourcePatch.Span(line, empty.Index, empty.Length, "{"),
                        SourcePatch.After(line, indent + MermaidSourcePatcher.Unit(indent) + declaration),
                        SourcePatch.After(line, indent + "}")
                    }, summary, line + 1) with { NodeId = newId };
                }
                return CanvasEditResult.Fail(source, $"Close composite state {parentId} with '}}' first");
            });

        /// <summary>
        /// Adds <c>{from} --> {to}[ : label]</c> in the innermost composite holding both states (the top level when
        /// none). Either end may be <c>[*]</c> (start as the source, end as the target), not both.
        /// </summary>
        public static CanvasEditResult ConnectStates(string? source, int diagramIndex, string fromId, string toId, string? label = null, bool? isMarkdown = null) =>
            CanvasDocument.Guard(source, () =>
            {
                if (!TryPrepare(source, diagramIndex, isMarkdown, out var doc, out var model, out var failure)) return failure!;
                var fromPseudo = fromId == PseudoStateToken;
                var toPseudo = toId == PseudoStateToken;
                if (fromPseudo && toPseudo) return CanvasEditResult.Fail(source, "Connect at least one real state");

                StateNode? from = null, to = null;
                if (!fromPseudo)
                {
                    from = model.Find(fromId);
                    if (from == null || from.IsPseudo) return CanvasEditResult.Fail(source, $"State '{fromId}' not found");
                }
                if (!toPseudo)
                {
                    to = model.Find(toId);
                    if (to == null || to.IsPseudo) return CanvasEditResult.Fail(source, $"State '{toId}' not found");
                }

                var labelPart = string.Empty;
                var text = label?.Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    var error = MermaidSourceEditService.ValidateLabel(text);
                    if (error != null) return CanvasEditResult.Fail(source, error);
                    labelPart = " : " + text;
                }

                // Innermost common scope
                var scopes = from == null ? ScopeChain(model, to!) : ScopeChain(model, from);
                var other = from == null ? null : to == null ? null : ScopeChain(model, to);
                var scope = other == null ? scopes.FirstOrDefault() : scopes.FirstOrDefault(s => other.Contains(s));
                var newLine = fromId + " --> " + toId + labelPart;
                var summary = $"Connected {fromId} → {toId}" + (string.IsNullOrEmpty(text) ? string.Empty : $" \"{text}\"");

                var composite = model.Find(scope);
                if (composite != null && composite.BlockEndLine > composite.BlockStartLine && composite.BlockStartLine > 0)
                {
                    var indent = MermaidSourcePatcher.IndentFor(doc.Lines, composite.BlockStartLine, true);
                    return doc.Finish(new[] { SourcePatch.Before(composite.BlockEndLine, indent + newLine) }, summary, composite.BlockEndLine) with { NodeId = fromId };
                }
                if (composite != null) return CanvasEditResult.Fail(source, $"Close composite state {composite.Id} with '}}' first");
                var anchor = doc.InsertionAnchor;
                return doc.Finish(new[] { SourcePatch.After(anchor, doc.BodyIndent + newLine) }, summary, anchor + 1) with { NodeId = fromId };
            });

        /// <summary>
        /// Deletes state <paramref name="stateId"/> (a composite with its whole block and nested states): its
        /// declaration lines, every transition from or to it, its notes and <c>style</c> lines, and its entry in
        /// <c>class</c> lists. <see cref="CanvasEditResult.RemovedEdgeCount"/> is the number of removed transitions.
        /// </summary>
        public static CanvasEditResult DeleteState(string? source, int diagramIndex, string stateId, bool? isMarkdown = null) =>
            CanvasDocument.Guard(source, () =>
            {
                if (!TryPrepare(source, diagramIndex, isMarkdown, out var doc, out var model, out var failure)) return failure!;
                var node = model.Find(stateId);
                if (node == null) return CanvasEditResult.Fail(source, $"State '{stateId}' not found");
                if (node.IsPseudo) return CanvasEditResult.Fail(source, "Delete the transition instead");

                var removedIds = new HashSet<string>(StringComparer.Ordinal) { node.Id };
                bool changed;
                do
                {
                    changed = false;
                    foreach (var state in model.States)
                    {
                        if (state.ParentId != null && removedIds.Contains(state.ParentId) && removedIds.Add(state.Id)) changed = true;
                    }
                } while (changed);

                var deleted = new SortedSet<int>();
                var spans = new List<SourcePatch>();
                foreach (var composite in model.States.Where(s => removedIds.Contains(s.Id) && s.BlockStartLine > 0))
                {
                    var end = composite.BlockEndLine >= composite.BlockStartLine ? composite.BlockEndLine : composite.BlockStartLine;
                    for (var line = composite.BlockStartLine; line <= end; line++) deleted.Add(line);
                }

                var declarations = removedIds.Select(id => new Regex(
                    @"^\s*(?:state\s+(?:""[^""]*""\s+as\s+)?" + Regex.Escape(id) + @"(?:\s+as\s+""[^""]*"")?|" + Regex.Escape(id) + @")(?![\w.-])(?::::[\w-]+)?\s*(?::(?!:).*|<<\w+>>|\{.*)?\s*$",
                    Options, Timeout)).ToList();
                foreach (var line in MermaidLabelEditService.StateBodyLines(doc, model))
                {
                    var text = doc.Lines[line - 1];
                    if (declarations.Any(r => MermaidLabelEditService.SafeMatch(r, text).Success)) deleted.Add(line);
                }

                var transitions = model.Transitions.Where(t => removedIds.Contains(t.From) || removedIds.Contains(t.To)).ToList();
                foreach (var transition in transitions) deleted.Add(transition.Line);
                foreach (var note in model.Notes.Where(n => removedIds.Contains(n.Target)))
                {
                    var end = note.EndLine >= note.StartLine ? note.EndLine : note.StartLine;
                    for (var line = note.StartLine; line <= end; line++) deleted.Add(line);
                }
                foreach (var style in model.Styles.Where(s => removedIds.Contains(s.Id))) deleted.Add(style.Line);

                // Pseudo-states scoped inside a removed composite go with its block; "class a,X name" lists lose X
                for (var line = doc.Block.HeaderLine + 1; line <= doc.LastLine; line++)
                {
                    if (deleted.Contains(line)) continue;
                    var text = doc.Lines[line - 1];
                    var match = MermaidLabelEditService.SafeMatch(ClassListLine, text);
                    if (!match.Success) continue;
                    var items = match.Groups["list"].Value.Split(',');
                    if (!items.Any(i => removedIds.Contains(i.Trim()))) continue;
                    var kept = items.Where(i => !removedIds.Contains(i.Trim())).ToList();
                    if (kept.Count == 0) deleted.Add(line);
                    else spans.Add(SourcePatch.Span(line, match.Groups["list"].Index, match.Groups["list"].Length, string.Join(",", kept)));
                }

                var patches = deleted.Where(l => l > doc.Block.HeaderLine && l <= doc.LastLine).Select(SourcePatch.Delete).Concat(spans).ToList();
                if (patches.Count == 0) return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                var summary = $"Deleted state {node.Id}" + (transitions.Count > 0 ? $" and {transitions.Count} transition{(transitions.Count == 1 ? string.Empty : "s")}" : string.Empty);
                return doc.Finish(patches, summary) with { NodeId = node.Id, RemovedEdgeCount = transitions.Count };
            });

        /// <summary>Deletes transition <paramref name="occurrence"/> (0-based, source order) from <paramref name="fromId"/> to <paramref name="toId"/> (parser ids, e.g. <c>__start</c>).</summary>
        public static CanvasEditResult DeleteTransition(string? source, int diagramIndex, string fromId, string toId, int occurrence = 0, bool? isMarkdown = null) =>
            CanvasDocument.Guard(source, () =>
            {
                if (!TryPrepare(source, diagramIndex, isMarkdown, out var doc, out var model, out var failure)) return failure!;
                var transition = MermaidLabelEditService.FindTransition(model, fromId, toId, occurrence);
                if (transition == null) return CanvasEditResult.Fail(source, $"Transition {fromId} → {toId} not found");
                return doc.Finish(new[] { SourcePatch.Delete(transition.Line) }, $"Deleted transition {fromId} → {toId}") with { NodeId = fromId, RemovedEdgeCount = 1 };
            });

        /// <summary>Renames a state (<paramref name="target"/> kind State) or a transition label (kind Edge); see <see cref="MermaidLabelEditService.RenameLabel"/>.</summary>
        public static CanvasEditResult RenameLabel(string? source, int diagramIndex, CanvasLabelTarget target, string label, bool? isMarkdown = null) =>
            MermaidLabelEditService.RenameLabel(source, diagramIndex, target, label, isMarkdown);

        /// <summary>Moves a state into / out of a composite; see <see cref="MermaidSubgraphEditService.MoveToComposite"/>.</summary>
        public static CanvasEditResult MoveToComposite(string? source, int diagramIndex, string stateId, string? compositeId, bool? isMarkdown = null) =>
            MermaidSubgraphEditService.MoveToComposite(source, diagramIndex, stateId, compositeId, isMarkdown);

        /// <summary>True when <paramref name="id"/> can name a state written by the canvas.</summary>
        public static bool IsValidStateId(string? id) => !string.IsNullOrEmpty(id) && id.Length <= MermaidCanvasEditService.MaxIdLength && MermaidLabelEditService.SafeMatch(ValidStateId, id).Success;

        /// <summary>
        /// The render payload's state <c>canvasMap</c>: one item per state diagram,
        /// <c>{"d":0,"family":"state","states":[{"id","parent","line","composite"}],"transitions":[{"from","to","occ","line"}]}</c>
        /// with 1-based document lines (pseudo-states use the parser ids <c>__start</c> / <c>X__end</c>). Default
        /// System.Text.Json encoder, safe to splice into a script; <c>"[]"</c> when nothing can be mapped.
        /// </summary>
        public static string SerializeStateCanvasMap(string? text, bool isMarkdown)
        {
            try
            {
                var lines = MarkdownFenceScanner.SplitLines(text);
                var items = new List<StateMapItem>();
                foreach (var block in MermaidElementLocator.EnumerateBlocks(text, isMarkdown))
                {
                    if (block.Type != "state") continue;
                    var model = StateStatementParser.Parse(lines, block);
                    if (model == null) continue;
                    var states = model.States.Select(s => new StateEntry(s.Id, s.ParentId, s.BlockStartLine > 0 ? s.BlockStartLine : s.FirstLine, s.Kind == StateNodeKind.Composite)).ToList();
                    var counts = new Dictionary<(string, string), int>();
                    var transitions = new List<TransitionEntry>();
                    foreach (var t in model.Transitions)
                    {
                        counts.TryGetValue((t.From, t.To), out var occ);
                        counts[(t.From, t.To)] = occ + 1;
                        transitions.Add(new TransitionEntry(t.From, t.To, occ, t.Line));
                    }
                    items.Add(new StateMapItem(block.Index, "state", states, transitions));
                }
                return JsonSerializer.Serialize(items);
            }
            catch (Exception)
            {
                return "[]";
            }
        }

        private sealed record StateMapItem(
            [property: JsonPropertyName("d")] int D,
            [property: JsonPropertyName("family")] string Family,
            [property: JsonPropertyName("states")] IReadOnlyList<StateEntry> States,
            [property: JsonPropertyName("transitions")] IReadOnlyList<TransitionEntry> Transitions);

        private sealed record StateEntry(
            [property: JsonPropertyName("id")] string Id,
            [property: JsonPropertyName("parent")] string? Parent,
            [property: JsonPropertyName("line")] int Line,
            [property: JsonPropertyName("composite")] bool Composite);

        private sealed record TransitionEntry(
            [property: JsonPropertyName("from")] string From,
            [property: JsonPropertyName("to")] string To,
            [property: JsonPropertyName("occ")] int Occ,
            [property: JsonPropertyName("line")] int Line);

        private static bool TryPrepare(string? source, int diagramIndex, bool? isMarkdown, out CanvasDocument doc, out StateDiagramModel model, out CanvasEditResult? failure)
        {
            model = null!;
            if (!CanvasDocument.TryPrepare(source, diagramIndex, isMarkdown, out doc, out failure)) return false;
            var parsed = StateStatementParser.Parse(doc.Lines, doc.Block);
            if (parsed == null)
            {
                failure = CanvasEditResult.Fail(source, NotStateMessage);
                return false;
            }
            model = parsed;
            return true;
        }

        /// <summary>The composites around <paramref name="state"/>, innermost first, ending with null (top level).</summary>
        private static List<string?> ScopeChain(StateDiagramModel model, StateNode state)
        {
            var chain = new List<string?>();
            var parent = state.ParentId;
            var guard = 0;
            while (parent != null && guard++ < 100)
            {
                chain.Add(parent);
                parent = model.Find(parent)?.ParentId;
            }
            chain.Add(null);
            return chain;
        }
    }
}
